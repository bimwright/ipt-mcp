using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace Bimwright.Ipt.Tests;

[Collection("CallLog")]
public sealed class McpFeatureLoggingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-feature-log-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldClientName = PluginClient.ClientName;
    private readonly string? _oldFeatureLog = McpFeatureLogging.LogPathOverride;

    public McpFeatureLoggingTests()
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

    [Fact]
    public void Token_and_task_id_formatters_sanitize_controls_and_invalid_keys()
    {
        Assert.Equal("(unknown)", McpFeatureLogging.FormatToken(null));
        Assert.Equal("(unknown)", McpFeatureLogging.FormatToken("   "));
        Assert.Equal("claude_code_v2", McpFeatureLogging.FormatToken("  claude\ncode\tv2  "));
        Assert.Equal("***", McpFeatureLogging.FormatToken("Bearer eyJhbGciOiJIUzI1NiJ9"));
        Assert.Equal("***", McpFeatureLogging.FormatToken("api_key=supersecret123"));
        Assert.Equal(64, McpFeatureLogging.FormatToken(new string('x', 100)).Length);

        Assert.Equal("abc123_op-1", McpFeatureLogging.FormatTaskId("abc123_op-1"));
        Assert.Equal("(unknown)", McpFeatureLogging.FormatTaskId("SECRET WITH SPACES"));
        Assert.Equal("(unknown)", McpFeatureLogging.FormatTaskId("bad/path"));

        Assert.True(McpFeatureLogging.IsJuly2026OrLater("2026-07-28"));
        Assert.True(McpFeatureLogging.IsJuly2026OrLater("2026-12-01"));
        Assert.False(McpFeatureLogging.IsJuly2026OrLater("2025-11-25"));
        Assert.False(McpFeatureLogging.IsJuly2026OrLater("(unknown)"));
    }

    [Fact]
    public async Task Modern_and_legacy_sessions_log_deduplicated_capabilities_and_task_eligibility()
    {
        var cfg = new InventorMcpConfig { DescriptorDirectory = _root, Toolsets = { "all" } };

        // Modern 2026-07-28 client advertising tasks, skills, and elicitation.
        await WithPipeClientAsync(cfg, new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "claude-code", Version = "2.1.331" },
            Capabilities = new ClientCapabilities
            {
                Elicitation = new ElicitationCapability { Form = new FormElicitationCapability() },
                Extensions = new Dictionary<string, object>
                {
                    [McpFeatureLogging.TasksExtensionId] = new JsonObject(),
                    [McpFeatureLogging.SkillsExtensionId] = new JsonObject(),
                }
            }
        }, async (client, ct) =>
        {
            // Repeated tools/list must emit exactly one [McpSession] line.
            await client.ListToolsAsync(cancellationToken: ct);
            await client.ListToolsAsync(cancellationToken: ct);

            var task = await client.CallToolAsTaskAsync(
                new CallToolRequestParams { Name = "inventor_check_interference", Arguments = new Dictionary<string, JsonElement>() },
                ct);
            Assert.True(task.IsTask);
            var taskId = task.TaskCreated!.TaskId;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                var status = await client.GetTaskAsync(taskId, cancellationToken: ct);
                if (status is CompletedTaskResult or FailedTaskResult) break;
                await Task.Delay(25, ct);
            }
        });

        // Legacy 2025-11-25 client without extensions calling an eligible tool synchronously.
        await WithPipeClientAsync(cfg, new McpClientOptions
        {
            ClientInfo = new Implementation { Name = "legacy-client", Version = "1.0" },
            ProtocolVersion = "2025-11-25",
        }, async (client, ct) =>
        {
            await client.CallToolAsync("inventor_check_interference", cancellationToken: ct);
        });

        var log = File.ReadAllText(McpFeatureLogging.LogPath);
        var claudeSessionLines = log.Split('\n')
            .Where(l => l.Contains("[McpSession]", StringComparison.Ordinal) && l.Contains("client=claude-code", StringComparison.Ordinal))
            .ToArray();
        Assert.Single(claudeSessionLines);
        Assert.Contains("session/capabilities transport=stdio protocol=2026-07-28 client=claude-code tasks=1 skills=1 elicitation=1", claudeSessionLines[0]);

        Assert.Contains("[McpSession] session/capabilities transport=stdio protocol=2025-11-25 client=legacy-client tasks=0 skills=0 elicitation=0", log);
        Assert.Contains("[Tasks] tasks/eligible tool=inventor_check_interference mode=task protocol=2026-07-28 client=claude-code", log);
        Assert.Contains("[Tasks] tasks/eligible tool=inventor_check_interference mode=sync protocol=2025-11-25 client=legacy-client", log);
        Assert.Contains("[Tasks] tasks/create task=", log);
        Assert.Contains("[Tasks] tasks/complete task=", log);
    }

    [Fact]
    public async Task Task_store_logs_all_cancel_stages_and_redacts_invalid_task_ids()
    {
        var store = new InventorTaskStore();

        var pre = await store.CreateTaskAsync();
        InventorTaskContext.Current = null;
        Assert.True(await store.SetCancelledAsync(pre.TaskId));

        var post = await store.CreateTaskAsync();
        InventorTaskContext.Current = null;
        Assert.True(store.TryMarkDispatched(post.TaskId, "export_step", CancellationToken.None));
        Assert.False(await store.SetCancelledAsync(post.TaskId));
        var err = System.Text.Json.JsonSerializer.SerializeToElement(new CallToolResult
        {
            IsError = true,
            Content = new List<ContentBlock> { new TextContentBlock { Text = "{\"ok\":false}" } }
        }, ModelContextProtocol.McpJsonUtilities.DefaultOptions);
        await store.SetCompletedAsync(post.TaskId, err);
        Assert.False(await store.SetCancelledAsync(post.TaskId)); // terminal

        Assert.Null(await store.GetTaskAsync("SECRET SENTINEL ID"));
        Assert.False(await store.SetCancelledAsync("SECRET SENTINEL ID"));

        var log = File.ReadAllText(McpFeatureLogging.LogPath);
        Assert.DoesNotContain("SECRET SENTINEL ID", log);
        Assert.Contains($"[Tasks] tasks/cancel task={pre.TaskId} stage=pre_dispatch", log);
        Assert.Contains($"[Tasks] tasks/dispatch task={post.TaskId} tool=export_step readonly=0", log);
        Assert.Contains($"[Tasks] tasks/cancel task={post.TaskId} stage=post_dispatch", log);
        Assert.Contains($"[Tasks] tasks/complete task={post.TaskId} is_error=1 after_cancel=1", log);
        Assert.Contains($"[Tasks] tasks/cancel task={post.TaskId} stage=terminal", log);
        Assert.Contains("[Tasks] tasks/get task=(unknown) status=missing source=missing", log);
        Assert.Contains("[Tasks] tasks/cancel task=(unknown) stage=missing", log);
    }

    private async Task WithPipeClientAsync(
        InventorMcpConfig cfg,
        McpClientOptions options,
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
        Program.RegisterMcpSurface(mcp, cfg, pluginClient.GatewayIdentity, new InventorTaskStore(pollIntervalMs: 25));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(c2s.Writer.AsStream(), s2c.Reader.AsStream()),
                options,
                cancellationToken: cts.Token);
            await assertion(client, cts.Token);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    // rvt-mcp 632e7f07 parity: capabilities merge per session, so a request that omits an extension
    // the session advertised earlier does not log a contradictory downgrade line.
    [Fact]
    public void Session_observer_merges_capabilities_without_a_downgrade_line()
    {
        var observer = new McpSessionObserver("stdio");

        static JsonObject Extensions(bool withTasks, bool withSkills)
        {
            var extensions = new JsonObject();
            if (withTasks) extensions[McpFeatureLogging.TasksExtensionId] = new JsonObject();
            if (withSkills) extensions[McpFeatureLogging.SkillsExtensionId] = new JsonObject();
            return extensions;
        }

        static JsonRpcRequest MakeRequest(string method, bool withTasks, bool withSkills) => new()
        {
            Method = method,
            Context = new JsonRpcMessageContext
            {
                ProtocolVersion = "2026-07-28",
                ClientInfo = new Implementation { Name = "claude-code", Version = "2.1.332" },
            },
            Params = new JsonObject
            {
                ["_meta"] = new JsonObject
                {
                    ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject
                    {
                        ["extensions"] = Extensions(withTasks, withSkills),
                        ["elicitation"] = new JsonObject(),
                    },
                },
            },
        };

        // 1. tasks + elicitation; 2. skills added but tasks omitted -> one merged upgrade line, no
        // tasks=0 downgrade; 3. back to the first set -> nothing new, no line.
        observer.Observe(null, MakeRequest("tools/call", withTasks: true, withSkills: false));
        observer.Observe(null, MakeRequest("tools/list", withTasks: false, withSkills: true));
        observer.Observe(null, MakeRequest("tools/call", withTasks: true, withSkills: false));

        var sessionLines = File.ReadAllLines(McpFeatureLogging.LogPath)
            .Where(l => l.Contains("[McpSession]", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, sessionLines.Length);
        Assert.Contains("protocol=2026-07-28 client=claude-code tasks=1 skills=0 elicitation=1", sessionLines[0]);
        Assert.Contains("protocol=2026-07-28 client=claude-code tasks=1 skills=1 elicitation=1", sessionLines[1]);
    }
}
