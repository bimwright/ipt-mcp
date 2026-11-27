using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Prompts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

#pragma warning disable MCPEXP005
[Collection("CallLog")]
public sealed class McpSkillsAndWorkflowProtocolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-skills-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldClientName = PluginClient.ClientName;
    private readonly string? _oldFeatureLog = McpFeatureLogging.LogPathOverride;

    public McpSkillsAndWorkflowProtocolTests()
    {
        Directory.CreateDirectory(_root);
        McpFeatureLogging.LogPathOverride = Path.Combine(_root, McpFeatureLogging.LogFileName);
    }

    public void Dispose()
    {
        PluginClient.ClientName = _oldClientName;
        McpFeatureLogging.LogPathOverride = _oldFeatureLog;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    // SKILL-ROLES, SKILL-BUNDLED, SKILL-FROM-PROMPTS:
    // 4 bundled skills over 2026-07-28, inventor-change first, verified SHA-256, within Claude Code size caps,
    // and matching WorkflowCatalog + InventorPrompts descriptions with zero drift.
    [Fact]
    public async Task Bundled_skills_expose_all_four_workflows_within_claude_code_limits()
    {
        var cfg = new InventorMcpConfig { DescriptorDirectory = _root, Toolsets = { "all" } };
        await WithPipeClientAsync(cfg, protocolVersion: null, async (client, ct) =>
        {
            Assert.Equal("2026-07-28", client.NegotiatedProtocolVersion);
            var skills = await client.ListSkillsAsync(cancellationToken: ct);
            Assert.Equal(4, skills.Count);
            Assert.True(skills.Count <= 100);
            Assert.Equal("skill://inventor-change/SKILL.md", skills[0].Uri);

            var expectedUris = WorkflowCatalog.All.Select(w => w.SkillUri).ToArray();
            Assert.Equal(expectedUris, skills.Select(s => s.Uri).ToArray());

            long totalBytes = 0;
            foreach (var listed in skills)
            {
                var detail = await client.GetSkillAsync(listed.Uri, cancellationToken: ct);
                Assert.Equal(listed.Uri, detail.Uri);
                var read = await client.ReadSkillResourceAsync(detail, detail.Uri, cancellationToken: ct);
                var markdown = ((TextResourceContents)Assert.Single(read.Contents)).Text;
                var bytes = Encoding.UTF8.GetByteCount(markdown);
                Assert.True(bytes <= 100 * 1024, $"{listed.Uri} exceeds 100 KB ({bytes} B)");
                totalBytes += bytes;

                var def = WorkflowCatalog.All.Single(w => w.SkillUri == listed.Uri);
                Assert.StartsWith("---\nname: " + def.SkillName + "\n", markdown, StringComparison.Ordinal);
                Assert.Contains(WorkflowCatalog.RenderBody(def, cfg).Trim(), markdown, StringComparison.Ordinal);
            }
            Assert.True(totalBytes <= 400 * 1024, $"Total skill size {totalBytes} B exceeds 400 KB.");
        });

        // SKILL-FROM-PROMPTS: InventorPrompts descriptions stay identical to WorkflowCatalog constants.
        var promptAttrs = typeof(InventorPrompts).GetMethods()
            .Select(m => (Prompt: m.GetCustomAttribute<McpServerPromptAttribute>(), Desc: m.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()))
            .Where(x => x.Prompt?.Name != null)
            .ToDictionary(x => x.Prompt!.Name!, x => x.Desc?.Description ?? "");
        foreach (var def in WorkflowCatalog.All.Where(w => w.PromptName != null))
            Assert.Equal(def.Description, promptAttrs[def.PromptName!]);
    }

    // SKILL-BUNDLED, SKILL-WORKFLOW-TOOL: Every tool named in every skill/workflow exists in ToolCatalog,
    // and in --read-only mode no workflow or skill names any write tool.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Workflows_and_skills_name_only_valid_tools_and_respect_read_only(bool readOnly)
    {
        var cfg = new InventorMcpConfig { DescriptorDirectory = _root, ReadOnly = readOnly, EnableSendCode = !readOnly };
        var catalog = ToolCatalog.Build(Program.ResolveToolTypesForRegistration(new InventorMcpConfig { EnableSendCode = true, Toolsets = { "all" } }));

        foreach (var def in WorkflowCatalog.All)
        {
            var body = WorkflowCatalog.RenderBody(def, cfg);
            foreach (Match m in Regex.Matches(body, @"inventor_[a-z_]+"))
            {
                var wire = m.Value.Substring("inventor_".Length);
                Assert.True(catalog.ContainsKey(wire), $"Workflow '{def.Id}' references unknown tool '{m.Value}'.");
                if (readOnly)
                    Assert.True(catalog[wire].ReadOnly, $"Read-only workflow '{def.Id}' names write tool '{m.Value}'.");
            }
        }
    }

    // SKILL-WORKFLOW-TOOL, SKILL-FALLBACK, FC-ERR-01: inventor_get_workflow works on both 2026-07-28 and
    // legacy 2025-11-25 clients, lists workflows, accepts aliases, honors --read-only, and rejects unknown names
    // with canonical INVALID_ARGUMENT.
    [Theory]
    [InlineData(null, "2026-07-28")]
    [InlineData("2025-11-25", "2025-11-25")]
    public async Task Workflow_tool_lists_loads_aliases_and_rejects_unknown_on_modern_and_legacy_clients(
        string? requestedProtocol, string expectedProtocol)
    {
        var cfg = new InventorMcpConfig { DescriptorDirectory = _root, Toolsets = { "all" } };
        await WithPipeClientAsync(cfg, requestedProtocol, async (client, ct) =>
        {
            Assert.Equal(expectedProtocol, client.NegotiatedProtocolVersion);
            Assert.Contains("inventor_get_workflow", client.ServerInstructions);

            var listed = await client.CallToolAsync("inventor_get_workflow", cancellationToken: ct);
            Assert.False(listed.IsError == true);
            var listJson = JObject.Parse(((TextContentBlock)listed.Content[0]).Text);
            var names = ((JArray)listJson["workflows"]!).Select(w => (string)w["name"]!).ToArray();
            Assert.Equal(new[] { "change", "getting_started", "save", "typed_tools" }, names);

            // Id, prompt name, skill name, and skill URI aliases all resolve to the same canonical guide.
            foreach (var alias in new[] { "change", "inventor_change", "inventor-change", "skill://inventor-change/SKILL.md" })
            {
                var body = await client.CallToolAsync("inventor_get_workflow",
                    new Dictionary<string, object?> { ["name"] = alias }, cancellationToken: ct);
                Assert.False(body.IsError == true);
                Assert.Equal(WorkflowCatalog.RenderChange(cfg), ((TextContentBlock)body.Content[0]).Text);
            }

            var typed = await client.CallToolAsync("inventor_get_workflow",
                new Dictionary<string, object?> { ["name"] = "typed_tools" }, cancellationToken: ct);
            Assert.False(typed.IsError == true);
            Assert.Contains("Typed tools first", ((TextContentBlock)typed.Content[0]).Text);

            var bad = await client.CallToolAsync("inventor_get_workflow",
                new Dictionary<string, object?> { ["name"] = "does_not_exist" }, cancellationToken: ct);
            Assert.True(bad.IsError == true);
            var badJson = JObject.Parse(((TextContentBlock)bad.Content[0]).Text);
            Assert.Equal(Shared.Contracts.InventorErrorCodes.INVALID_ARGUMENT, (string?)badJson["error"]?["code"]);
        });
    }

    // SKILL-PROMPT-LOG: prompts/get (without argument text), skills/list, skills/get, skills/read,
    // and inventor_get_workflow are logged to the isolated feature log with unknowns redacted.
    [Fact]
    public async Task Prompts_skills_and_workflow_logging_redacts_secrets_and_uses_override_path()
    {
        var cfg = new InventorMcpConfig { DescriptorDirectory = _root, Toolsets = { "all" } };
        await WithPipeClientAsync(cfg, protocolVersion: null, async (client, ct) =>
        {
            await client.ListSkillsAsync(cancellationToken: ct);
            var change = await client.GetSkillAsync("skill://inventor-change/SKILL.md", cancellationToken: ct);
            await client.ReadSkillResourceAsync(change, change.Uri, cancellationToken: ct);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                client.GetSkillAsync("skill://DO_NOT_LOG_SKILL_SENTINEL/SKILL.md", cancellationToken: ct).AsTask());

            await client.GetPromptAsync("inventor_change",
                new Dictionary<string, object?> { ["change"] = "DO_NOT_LOG_PROMPT_ARG_SENTINEL" },
                cancellationToken: ct);
            await Assert.ThrowsAnyAsync<Exception>(() =>
                client.GetPromptAsync("DO_NOT_LOG_UNKNOWN_PROMPT", cancellationToken: ct).AsTask());

            await client.CallToolAsync("inventor_get_workflow", cancellationToken: ct);
            await client.CallToolAsync("inventor_get_workflow",
                new Dictionary<string, object?> { ["name"] = "typed_tools" }, cancellationToken: ct);
            await client.CallToolAsync("inventor_get_workflow",
                new Dictionary<string, object?> { ["name"] = "DO_NOT_LOG_WORKFLOW_SENTINEL" }, cancellationToken: ct);

            var logPath = McpFeatureLogging.LogPath;
            Assert.True(File.Exists(logPath));
            var log = File.ReadAllText(logPath);

            Assert.DoesNotContain("DO_NOT_LOG_SKILL_SENTINEL", log);
            Assert.DoesNotContain("DO_NOT_LOG_PROMPT_ARG_SENTINEL", log);
            Assert.DoesNotContain("DO_NOT_LOG_UNKNOWN_PROMPT", log);
            Assert.DoesNotContain("DO_NOT_LOG_WORKFLOW_SENTINEL", log);

            Assert.Contains("[McpSession] session/capabilities transport=stdio protocol=2026-07-28 client=ipt-skills-client", log);
            Assert.Contains("[Skills] skills/list count=4 ", log);
            Assert.Contains("[Skills] skills/get uri=skill://inventor-change/SKILL.md ", log);
            Assert.Contains("[Skills] skills/get uri=(unknown) ", log);
            Assert.Contains("[Skills] skills/read uri=skill://inventor-change/SKILL.md ", log);
            Assert.Contains("[Prompts] prompts/get name=inventor_change ", log);
            Assert.Contains("[Prompts] prompts/get name=(unknown) ", log);
            Assert.Contains("[Workflows] tools/inventor_get_workflow name=(list) ", log);
            Assert.Contains("[Workflows] tools/inventor_get_workflow name=typed_tools ", log);
            Assert.Contains("[Workflows] tools/inventor_get_workflow name=(unknown) ", log);
            Assert.Contains("client=ipt-skills-client", log);
        });
    }

    private async Task WithPipeClientAsync(
        InventorMcpConfig cfg,
        string? protocolVersion,
        Func<McpClient, CancellationToken, Task> assertion)
    {
        var pluginClient = new PluginClient(cfg);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(cfg);
        builder.Services.AddSingleton<ServerState>();
        builder.Services.AddSingleton(pluginClient);
        builder.Services.AddSingleton(_ => new CodeModuleStore(Path.Combine(_root, "modules")));

        var c2s = new Pipe();
        var s2c = new Pipe();
        var mcp = builder.Services
            .AddMcpServer(Program.ConfigureMcpServerOptions)
            .WithStreamServerTransport(c2s.Reader.AsStream(), s2c.Writer.AsStream());
        Program.RegisterMcpSurface(mcp, cfg, pluginClient.GatewayIdentity);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(c2s.Writer.AsStream(), s2c.Reader.AsStream()),
                new McpClientOptions
                {
                    ClientInfo = new Implementation { Name = "ipt-skills-client", Version = "1.0" },
                    ProtocolVersion = protocolVersion,
                },
                cancellationToken: cts.Token);
            await assertion(client, cts.Token);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }
}
#pragma warning restore MCPEXP005
