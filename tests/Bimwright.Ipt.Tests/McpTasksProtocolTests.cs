using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

[Collection("CallLog")]
public sealed class McpTasksProtocolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-tasks-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldClientName = PluginClient.ClientName;
    private readonly string? _oldFeatureLog = McpFeatureLogging.LogPathOverride;

    public McpTasksProtocolTests()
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

    // TASK-OPT-IN, TASK-ON-OPERATION: All 9 designated long-run tools execute as MCP Tasks when a 2026-07-28
    // client opts in via io.modelcontextprotocol/tasks (with envelope.id == taskId), and execute synchronously
    // when the caller omits task opt-in or negotiates legacy 2025-11-25.
    [Theory]
    [InlineData("inventor_check_interference", "check_interference")]
    [InlineData("inventor_export_bodies_sat", "export_bodies_sat")]
    [InlineData("inventor_export_bodies_stl", "export_bodies_stl")]
    [InlineData("inventor_export_drawing", "export_drawing")]
    [InlineData("inventor_export_step", "export_step")]
    [InlineData("inventor_export_sat", "export_sat")]
    [InlineData("inventor_export_stl", "export_stl")]
    [InlineData("inventor_derive_envelope", "derive_envelope")]
    [InlineData("inventor_generate_ipart_members", "generate_ipart_members")]
    public async Task Designated_tools_opt_in_to_tasks_and_keep_sync_fallback(string toolName, string expectedWireCommand)
    {
        using var host = new FakeInventorWireHost((req, reply) => reply(new JObject
        {
            ["id"] = req["id"],
            ["ok"] = true,
            ["data"] = new JObject { ["ok"] = true, ["command"] = req["command"] },
        }));

        // 1. 2026-07-28 client opting into tasks gets a task whose request envelope id matches taskId.
        var store = new InventorTaskStore(pollIntervalMs: 25);
        await WithPipeClientAsync(host.Port, store, protocolVersion: null, async (client, ct) =>
        {
            Assert.Equal("2026-07-28", client.NegotiatedProtocolVersion);
            var raw = await client.CallToolAsTaskAsync(
                new CallToolRequestParams { Name = toolName, Arguments = SampleArgs(toolName) },
                ct);
            Assert.True(raw.IsTask);
            Assert.NotNull(raw.TaskCreated);
            var taskId = raw.TaskCreated!.TaskId;

            var completed = await WaitForCompletionAsync(client, taskId, ct);
            var callResult = System.Text.Json.JsonSerializer.Deserialize<CallToolResult>(
                completed.Result.GetRawText(), ModelContextProtocol.McpJsonUtilities.DefaultOptions);
            Assert.NotNull(callResult);
            Assert.False(callResult!.IsError == true);
            Assert.Contains(expectedWireCommand, ((TextContentBlock)callResult.Content[0]).Text);

            var envelope = Assert.Single(host.Requests, r => (string?)r["command"] == expectedWireCommand);
            Assert.Equal(new Guid(taskId), Guid.Parse((string)envelope["id"]!));
        });

        // 2. Same 2026-07-28 client calling without tasks opt-in receives synchronous result.
        await WithPipeClientAsync(host.Port, store, protocolVersion: null, async (client, ct) =>
        {
            var sync = await client.CallToolAsync(toolName, SampleObjectArgs(toolName), cancellationToken: ct);
            Assert.False(sync.IsError == true);
            Assert.Contains(expectedWireCommand, ((TextContentBlock)sync.Content[0]).Text);
        });

        // 3. Legacy 2025-11-25 client stays synchronous.
        await WithPipeClientAsync(host.Port, store, protocolVersion: "2025-11-25", async (client, ct) =>
        {
            Assert.Equal("2025-11-25", client.NegotiatedProtocolVersion);
            var legacy = await client.CallToolAsync(toolName, SampleObjectArgs(toolName), cancellationToken: ct);
            Assert.False(legacy.IsError == true);
            Assert.Contains(expectedWireCommand, ((TextContentBlock)legacy.Content[0]).Text);
        });
    }

    // TASK-OPT-IN: Tools outside the 9 designated tools remain strictly synchronous even with CallToolAsTaskAsync.
    [Fact]
    public async Task Non_task_tools_stay_synchronous_even_with_task_opt_in()
    {
        using var host = new FakeInventorWireHost((req, reply) => reply(new JObject
        {
            ["id"] = req["id"],
            ["ok"] = true,
            ["data"] = new JObject { ["ok"] = true, ["host_connected"] = true },
        }));

        var store = new InventorTaskStore(pollIntervalMs: 25);
        await WithPipeClientAsync(host.Port, store, protocolVersion: null, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(
                new CallToolRequestParams { Name = "inventor_list_available_targets", Arguments = new Dictionary<string, JsonElement>() },
                ct);
            Assert.False(raw.IsTask);
            Assert.NotNull(raw.Result);
            Assert.Contains("inventor-2027-", ((TextContentBlock)raw.Result!.Content[0]).Text);
        });
    }

    // TASK-TIMING: Default store advertises >= 1h TTL (3,600,000 ms) and 10,000 ms poll interval over the wire.
    [Fact]
    public async Task Default_task_store_advertises_recommended_ttl_and_poll_interval()
    {
        using var host = new FakeInventorWireHost((req, reply) => reply(new JObject
        {
            ["id"] = req["id"],
            ["ok"] = true,
            ["data"] = new JObject { ["ok"] = true },
        }));

        await WithPipeClientAsync(host.Port, store: null, protocolVersion: null, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(
                new CallToolRequestParams { Name = "inventor_check_interference", Arguments = SampleArgs("inventor_check_interference") },
                ct);
            Assert.True(raw.IsTask);
            Assert.Equal(TimeSpan.FromHours(1), raw.TaskCreated!.TimeToLive);
            Assert.Equal(10_000L, raw.TaskCreated.PollIntervalMs);
            await WaitForCompletionAsync(client, raw.TaskCreated.TaskId, ct);
        });
    }

    // TASK-CANCEL-HONEST (pre-dispatch, level F, FC-BUSY-04): cancelling before wire write transitions cleanly
    // to Cancelled and writes zero bytes to Inventor.
    [Fact]
    public async Task Pre_dispatch_cancel_marks_cancelled_and_writes_nothing_to_inventor()
    {
        var enteredPreWrite = new ManualResetEventSlim(false);
        var releasePreWrite = new ManualResetEventSlim(false);
        using var host = new FakeInventorWireHost((req, reply) => reply(new JObject
        {
            ["id"] = req["id"],
            ["ok"] = true,
            ["data"] = new JObject { ["ok"] = true },
        }));

        var store = new InventorTaskStore(pollIntervalMs: 25);
        await WithPipeClientAsync(host.Port, store, protocolVersion: null, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(
                new CallToolRequestParams { Name = "inventor_export_step", Arguments = SampleArgs("inventor_export_step") },
                ct);
            Assert.True(raw.IsTask);
            var taskId = raw.TaskCreated!.TaskId;

            Assert.True(await Task.Run(() => enteredPreWrite.Wait(TimeSpan.FromSeconds(5)), ct));
            await client.CancelTaskAsync(taskId, cancellationToken: ct);
            releasePreWrite.Set();

            var after = await client.GetTaskAsync(taskId, cancellationToken: ct);
            var cancelled = Assert.IsType<CancelledTaskResult>(after);
            Assert.Contains("before dispatch", cancelled.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(host.Requests, r => (string?)r["command"] == "export_step");
        }, configureClient: pc => pc.BeforeWriteForTests = () =>
        {
            enteredPreWrite.Set();
            releasePreWrite.Wait(TimeSpan.FromSeconds(5));
        });
    }

    // TASK-CANCEL-HONEST (post-dispatch, level F, FC-BUSY-04): once written to the wire, tasks/cancel
    // does NOT sever the connection or claim Cancelled; the task stays Working with an honest warning
    // until Inventor's real reply arrives, then completes with the real outcome and post-cancel warning.
    [Fact]
    public async Task Post_dispatch_cancel_over_fake_wire_keeps_working_until_final_reply()
    {
        var requestReceived = new TaskCompletionSource<(JObject Req, Action<JObject> Reply)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = new FakeInventorWireHost((req, reply) =>
        {
            if ((string?)req["command"] == "export_step")
                requestReceived.TrySetResult((req, reply));
            else
                reply(new JObject { ["id"] = req["id"], ["ok"] = true, ["data"] = new JObject { ["ok"] = true } });
        });

        var store = new InventorTaskStore(pollIntervalMs: 25);
        await WithPipeClientAsync(host.Port, store, protocolVersion: null, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(
                new CallToolRequestParams { Name = "inventor_export_step", Arguments = SampleArgs("inventor_export_step") },
                ct);
            Assert.True(raw.IsTask);
            var taskId = raw.TaskCreated!.TaskId;

            var (req, reply) = await requestReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(new Guid(taskId), Guid.Parse((string)req["id"]!));

            await client.CancelTaskAsync(taskId, cancellationToken: ct);

            var during = await client.GetTaskAsync(taskId, cancellationToken: ct);
            var working = Assert.IsType<WorkingTaskResult>(during);
            Assert.Contains("cannot abort", working.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("inventor_health", working.StatusMessage, StringComparison.Ordinal);

            // Host now finishes and returns the real result over the still-open wire connection.
            reply(new JObject
            {
                ["id"] = req["id"],
                ["ok"] = true,
                ["data"] = new JObject { ["ok"] = true, ["path"] = Path.Combine(_root, "out.stp") },
            });

            var completed = await WaitForCompletionAsync(client, taskId, ct);
            Assert.Contains("after cancellation was requested", completed.StatusMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("out.stp", completed.Result.GetRawText(), StringComparison.OrdinalIgnoreCase);
        });
    }

    // TASK-TIMING: deterministic clock verifies SweepExpired never evicts Working tasks, measures terminal
    // TTL from completion (LastUpdatedAt), and distinguishes error completions from clean completions.
    [Fact]
    public async Task Ttl_never_evicts_working_tasks_and_measures_expiry_from_completion()
    {
        var now = new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
        var store = new InventorTaskStore(timeToLive: TimeSpan.FromHours(1), pollIntervalMs: 10_000, utcNow: () => now);

        var created = await store.CreateTaskAsync();
        InventorTaskContext.Current = null;
        Assert.True(store.TryMarkDispatched(created.TaskId, "export_step", CancellationToken.None));

        // 90 minutes later while still Working: SweepExpired must NOT evict it.
        now = now.AddMinutes(90);
        store.SweepExpired(now);
        var stillWorking = await store.GetTaskAsync(created.TaskId);
        Assert.NotNull(stillWorking);
        Assert.Equal(McpTaskStatus.Working, stillWorking!.Status);

        // Complete with error result at T+90m.
        var errResult = System.Text.Json.JsonSerializer.SerializeToElement(new CallToolResult
        {
            IsError = false,
            Content = new List<ContentBlock> { new TextContentBlock { Text = "{\"ok\":false,\"error\":{\"code\":\"API_ERROR\"}}" } }
        }, ModelContextProtocol.McpJsonUtilities.DefaultOptions);
        await store.SetCompletedAsync(created.TaskId, errResult);

        // 59 minutes after completion (T+149m): still retained and marked Completed with error.
        now = now.AddMinutes(59);
        store.SweepExpired(now);
        var retained = await store.GetTaskAsync(created.TaskId);
        Assert.NotNull(retained);
        Assert.Equal(McpTaskStatus.Completed, retained!.Status);
        Assert.Contains("Completed with error", retained.StatusMessage, StringComparison.Ordinal);

        // 61 minutes after completion (T+151m): now expired and evicted.
        now = now.AddMinutes(2);
        store.SweepExpired(now);
        Assert.Null(await store.GetTaskAsync(created.TaskId));
    }

    private Dictionary<string, object?> SampleObjectArgs(string toolName) => toolName switch
    {
        "inventor_check_interference" => new Dictionary<string, object?>(),
        "inventor_export_bodies_sat" => new Dictionary<string, object?>
        {
            ["items"] = new[] { new Dictionary<string, object?> { ["key"] = "part" } },
            ["out_dir"] = _root,
        },
        "inventor_export_bodies_stl" => new Dictionary<string, object?>
        {
            ["items"] = new[] { new Dictionary<string, object?> { ["key"] = "part", ["names"] = new Dictionary<string, object?> { ["body:1"] = "fluid" } } },
            ["out_dir"] = _root,
        },
        "inventor_export_drawing" => new Dictionary<string, object?>
        {
            ["document"] = "Drawing1.idw",
            ["format"] = "pdf",
            ["output_path"] = Path.Combine(_root, "out.pdf"),
            ["all_sheets"] = true,
        },
        "inventor_export_step" => new Dictionary<string, object?> { ["outputPath"] = Path.Combine(_root, "out.stp") },
        "inventor_export_sat" => new Dictionary<string, object?> { ["outputPath"] = Path.Combine(_root, "out.sat") },
        "inventor_export_stl" => new Dictionary<string, object?> { ["outputPath"] = Path.Combine(_root, "out.stl") },
        "inventor_derive_envelope" => new Dictionary<string, object?> { ["outputPath"] = Path.Combine(_root, "env.ipt") },
        "inventor_generate_ipart_members" => new Dictionary<string, object?> { ["members"] = new[] { "Row1" }, ["dry_run"] = true },
        _ => throw new ArgumentOutOfRangeException(nameof(toolName)),
    };

    private Dictionary<string, JsonElement> SampleArgs(string toolName)
        => SampleObjectArgs(toolName).ToDictionary(
            kvp => kvp.Key,
            kvp => System.Text.Json.JsonSerializer.SerializeToElement(kvp.Value));

    private static async Task<CompletedTaskResult> WaitForCompletionAsync(McpClient client, string taskId, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var status = await client.GetTaskAsync(taskId, cancellationToken: ct);
            if (status is CompletedTaskResult completed)
                return completed;
            if (status is FailedTaskResult failed)
                throw new InvalidOperationException($"Task failed unexpectedly: {failed.StatusMessage}");
            await Task.Delay(25, ct);
        }
        throw new TimeoutException($"Task '{taskId}' did not complete in time.");
    }

    private async Task WithPipeClientAsync(
        int port,
        InventorTaskStore? store,
        string? protocolVersion,
        Func<McpClient, CancellationToken, Task> assertion,
        Action<PluginClient>? configureClient = null)
    {
        var descriptor = new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            InventorYear = 2027,
            ProcessId = Environment.ProcessId,
            HostApp = "Inventor",
            Transport = "tcp",
            Port = port,
            AuthToken = "test-token",
            DocumentTitle = "Assembly1.iam",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };
        File.WriteAllText(
            Path.Combine(_root, $"inventor-2027-{Environment.ProcessId}.json"),
            JsonConvert.SerializeObject(descriptor));

        var cfg = new InventorMcpConfig
        {
            DescriptorDirectory = _root,
            TimeoutMs = 5000,
            Toolsets = { "all" },
        };
        var pluginClient = new PluginClient(cfg);
        var target = pluginClient.SwitchTarget("pid:" + Environment.ProcessId);
        Assert.True(pluginClient.PinDocument(target, "doc-1", "Assembly1.iam"));
        configureClient?.Invoke(pluginClient);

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
        Program.RegisterMcpSurface(mcp, cfg, pluginClient.GatewayIdentity, store);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        try
        {
            var options = new McpClientOptions
            {
                ClientInfo = new Implementation { Name = "claude-code", Version = "2.1.331" },
                ProtocolVersion = protocolVersion,
            };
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

    private sealed class FakeInventorWireHost : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Action<JObject, Action<JObject>> _onRequest;
        private readonly Task _acceptLoop;
        public int Port { get; }
        public ConcurrentQueue<JObject> Requests { get; } = new();

        public FakeInventorWireHost(Action<JObject, Action<JObject>> onRequest)
        {
            _onRequest = onRequest;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { break; }

                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true })
                    {
                        var line = await reader.ReadLineAsync();
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var req = JObject.Parse(line);
                        Requests.Enqueue(req);
                        var replied = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _onRequest(req, resp => replied.TrySetResult(resp));
                        using var reg = _cts.Token.Register(() => replied.TrySetCanceled());
                        JObject response;
                        try { response = await replied.Task; }
                        catch { return; }
                        try { await writer.WriteLineAsync(response.ToString(Formatting.None)); }
                        catch { }
                    }
                });
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    // TASK-TIMING (rvt-mcp 632e7f07 parity): a fast task that ends within the bounded tasks/get wait
    // returns its terminal state on the first tasks/get instead of after the 10 s poll interval.
    [Fact]
    public async Task Fast_task_ends_on_first_get_without_waiting_for_the_poll_interval()
    {
        var store = new InventorTaskStore(getWaitTimeout: TimeSpan.FromSeconds(5));

        var completed = await store.CreateTaskAsync(CancellationToken.None);
        InventorTaskContext.Current = null;
        Assert.Equal(InventorTaskStore.RecommendedPollIntervalMs, completed.PollIntervalMs);
        var state = await GetWhileEndingAsync(store, completed.TaskId, () => store.SetCompletedAsync(
            completed.TaskId,
            System.Text.Json.JsonSerializer.SerializeToElement(
                new CallToolResult { Content = new List<ContentBlock> { new TextContentBlock { Text = "{\"ok\":true}" } } },
                ModelContextProtocol.McpJsonUtilities.DefaultOptions)));
        Assert.Equal(McpTaskStatus.Completed, state.Status);

        var failed = await store.CreateTaskAsync(CancellationToken.None);
        InventorTaskContext.Current = null;
        state = await GetWhileEndingAsync(store, failed.TaskId, () => store.SetFailedAsync(
            failed.TaskId, System.Text.Json.JsonSerializer.SerializeToElement(new { code = -32603, message = "boom" })));
        Assert.Equal(McpTaskStatus.Failed, state.Status);

        var cancelled = await store.CreateTaskAsync(CancellationToken.None);
        InventorTaskContext.Current = null;
        state = await GetWhileEndingAsync(store, cancelled.TaskId, () => store.SetCancelledAsync(cancelled.TaskId));
        Assert.Equal(McpTaskStatus.Cancelled, state.Status);
    }

    // TASK-TIMING: a Working task comes back Working after the bounded wait; zero wait answers at once,
    // a negative wait is refused, and the caller's cancellation ends the wait.
    [Fact]
    public async Task Working_task_returns_after_the_bounded_wait_and_honors_cancellation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InventorTaskStore(getWaitTimeout: TimeSpan.FromMilliseconds(-1)));

        var immediate = new InventorTaskStore(getWaitTimeout: TimeSpan.Zero);
        var immediateTask = await immediate.CreateTaskAsync(CancellationToken.None);
        InventorTaskContext.Current = null;
        Assert.Equal(McpTaskStatus.Working, (await immediate.GetTaskAsync(immediateTask.TaskId))!.Status);

        var store = new InventorTaskStore(getWaitTimeout: TimeSpan.FromMilliseconds(120));
        var created = await store.CreateTaskAsync(CancellationToken.None);
        InventorTaskContext.Current = null;
        var working = await store.GetTaskAsync(created.TaskId);
        Assert.Equal(McpTaskStatus.Working, working!.Status);
        Assert.Equal(InventorTaskStore.RecommendedPollIntervalMs, working.PollIntervalMs);

        var waiting = new InventorTaskStore(getWaitTimeout: TimeSpan.FromSeconds(30));
        var waitingTask = await waiting.CreateTaskAsync(CancellationToken.None);
        InventorTaskContext.Current = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.GetTaskAsync(waitingTask.TaskId, cts.Token));
    }

    private static async Task<McpTaskInfo> GetWhileEndingAsync(InventorTaskStore store, string taskId, Func<Task> end)
    {
        var ending = Task.Run(async () => { await Task.Delay(60); await end(); });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var state = await store.GetTaskAsync(taskId);
        sw.Stop();
        await ending;
        Assert.NotNull(state);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"tasks/get should wake when the task ends, took {sw.Elapsed}.");
        return state!;
    }
}
