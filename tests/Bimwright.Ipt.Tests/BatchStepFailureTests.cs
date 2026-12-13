using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Owner decisions Q1/A2 (dwg-mcp 5f8333c, 9d1ef3d): <c>inventor_batch_execute</c> with a failed step is a failed call,
/// rolled back or not: outer <c>ok:false</c> with <c>BATCH_ROLLED_BACK</c> / <c>BATCH_STEP_FAILED</c> and MCP
/// <c>isError=true</c>, with every step result kept. A step fails only by the batch's own step status, never by an
/// <c>ok</c> field inside a step's Inventor data. The protocol tests drive the real server (call-tool filter included)
/// against a fake add-in that answers <c>batch_execute</c> as the current add-in does.
/// </summary>
[Collection("CallLog")]
public sealed class BatchStepFailureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-batch-failure-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldClientName = PluginClient.ClientName;
    private readonly string? _oldFeatureLog = McpFeatureLogging.LogPathOverride;

    public BatchStepFailureTests()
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

    private static readonly JArray ThreeSteps = JArray.Parse(
        """[{"command":"create_sketch","params":{"plane":"XY"}},{"command":"extrude","params":{"sketch_name":"S1","distance_mm":10}},{"command":"close_sketch"}]""");

    private static JObject Step(int index, JToken data) => new() { ["index"] = index, ["ok"] = true, ["data"] = data };

    private static JObject Failed(int index, string error) => new() { ["index"] = index, ["ok"] = false, ["error"] = error };

    // ---- Host-free policy over BatchExecutor's real step results (the add-in path) -----------

    [Fact]
    public void Q1_A2_add_in_marks_a_default_batch_that_stopped_at_step_2_as_rolled_back()
    {
        var outcome = BatchExecutor.Run((JArray)ThreeSteps.DeepClone(), continueOnError: false, (name, _) => name == "extrude"
            ? BatchExecutor.StepResult.Failure("API_ERROR: sketch 'S1' has no closed profile")
            : BatchExecutor.StepResult.Success(new JObject { ["name"] = name }));
        // As BatchExecuteHandler builds it: a failure without continue_on_error aborts the transaction.
        var data = new JObject { ["executed"] = outcome.Results.Count, ["rolled_back"] = outcome.AnyFailed, ["results"] = outcome.Results };

        Assert.True(BatchCommandPolicy.MarkFailedStep(data, ThreeSteps, outcome.Results));

        Assert.Equal(new[] { "ok", "error", "executed", "rolled_back", "results" }, data.Properties().Select(p => p.Name));
        Assert.False((bool)data["ok"]!);
        Assert.Equal(InventorErrorCodes.BATCH_ROLLED_BACK, (string?)data["error"]!["code"]);
        Assert.StartsWith("Step 1 (extrude) failed: API_ERROR: sketch 'S1' has no closed profile.", (string?)data["error"]!["message"]);
        Assert.Contains("rolled back", (string?)data["error"]!["message"]);
        Assert.Equal(2, (int)data["executed"]!);
        Assert.Same(outcome.Results, data["results"]);
    }

    [Fact]
    public void Q1_A2_add_in_decides_from_step_results_that_went_to_a_spill_file()
    {
        var outcome = BatchExecutor.Run((JArray)ThreeSteps.DeepClone(), continueOnError: true, (name, _) => name == "extrude"
            ? BatchExecutor.StepResult.Failure("API_ERROR: boom")
            : BatchExecutor.StepResult.Success(null));
        // continue_on_error commits; the results left the response for a spill file.
        var data = new JObject { ["executed"] = 3, ["rolled_back"] = false, ["results_truncated"] = true, ["results_file"] = @"C:\spill\batch_execute.json" };

        Assert.True(BatchCommandPolicy.MarkFailedStep(data, ThreeSteps, outcome.Results));

        Assert.False((bool)data["ok"]!);
        Assert.Equal(InventorErrorCodes.BATCH_STEP_FAILED, (string?)data["error"]!["code"]);
        Assert.Contains("Step 1 (extrude) failed: API_ERROR: boom", (string?)data["error"]!["message"]);
        Assert.Contains("continue_on_error=true kept the changes", (string?)data["error"]!["message"]);
        Assert.Null(data["results"]);
        Assert.Equal(@"C:\spill\batch_execute.json", (string?)data["results_file"]);
    }

    [Fact]
    public void Q1_A2_an_ok_field_inside_step_data_is_not_a_failed_step()
    {
        var data = new JObject
        {
            ["executed"] = 1, ["rolled_back"] = false,
            ["results"] = new JArray(Step(0, new JObject { ["ok"] = false, ["health"] = "sick" })),
        };
        var before = data.DeepClone();

        Assert.False(BatchCommandPolicy.MarkFailedStep(data, ThreeSteps));
        Assert.True(JToken.DeepEquals(before, data), data.ToString());
    }

    [Fact]
    public void Q1_A2_a_batch_the_add_in_already_marked_is_kept()
    {
        var data = new JObject
        {
            ["ok"] = false, ["error"] = new JObject { ["code"] = InventorErrorCodes.BATCH_STEP_FAILED, ["message"] = "from the add-in" },
            ["executed"] = 2, ["rolled_back"] = false, ["results"] = new JArray(Step(0, new JObject()), Failed(1, "API_ERROR: boom")),
        };
        var before = data.DeepClone();

        Assert.True(BatchCommandPolicy.MarkFailedStep(data, ThreeSteps));
        Assert.True(JToken.DeepEquals(before, data), data.ToString());
    }

    // ---- Real server, sync path ----------------------------------------------------------------

    [Fact]
    public async Task Q1_A2_step_2_failing_by_default_returns_ok_false_and_isError_with_results_kept()
    {
        var results = new JArray(Step(0, new JObject { ["sketch"] = "S1" }), Failed(1, "API_ERROR: sketch 'S1' has no closed profile"));
        using var host = BatchHost(new JObject { ["executed"] = 2, ["rolled_back"] = true, ["results"] = results });

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: false, ct);

            Assert.True(call.IsError);
            var json = Payload(call);
            Assert.False((bool)json["ok"]!);
            Assert.Equal(InventorErrorCodes.BATCH_ROLLED_BACK, (string?)json["error"]!["code"]);
            Assert.StartsWith("Step 1 (extrude) failed: API_ERROR: sketch 'S1' has no closed profile.", (string?)json["error"]!["message"]);
            Assert.Equal(2, (int)json["executed"]!);
            Assert.True((bool)json["rolled_back"]!);
            Assert.True(JToken.DeepEquals(results, json["results"]), json.ToString());
        });

        var sent = Assert.Single(host.Requests);   // never re-sent
        Assert.Equal("batch_execute", (string?)sent["command"]);
        Assert.False((bool)sent["params"]!["continue_on_error"]!);
    }

    [Fact]
    public async Task Q1_A2_step_failing_with_continue_on_error_returns_BATCH_STEP_FAILED_and_keeps_the_committed_steps()
    {
        var results = new JArray(Step(0, new JObject { ["sketch"] = "S1" }), Failed(1, "API_ERROR: boom"), Step(2, new JObject { ["closed"] = true }));
        using var host = BatchHost(new JObject { ["executed"] = 3, ["rolled_back"] = false, ["results"] = results });

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: true, ct);

            Assert.True(call.IsError);
            var json = Payload(call);
            Assert.False((bool)json["ok"]!);
            Assert.Equal(InventorErrorCodes.BATCH_STEP_FAILED, (string?)json["error"]!["code"]);
            Assert.Contains("Step 1 (extrude) failed: API_ERROR: boom", (string?)json["error"]!["message"]);
            Assert.Contains("continue_on_error=true kept the changes", (string?)json["error"]!["message"]);
            Assert.Equal(3, (int)json["executed"]!);
            Assert.False((bool)json["rolled_back"]!);
            Assert.True(JToken.DeepEquals(results, json["results"]), json.ToString());
            Assert.NotNull(json["_report"]);   // the committed steps changed the model: the report reminder stays
        });

        var sent = Assert.Single(host.Requests);
        Assert.True((bool)sent["params"]!["continue_on_error"]!);
    }

    [Fact]
    public async Task Q1_A2_rolled_back_batch_under_continue_on_error_returns_BATCH_ROLLED_BACK()
    {
        // A step whose own rollback failed forces the whole transaction to abort even with continue_on_error.
        var results = new JArray(Failed(0, "API_ERROR: rollback failed"));
        using var host = BatchHost(new JObject { ["executed"] = 1, ["rolled_back"] = true, ["results"] = results });

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: true, ct);

            Assert.True(call.IsError);
            var json = Payload(call);
            Assert.Equal(InventorErrorCodes.BATCH_ROLLED_BACK, (string?)json["error"]!["code"]);
            Assert.StartsWith("Step 0 (create_sketch) failed: API_ERROR: rollback failed.", (string?)json["error"]!["message"]);
            Assert.True(JToken.DeepEquals(results, json["results"]), json.ToString());
        });
        Assert.Single(host.Requests);
    }

    [Fact]
    public async Task Q1_A2_spilled_results_of_a_rolled_back_batch_still_fail()
    {
        var data = new JObject
        {
            ["executed"] = 2, ["rolled_back"] = true, ["results_truncated"] = true,
            ["results_file"] = @"C:\spill\batch_execute-20261213-000000-0123abcd.json", ["results_count"] = 2,
        };
        using var host = BatchHost(data);

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: false, ct);

            Assert.True(call.IsError);
            var json = Payload(call);
            Assert.Equal(InventorErrorCodes.BATCH_ROLLED_BACK, (string?)json["error"]!["code"]);
            Assert.Contains("results_file", (string?)json["error"]!["message"]);
            Assert.Equal((string?)data["results_file"], (string?)json["results_file"]);
        });
        Assert.Single(host.Requests);
    }

    [Fact]
    public async Task Q1_A2_a_failure_the_add_in_marked_is_returned_as_it_came()
    {
        var data = new JObject
        {
            ["ok"] = false,
            ["error"] = new JObject { ["code"] = InventorErrorCodes.BATCH_STEP_FAILED, ["message"] = "Step 1 (extrude) failed: from the add-in." },
            ["executed"] = 2, ["rolled_back"] = false,
            ["results"] = new JArray(Step(0, new JObject()), Failed(1, "API_ERROR: boom")),
        };
        using var host = BatchHost(data);

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: true, ct);

            Assert.True(call.IsError);
            var json = Payload(call);
            Assert.Equal("Step 1 (extrude) failed: from the add-in.", (string?)json["error"]!["message"]);
            Assert.True(JToken.DeepEquals(data["results"], json["results"]), json.ToString());
        });
    }

    [Fact]
    public async Task Q1_A2_batch_whose_steps_all_succeeded_stays_a_success()
    {
        var results = new JArray(Step(0, new JObject { ["sketch"] = "S1" }), Step(1, new JObject { ["feature_name"] = "Extrusion1" }),
            Step(2, new JObject { ["closed"] = true }));
        using var host = BatchHost(new JObject { ["executed"] = 3, ["rolled_back"] = false, ["results"] = results });

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: false, ct);

            Assert.NotEqual(true, call.IsError);
            var json = Payload(call);
            Assert.Null(json["ok"]);
            Assert.Null(json["error"]);
            Assert.Equal(3, (int)json["executed"]!);
            Assert.True(JToken.DeepEquals(results, json["results"]), json.ToString());
        });
    }

    [Fact]
    public async Task Q1_A2_step_whose_inventor_data_says_ok_false_is_not_a_failed_batch()
    {
        // e.g. a constraint step that ran but reports a sick constraint in its own data
        var results = new JArray(Step(0, new JObject { ["ok"] = false, ["health"] = "sick" }));
        using var host = BatchHost(new JObject { ["executed"] = 1, ["rolled_back"] = false, ["results"] = results });

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var call = await CallBatchAsync(client, continueOnError: false, ct);

            Assert.NotEqual(true, call.IsError);
            Assert.Null(Payload(call)["ok"]);
        });
    }

    // ---- Tasks path ----------------------------------------------------------------------------

    [Fact]
    public async Task Q1_A2_batch_called_as_a_task_runs_synchronously_and_reports_isError()
    {
        // inventor_batch_execute is not a task tool: a Tasks opt-in gets the synchronous result, which must fail too.
        var results = new JArray(Step(0, new JObject()), Failed(1, "API_ERROR: boom"));
        using var host = BatchHost(new JObject { ["executed"] = 2, ["rolled_back"] = true, ["results"] = results });

        await WithClientAsync(host.Port, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(new CallToolRequestParams
            {
                Name = "inventor_batch_execute",
                Arguments = new Dictionary<string, JsonElement>
                {
                    ["commands"] = JsonDocument.Parse(ThreeSteps.ToString()).RootElement.Clone(),
                },
            }, ct);

            Assert.False(raw.IsTask);
            Assert.NotNull(raw.Result);
            Assert.True(raw.Result!.IsError);
            var json = Payload(raw.Result);
            Assert.Equal(InventorErrorCodes.BATCH_ROLLED_BACK, (string?)json["error"]!["code"]);
            Assert.True(JToken.DeepEquals(results, json["results"]), json.ToString());
        }, new InventorTaskStore(pollIntervalMs: 25));
        Assert.Single(host.Requests);
    }

    // ---- harness -------------------------------------------------------------------------------

    private static FakeAddIn BatchHost(JObject data) => new((req, reply) => reply(new JObject
    {
        ["id"] = req["id"], ["ok"] = true, ["data"] = data.DeepClone(), ["meta"] = new JObject(),
    }));

    private static async Task<CallToolResult> CallBatchAsync(McpClient client, bool continueOnError, CancellationToken ct)
        => await client.CallToolAsync("inventor_batch_execute", new Dictionary<string, object?>
        {
            ["commands"] = JsonDocument.Parse(ThreeSteps.ToString()).RootElement,
            ["continue_on_error"] = continueOnError,
        }, cancellationToken: ct);

    private static JObject Payload(CallToolResult result) => JObject.Parse(((TextContentBlock)result.Content[0]).Text);

    private async Task WithClientAsync(int port, Func<McpClient, CancellationToken, Task> assertion, InventorTaskStore? store = null)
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
            DocumentTitle = "Part1.ipt",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };
        File.WriteAllText(Path.Combine(_root, $"inventor-2027-{Environment.ProcessId}.json"), JsonConvert.SerializeObject(descriptor));

        var cfg = new InventorMcpConfig { DescriptorDirectory = _root, TimeoutMs = 5000, Toolsets = { "all" } };
        var pluginClient = new PluginClient(cfg).Confirmed();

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
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(c2s.Writer.AsStream(), s2c.Reader.AsStream()),
                new McpClientOptions { ClientInfo = new Implementation { Name = "batch-failure-test", Version = "1" } },
                cancellationToken: cts.Token);
            await assertion(client, cts.Token);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    private sealed class FakeAddIn : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Action<JObject, Action<JObject>> _onRequest;
        private readonly Task _acceptLoop;
        public int Port { get; }
        public ConcurrentQueue<JObject> Requests { get; } = new();

        public FakeAddIn(Action<JObject, Action<JObject>> onRequest)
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
                        // Only commands count: activity reports for server-only tools are not tool calls.
                        if ((string?)req["command"] != "report_tool_activity") Requests.Enqueue(req);
                        JObject? response = null;
                        _onRequest(req, r => response = r);
                        if (response != null)
                        {
                            try { await writer.WriteLineAsync(response.ToString(Formatting.None)); }
                            catch { }
                        }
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
}
