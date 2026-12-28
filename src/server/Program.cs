using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

if (args.Any(a => a == "--help" || a == "-h"))
{
    Program.PrintHelp();
    return;
}

// Hold the setup barrier before binding runtime paths or starting any data writer.
var cfg = InventorMcpConfig.Load(args);
var layout = cfg.LocalAppDataRoot is { } isolatedRoot
    ? ServerLayout.StartForRoot(isolatedRoot)
    : ServerLayout.StartForCurrentUser(); // null only inside a client AppContainer (FC-TGT-07): keep the fallback paths
if (layout is not null) cfg.BindRuntimeLayout(layout);
ServerLogger.Configure(cfg.EnableCallLog,
    cfg.LocalAppDataRoot is null ? null : layout?.GatewayLogPath ?? ServerLayout.Fallback(cfg.LocalAppDataRoot).GatewayLogPath);
ServerLogger.RunMaintenance();
McpFeatureLogging.Configure(System.IO.Path.Combine(cfg.DataDirectory, McpFeatureLogging.LogFileName));
McpFeatureLogging.RunMaintenance();
// stderr is the server's diagnostic channel; stdout carries the MCP stream.
if (Bimwright.Ipt.Shared.Logging.LogRetentionPolicy.KeepAll)
    Console.Error.WriteLine("ipt-mcp: BIMWRIGHT_KEEP_ALL_LOGS is on; logs, journals and reports are never deleted automatically.");

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddSingleton(cfg);
builder.Services.AddSingleton<ServerState>();
// Capture the running gateway identity before initialize/tools/list can be served.
var pluginClient = new PluginClient(cfg);
builder.Services.AddSingleton(pluginClient);
builder.Services.AddSingleton(_ => new CodeModuleStore(System.IO.Path.Combine(cfg.DataDirectory, "modules")));
// User-saved MCP skills (Q9 9.3): <data>\skills\<name>\SKILL.md, read on demand.
builder.Services.AddSingleton(_ => new Bimwright.Ipt.Server.Prompts.UserSkillStore(System.IO.Path.Combine(cfg.DataDirectory, "skills")));

var mcp = builder.Services
    .AddMcpServer(Program.ConfigureMcpServerOptions)
    .WithStdioServerTransport();
mcp = Program.RegisterMcpSurface(mcp, cfg, pluginClient.GatewayIdentity);

await builder.Build().RunAsync();

internal static partial class Program
{
    // Keep the build identity in the handshake; clean semver remains available for comparisons.
    internal static readonly string ServerInformationalVersion =
        (Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "0.0.0");
    internal static readonly string ServerVersion = ServerInformationalVersion.Split('+')[0];

    internal static void ConfigureMcpServerOptions(McpServerOptions o)
    {
        o.ServerInstructions = ServerInstructions.Text;
        o.ServerInfo = new ModelContextProtocol.Protocol.Implementation
        {
            Name = "ipt-mcp",
            Title = "Inventor MCP",
            Version = ServerInformationalVersion,
            Description = "Model Context Protocol gateway for Autodesk Inventor 2022-2027",
            WebsiteUrl = "https://github.com/bimwright/ipt-mcp"
        };
    }

    internal static IMcpServerBuilder RegisterMcpSurface(
        IMcpServerBuilder mcp, InventorMcpConfig cfg, Newtonsoft.Json.Linq.JObject? gatewayIdentity = null,
        InventorTaskStore? taskStore = null)
    {
        var sessionObserver = new McpSessionObserver("stdio");
        mcp = McpFeatureLogging.Register(mcp, sessionObserver);
        mcp = RegisterCallToolFilter(mcp, cfg);
        mcp = InventorTaskSupport.Register(mcp, taskStore);
        mcp = RegisterToolsets(mcp, ResolveToolTypesForRegistration(cfg), cfg.ReadOnly, gatewayIdentity);
        mcp.WithPrompts<Bimwright.Ipt.Server.Prompts.InventorPrompts>();
        mcp = InventorSkills.Register(mcp, cfg, sessionObserver);
        return mcp;
    }

    internal static IMcpServerBuilder RegisterCallToolFilter(IMcpServerBuilder mcp, InventorMcpConfig cfg)
        => mcp.WithRequestFilters(f => f.AddCallToolFilter(next => async (ctx, ct) =>
        {
            // SDK-CLIENT-NAME / FC-TST-03: SDK 2.4.0 updates ctx.Server.ClientInfo from per-request
            // _meta[io.modelcontextprotocol/clientInfo] on 2026-07-28 as well as from initialize on legacy clients.
            // Track per-request via AsyncLocal and stamp PluginClient.ClientName so each call carries its own caller;
            // journal v3 stamps its session metadata once.
            var clientInfo = ctx.Server.ClientInfo;
            var normalizedClient = string.IsNullOrWhiteSpace(clientInfo?.Name) ? null : clientInfo!.Name;
            PluginClient.ClientName = normalizedClient;
            if (clientInfo is not null && ServerLogger.ClientName is null)
                ServerLogger.SetClient(clientInfo.Name, clientInfo.Version);
            using var clientScope = PluginClient.BeginClientContext(normalizedClient);
            using var callScope = ServerLogger.BeginCall();
            var forwarded = PluginClient.BeginActivity(ctx.Params?.Name);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ModelContextProtocol.Protocol.CallToolResult? result = null;
            AgentOutputGuard.GuardEvaluation? guard = null;
            IDictionary<string, System.Text.Json.JsonElement>? rejectedArguments = null;
            string? thrown = null;
            try
            {
                (result, rejectedArguments) = await ToolArgumentGuard.InvokeAsync(ctx, next, ct);
                var evaluated = AgentOutputGuard.Evaluate(ctx.Params?.Name ?? "?", result, cfg);
                guard = evaluated;
                result = CaptureImageAttachment.Attach(ctx.Params, evaluated.Result, cfg);
                return result;
            }
            catch (Exception ex)
            {
                thrown = ex.Message;
                throw;
            }
            finally
            {
                InventorTaskContext.Current = null;
                var loggedArguments = rejectedArguments ?? ctx.Params?.Arguments;
                var activityArguments = rejectedArguments is not null
                    ? (object)Newtonsoft.Json.Linq.JObject.Parse(System.Text.Json.JsonSerializer.Serialize(rejectedArguments))
                    : ctx.Params?.Arguments;
                ServerLogger.CompleteCall(callScope, ctx.Params?.Name ?? "?", loggedArguments, guard, result, thrown, sw.ElapsedMilliseconds);
                if (!forwarded.Value)
                    await ctx.Services!.GetRequiredService<PluginClient>().ReportServerActivityAsync(
                        ctx.Params?.Name ?? "?", activityArguments, result, thrown, sw.ElapsedMilliseconds);
            }
        }));

    // TOOL-ALWAYSLOAD (BW-MCP-UPGRADE-001 / TOOL-ALWAYSLOAD-BUDGET): only the 3 startup tools preload;
    // inventor_report_task_result and inventor_send_code stay lazy.
    internal const string AlwaysLoadMetadataKey = "anthropic/alwaysLoad";
    internal const string AntigravityAlwaysLoadMetadataKey = "antigravity/alwaysLoad";
    internal static readonly string[] AlwaysLoadToolNames =
    {
        "inventor_health",
        "inventor_list_available_targets",
        "inventor_switch_target",
    };

    internal static IMcpServerBuilder RegisterToolsets(IMcpServerBuilder mcp, IEnumerable<Type> toolTypes, bool readOnly = false,
        Newtonsoft.Json.Linq.JObject? gatewayIdentity = null)
    {
        foreach (var type in toolTypes)
            foreach (var method in type.GetMethods())
            {
                var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attribute == null || (readOnly && !attribute.ReadOnly)) continue;
                var tool = McpServerTool.Create(method,
                    context => ActivatorUtilities.CreateInstance(context.Services!, type));
                if (attribute.Name == "inventor_health" && gatewayIdentity is not null)
                    tool.ProtocolTool.Meta = new System.Text.Json.Nodes.JsonObject
                    {
                        [HealthRuntimeInfo.ClientRuntimeMetadataKey] = System.Text.Json.Nodes.JsonNode.Parse(
                            HealthRuntimeInfo.ClientRuntime(gatewayIdentity).ToString()),
                    };
                if (AlwaysLoadToolNames.Contains(attribute.Name, StringComparer.Ordinal))
                {
                    tool.ProtocolTool.Meta ??= new System.Text.Json.Nodes.JsonObject();
                    tool.ProtocolTool.Meta[AlwaysLoadMetadataKey] = true;
                    tool.ProtocolTool.Meta[AntigravityAlwaysLoadMetadataKey] = true;
                }
                if (attribute.Name is "inventor_ilogic_run_rule" or "inventor_ilogic_run_external_rule")
                {
                    var schema = Newtonsoft.Json.Linq.JObject.Parse(tool.ProtocolTool.InputSchema.GetRawText());
                    schema["properties"]!["arguments"] = Newtonsoft.Json.Linq.JObject.Parse(
                        "{\"type\":[\"object\",\"null\"],\"additionalProperties\":{\"type\":[\"string\",\"number\",\"boolean\",\"null\"]}}");
                    tool.ProtocolTool.InputSchema = System.Text.Json.JsonDocument.Parse(schema.ToString()).RootElement.Clone();
                }
                tool.ProtocolTool.InputSchema = BooleanInputSchema.Normalize(tool.ProtocolTool.InputSchema);
                mcp.WithTools(new[] { tool });
            }
        return mcp;
    }

    internal static void PrintHelp() => Console.WriteLine(HelpText());

    internal static string HelpText()
    {
        return string.Join("\n", new[]
        {
            "ipt-mcp — Inventor MCP server (bimwright)",
            "",
            "Usage: ipt-mcp [options]",
            "",
            "Routing:",
            "  --target <selector>     Pin to pid:<n>, id:<target_id> or a 4-digit Inventor year",
            "                          (2022-2027); several matches fail with AMBIGUOUS_TARGET.",
            "                          Default: bind the only live inventor-*.json descriptor in",
            "                          %LOCALAPPDATA%\\Bimwright\\ipt-mcp\\.",
            "",
            "Tool exposure (progressive disclosure):",
            "  --toolsets <csv>        Comma list of toolsets to enable. 'all' exposes every",
            "                          known toolset.",
            "  --read-only             Register only tools annotated read-only (41 tools).",
            "",
            "ToolBaker:",
            "  --disable-toolbaker     Disable ToolBaker tools (default ON).",
            "  --enable-adaptive-bake  Enable adaptive ToolBaker suggestions (default OFF).",
            "",
            "Safety:",
            "  --enable-send-code      Expose code tools (default ON; read-only still excludes execution).",
            "  --disable-send-code     Hide code tools, including iLogic source authoring.",
            "  --enable-call-log       Record redacted tool calls (default OFF).",
            "  --disable-call-log      Disable server and plug-in call logging.",
            "  --disable-update-check / --enable-update-check (default ON).",
            "                          Disable GitHub release checks in the server (also set",
            "                          disableUpdateCheck in iptmcp.config.json or",
            "                          BIMWRIGHT_DISABLE_UPDATE_CHECK=1 to disable both).",
            "",
            "Tuning:",
            "  --timeout-ms <ms>       Per-command timeout (default 30000).",
            "  --max-response-bytes <n>  Response size cap (default 5000000).",
            "  --spill-retention-hours <n>  Spill lifetime (default 36 hours).",
            "  --disable-output-guard  Disable the agent budget; transport cap still applies.",
            "  --output-warning-bytes <n>  Warning threshold (default 65536).",
            "  --output-strong-warning-bytes <n>  Strong warning threshold (default 262144).",
            "  --output-budget-bytes <n>  Final MCP result budget (default 1048576).",
            "",
            "Env vars (override JSON, overridden by CLI):",
            "  BIMWRIGHT_INVENTOR_TARGET, BIMWRIGHT_INVENTOR_TOOLSETS,",
            "  BIMWRIGHT_INVENTOR_READ_ONLY, BIMWRIGHT_INVENTOR_ENABLE_SEND_CODE,",
            "  BIMWRIGHT_INVENTOR_ENABLE_TOOLBAKER, BIMWRIGHT_INVENTOR_ENABLE_ADAPTIVE_BAKE,",
            "  BIMWRIGHT_INVENTOR_TIMEOUT_MS, BIMWRIGHT_INVENTOR_MAX_RESPONSE_BYTES,",
            "  BIMWRIGHT_INVENTOR_SPILL_RETENTION_HOURS, BIMWRIGHT_INVENTOR_OUTPUT_GUARD,",
            "  BIMWRIGHT_INVENTOR_OUTPUT_WARNING_BYTES, BIMWRIGHT_INVENTOR_OUTPUT_STRONG_WARNING_BYTES,",
            "  BIMWRIGHT_INVENTOR_OUTPUT_BUDGET_BYTES, BIMWRIGHT_DISABLE_UPDATE_CHECK",
            "",
            "Config file (lowest precedence, via --config <path>): JSON with readOnly,",
            "  enableSendCode, enableCallLog, enableToolBaker, enableAdaptiveBake, disableUpdateCheck,",
            "  timeoutMs, maxResponseBytes, spillRetentionHours, enableOutputGuard, outputWarningBytes,",
            "  outputStrongWarningBytes, outputBudgetBytes, target, toolsets.",
            "",
            "Other:",
            "  --config <path>         Load a JSON config file (lowest precedence).",
            "  --local-app-data <path> Isolate descriptors, logs, modules and bake data for a probe.",
            "  -h, --help              Show this help and exit.",
            "  BIMWRIGHT_KEEP_ALL_LOGS=1  Never delete logs, journals or reports automatically (env only).",
        });
    }

    internal static IReadOnlyList<Type> ResolveToolTypesForRegistration(InventorMcpConfig cfg)
    {
        var ts = ToolsetFilter.Resolve(cfg);
        var types = new List<Type>();
        void Add(string toolset, Type t)
        {
            if (ts.Contains(toolset) && !types.Contains(t)) types.Add(t);
        }

        Add("meta",            typeof(MetaTools));
        Add("query",           typeof(QueryTools));
        Add("document",        typeof(DocumentTools));
        Add("parameters",      typeof(ParameterTools));
        Add("properties",      typeof(PropertyTools));
        Add("sketch",          typeof(SketchTools));
        Add("feature",         typeof(FeatureTools));
        Add("export",          typeof(ExportTools));
        Add("code",            typeof(CodeTools));
        Add("toolbaker",       typeof(ToolBakerTools));
        Add("toolbaker_write", typeof(ToolBakerWriteTools));
        Add("assembly",        typeof(AssemblyTools));
        Add("assembly_query",  typeof(AssemblyQueryTools));
        Add("drawing_query", typeof(DrawingQueryTools));
        Add("drawing", typeof(DrawingTools));
        Add("sheet_fabrication_query", typeof(SheetFabricationQueryTools));
        Add("sheet_fabrication", typeof(SheetFabricationTools));
        Add("ilogic", typeof(ILogicTools));
        Add("ipart", typeof(IPartTools));
        return cfg.ReadOnly ? types.Where(t => t.GetMethods().Any(m => m.GetCustomAttribute<McpServerToolAttribute>()?.ReadOnly == true)).ToArray() : types;
    }
}
