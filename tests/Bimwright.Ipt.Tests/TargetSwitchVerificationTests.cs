using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Owner decision Q2 (13/12/2026) through the real MCP tools and fake add-ins. A switch_target whose verification
/// fails leaves the previous selection and its confirmed document exactly as they were, and nothing reaches the
/// target that failed (FC-TGT-01, FC-TGT-03). A changed confirmed document blocks writes only, until
/// switch_target(verify=true) confirms again (FC-DOC-04, FC-DOC-05).
/// </summary>
[Collection("CallLog")]
public sealed class TargetSwitchVerificationTests : IDisposable
{
    private const int PidA = 424242;
    private const int PidB = 434343;
    private const string DocA = "doc-a";
    private const string DocB = "doc-b";
    private static readonly DateTime Started = new(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc);
    private static readonly string TargetA = "inventor-2024-" + PidA;
    private static readonly string TargetB = "inventor-2024-" + PidB;

    // The selection as inventor_get_current_target reports it (ipt-mcp has no generation counter).
    private static readonly string[] BindingKeys =
    {
        "bound", "target_id", "process_id", "selected_by", "document_confirmed", "confirmed_document_id", "confirmed_document_title",
    };

    private readonly string _root = Directory.CreateTempSubdirectory("ipt-switch-verify-").FullName;
    private readonly ConcurrentDictionary<int, TargetDescriptor> _live = new();
    private readonly ConcurrentDictionary<int, TargetBinding.ProcessProbe> _processes = new();

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void AddTarget(int pid, string transport, int port = 0, string? pipeName = null, bool documentTarget = true)
    {
        _live[pid] = new TargetDescriptor
        {
            TargetId = "inventor-2024-" + pid, ProcessId = pid, InventorYear = 2024, HostApp = "Inventor",
            Transport = transport, Port = port, PipeName = pipeName, AuthToken = "tok-" + pid,
            DocumentTitle = $"model-{pid}.ipt", LastHeartbeatUtc = DateTimeOffset.UtcNow,
            Capabilities = documentTarget ? DocumentTargetFixture.Capabilities : null,
        };
        _processes[pid] = new TargetBinding.ProcessProbe(true, Started);
    }

    private InventorMcpConfig Config() => new()
    {
        DescriptorDirectory = _root,
        BakeDirectory = Path.Combine(_root, "baked"),
        ReportDirectory = Path.Combine(_root, "reports"),
        EnableSendCode = true,
        EnableToolBaker = true,
        EnableCallLog = false,
        // A call that is never answered times out after 1 s + the 5 s transport grace.
        TimeoutMs = 1000,
    };

    private PluginClient Client() =>
        new(Config(), pid => _processes.TryGetValue(pid, out var p) ? p : new TargetBinding.ProcessProbe(false, null))
        {
            ListTargetsOverride = () => _live.Values.OrderBy(t => t.ProcessId).ToArray(),
        };

    private static JObject Args(int pid, bool verify = true, bool rebind = false) =>
        new() { ["target"] = "pid:" + pid, ["verify"] = verify, ["rebind"] = rebind };

    private static JObject BindingFields(JObject current) =>
        new(BindingKeys.Select(key => new JProperty(key, current[key]?.DeepClone())));

    private static void AssertSameBinding(JObject expected, JObject actual, string where)
    {
        var observed = BindingFields(actual);
        Assert.True(JToken.DeepEquals(expected, observed),
            where + ": expected " + expected.ToString(Formatting.None) + " but was " + observed.ToString(Formatting.None));
    }

    private static async Task<JObject> CurrentTarget(Rpc rpc)
    {
        var current = await rpc.CallAsync("inventor_get_current_target", new JObject());
        Assert.False(current.IsError, current.Text);
        return (JObject)current.Data;
    }

    private static Task<Call> SetUnits(Rpc rpc) => rpc.CallAsync("inventor_set_units", new JObject { ["lengthUnit"] = "mm" });

    private static string? ExpectedDocument(JObject request) => (string?)request["document_target"]?["expected_document_id"];

    private static async Task<JObject> ConfirmA(Rpc rpc)
    {
        var confirmed = await rpc.CallAsync("inventor_switch_target", Args(PidA));
        Assert.False(confirmed.IsError, confirmed.Text);
        Assert.True(confirmed.Data.Value<bool>("document_confirmed"));
        var current = await CurrentTarget(rpc);
        Assert.Equal(PidA, current.Value<int>("process_id"));
        Assert.Equal(DocA, (string?)current["confirmed_document_id"]);
        Assert.Equal("switch_target", (string?)current["selected_by"]);
        return BindingFields(current);
    }

    [Fact]
    public async Task FC_TGT_01_unbound_switch_verifies_and_selects_B_with_its_document()
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        using var hostB = new FakeAddIn(TargetB, DocB);
        AddTarget(PidA, "tcp", hostA.Port);
        AddTarget(PidB, "tcp", hostB.Port);
        await using var rpc = await Rpc.StartAsync(Client());
        Assert.False((await CurrentTarget(rpc)).Value<bool>("bound"));

        var result = await rpc.CallAsync("inventor_switch_target", Args(PidB));

        Assert.False(result.IsError, result.Text);
        Assert.True(result.Data.Value<bool>("ok"));
        Assert.Equal(DocB, (string?)result.Data["confirmed_document_id"]);
        var current = await CurrentTarget(rpc);
        Assert.True(current.Value<bool>("bound"));
        Assert.Equal(PidB, current.Value<int>("process_id"));
        Assert.Equal(DocB, (string?)current["confirmed_document_id"]);
        Assert.Equal("switch_target", (string?)current["selected_by"]);

        var write = await SetUnits(rpc);

        Assert.False(write.IsError, write.Text);
        Assert.Equal(new[] { "document_target", "set_units" }, hostB.Handled.ToArray());
        Assert.Equal(DocB, ExpectedDocument(hostB.Last("set_units")));
        Assert.Empty(hostA.Requests);
    }

    // FC-TGT-01 / FC-TGT-03: A is confirmed, the agent leaves it with rebind=true, and B cannot be verified.
    [Theory]
    [InlineData("unreachable", InventorErrorCodes.TARGET_UNAVAILABLE)]
    [InlineData("busy", InventorErrorCodes.TARGET_BUSY)]
    [InlineData("older_plugin", InventorErrorCodes.PAIRING_REQUIRED)]
    [InlineData("host_busy", InventorErrorCodes.HOST_BUSY)]
    [InlineData("no_document", InventorErrorCodes.API_ERROR)]
    [InlineData("addin_timeout", InventorErrorCodes.TIMEOUT)]
    [InlineData("no_answer", InventorErrorCodes.TIMEOUT)]
    public async Task FC_TGT_01_failed_verification_of_B_keeps_A_and_its_document(string failure, string code)
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        AddTarget(PidA, "tcp", hostA.Port);
        using var b = await TargetB_ThatFails(failure);
        await using var rpc = await Rpc.StartAsync(Client());
        var before = await ConfirmA(rpc);

        var result = await rpc.CallAsync("inventor_switch_target", Args(PidB, rebind: true));

        Assert.True(result.IsError, result.Text);
        Assert.False(result.Data.Value<bool>("ok"));
        Assert.Equal(code, (string?)result.Data["error"]?["code"]);
        AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the failed switch");
        var expectedAtB = failure is "unreachable" or "busy" or "older_plugin" ? Array.Empty<string>() : new[] { "document_target" };
        Assert.Equal(expectedAtB, b.Host?.Commands ?? Array.Empty<string>());
        // The refusal says that the selection did not move.
        Assert.Contains("selection is unchanged", (string?)result.Data["error"]?["message"]);
        Assert.Equal(TargetA, (string?)result.Data["data"]?["selected_target_id"]);

        // A following write and read still go to A, with A's confirmed document.
        var write = await SetUnits(rpc);
        Assert.False(write.IsError, write.Text);
        Assert.Equal("set_units", hostA.Handled.Last());
        Assert.Equal(DocA, ExpectedDocument(hostA.Last("set_units")));
        var read = await rpc.CallAsync("inventor_list_parameters", new JObject());
        Assert.False(read.IsError, read.Text);
        Assert.Equal("list_parameters", hostA.Handled.Last());

        // Zero commands reached B after the failure.
        AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the write and read");
        Assert.Equal(expectedAtB, b.Host?.Commands ?? Array.Empty<string>());
    }

    // Nothing moves to B either when no Inventor was selected before the call.
    [Fact]
    public async Task FC_TGT_01_failed_verification_from_no_selection_selects_nothing()
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        AddTarget(PidA, "tcp", hostA.Port);
        AddTarget(PidB, "tcp", ClosedPort());
        await using var rpc = await Rpc.StartAsync(Client());

        var result = await rpc.CallAsync("inventor_switch_target", Args(PidB));

        Assert.True(result.IsError, result.Text);
        Assert.Equal(InventorErrorCodes.TARGET_UNAVAILABLE, (string?)result.Data["error"]?["code"]);
        var current = await CurrentTarget(rpc);
        Assert.False(current.Value<bool>("bound"));
        Assert.Contains("selection is unchanged", (string?)result.Data["error"]?["message"]);
        Assert.Equal(JTokenType.Null, result.Data["data"]?["selected_target_id"]?.Type);
        // Two live sessions and no selection: the write is refused, and it is not sent anywhere.
        var write = await SetUnits(rpc);
        Assert.True(write.IsError, write.Text);
        Assert.Equal(InventorErrorCodes.AMBIGUOUS_TARGET, (string?)write.Data["error"]?["code"]);
        Assert.Empty(hostA.Requests);
    }

    // FC-DOC-02: re-verifying the selected Inventor confirms the document that is active now, without rebind.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FC_DOC_02_same_pid_reverification_confirms_the_active_document(bool documentChanged)
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        AddTarget(PidA, "tcp", hostA.Port);
        await using var rpc = await Rpc.StartAsync(Client());
        var before = await ConfirmA(rpc);
        if (documentChanged) hostA.Activate(DocB);

        var result = await rpc.CallAsync("inventor_switch_target", Args(PidA));

        Assert.False(result.IsError, result.Text);
        var expected = (JObject)before.DeepClone();
        if (documentChanged)
        {
            expected["confirmed_document_id"] = DocB;
            expected["confirmed_document_title"] = "B.ipt";
        }
        AssertSameBinding(expected, await CurrentTarget(rpc), "get_current_target after re-verification");

        var write = await SetUnits(rpc);

        Assert.False(write.IsError, write.Text);
        Assert.Equal("set_units", hostA.Handled.Last());
        Assert.Equal(documentChanged ? DocB : DocA, ExpectedDocument(hostA.Last("set_units")));
    }

    // FC-DOC-04 / FC-DOC-05: with another document active, reads and state commands run; a write reaches the add-in's
    // document check and its handler does not run; after switch_target(verify=true) confirms the new document it runs.
    [Fact]
    public async Task FC_DOC_05_changed_document_runs_reads_and_refuses_writes_until_switch_target_verifies_it()
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        AddTarget(PidA, "tcp", hostA.Port);
        await using var rpc = await Rpc.StartAsync(Client());
        var before = await ConfirmA(rpc);
        hostA.Activate(DocB);
        var handled = hostA.Handled.Count;

        foreach (var tool in new[] { "inventor_get_document_state", "inventor_list_parameters", "inventor_health",
                     "inventor_get_current_target", "inventor_list_available_targets" })
        {
            var read = await rpc.CallAsync(tool, new JObject());
            Assert.False(read.IsError, tool + ": " + read.Text);
        }
        Assert.Equal(new[] { "get_document_state", "list_parameters", "health" }, hostA.Handled.Skip(handled).ToArray());
        AssertSameBinding(before, await CurrentTarget(rpc), "get_current_target after the reads");

        var refused = await SetUnits(rpc);

        Assert.True(refused.IsError, refused.Text);
        Assert.Equal(InventorErrorCodes.DOCUMENT_CHANGED, (string?)refused.Data["error"]?["code"]);
        Assert.Equal(DocA, ExpectedDocument(hostA.Last("set_units")));
        Assert.DoesNotContain("set_units", hostA.Handled);

        var confirmed = await rpc.CallAsync("inventor_switch_target", Args(PidA));

        Assert.False(confirmed.IsError, confirmed.Text);
        Assert.Equal(DocB, (string?)(await CurrentTarget(rpc))["confirmed_document_id"]);
        var write = await SetUnits(rpc);
        Assert.False(write.IsError, write.Text);
        Assert.Equal("set_units", hostA.Handled.Last());
        Assert.Equal(DocB, ExpectedDocument(hostA.Last("set_units")));
    }

    // FC-DOC-03 / FC-DOC-05: before any confirmation reads run, and a write is refused before it is sent.
    [Fact]
    public async Task FC_DOC_03_unconfirmed_target_runs_reads_and_does_not_send_writes()
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        AddTarget(PidA, "tcp", hostA.Port);
        await using var rpc = await Rpc.StartAsync(Client());
        var selected = await rpc.CallAsync("inventor_switch_target", Args(PidA, verify: false));
        Assert.False(selected.IsError, selected.Text);
        Assert.False(selected.Data.Value<bool>("document_confirmed"));

        foreach (var tool in new[] { "inventor_get_document_state", "inventor_list_parameters" })
        {
            var read = await rpc.CallAsync(tool, new JObject());
            Assert.False(read.IsError, tool + ": " + read.Text);
        }
        var write = await SetUnits(rpc);

        Assert.Equal(new[] { "get_document_state", "list_parameters" }, hostA.Handled.ToArray());
        Assert.True(write.IsError, write.Text);
        Assert.Equal(InventorErrorCodes.TARGET_UNCONFIRMED, (string?)write.Data["error"]?["code"]);
        Assert.DoesNotContain("set_units", hostA.Commands);
    }

    // FC-TGT-01: while B is being verified, A is still the selection, so a call made meanwhile goes to A.
    [Fact]
    public async Task FC_TGT_01_calls_during_verification_of_B_still_go_to_A()
    {
        using var hostA = new FakeAddIn(TargetA, DocA);
        using var hostB = new FakeAddIn(TargetB, DocB) { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        AddTarget(PidA, "tcp", hostA.Port);
        AddTarget(PidB, "tcp", hostB.Port);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var client = Client();
        var tools = new MetaTools(client);
        Assert.True(JObject.Parse(await tools.SwitchTarget("pid:" + PidA, verify: true, ct: timeout.Token)).Value<bool>("document_confirmed"));

        var switching = tools.SwitchTarget("pid:" + PidB, verify: true, rebind: true, ct: timeout.Token);
        await hostB.VerifyArrived.Task.WaitAsync(timeout.Token);

        var during = JObject.Parse(tools.GetCurrentTarget());
        Assert.Equal(PidA, during.Value<int>("process_id"));
        Assert.Equal(DocA, (string?)during["confirmed_document_id"]);
        await client.SendAsync("list_parameters", new JObject(), timeout.Token);
        Assert.Equal("list_parameters", hostA.Handled.Last());
        Assert.Equal(new[] { "document_target" }, hostB.Commands);

        hostB.Hold.SetResult();
        var switched = JObject.Parse(await switching);

        Assert.True(switched.Value<bool>("ok"), switched.ToString());
        var after = JObject.Parse(tools.GetCurrentTarget());
        Assert.Equal(PidB, after.Value<int>("process_id"));
        Assert.Equal(DocB, (string?)after["confirmed_document_id"]);
    }

    // ---- B targets that cannot be verified ----

    private sealed class FailingTarget : IDisposable
    {
        public FakeAddIn? Host { get; init; }
        public IDisposable? Other { get; init; }
        public void Dispose() { Host?.Dispose(); Other?.Dispose(); }
    }

    private async Task<FailingTarget> TargetB_ThatFails(string failure)
    {
        switch (failure)
        {
            case "unreachable":
                AddTarget(PidB, "tcp", ClosedPort());
                return new FailingTarget();
            case "busy":
            {
                // The add-in's only pipe instance is held by another connection: the connect times out (TARGET_BUSY).
                var pipeName = "ipt-switch-busy-" + Guid.NewGuid().ToString("N");
                var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
                var occupant = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
                await Task.WhenAll(server.WaitForConnectionAsync(), occupant.ConnectAsync());
                AddTarget(PidB, "pipe", pipeName: pipeName);
                return new FailingTarget { Other = new Disposables(occupant, server) };
            }
        }
        var host = new FakeAddIn(TargetB, DocB);
        host.DocumentTargetReply = failure switch
        {
            "host_busy" => r => FakeAddIn.Fail(r, InventorErrorCodes.HOST_BUSY, "document_target was not started: a dialog is open in Inventor."),
            "no_document" => r => FakeAddIn.Ok(r, new JObject { ["protocol"] = DocumentTargetPolicy.Protocol }),
            "addin_timeout" => r => FakeAddIn.Fail(r, InventorErrorCodes.TIMEOUT, "document_target did not finish in time."),
            "no_answer" => _ => null,
            _ => null,
        };
        AddTarget(PidB, "tcp", host.Port, documentTarget: failure != "older_plugin");
        return new FailingTarget { Host = host };
    }

    private static int ClosedPort()
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        return port;
    }

    private sealed class Disposables(params IDisposable[] items) : IDisposable
    {
        public void Dispose() { foreach (var item in items) item.Dispose(); }
    }

    /// <summary>
    /// A fake Inventor add-in on TCP. Like the real one it runs <see cref="DocumentTargetPolicy.Check"/> against its active
    /// document before a handler (FC-DOC-04); <see cref="Handled"/> lists the commands whose handler ran.
    /// </summary>
    private sealed class FakeAddIn : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _targetId;
        private volatile string _activeDocumentId;

        public FakeAddIn(string targetId, string documentId)
        {
            _targetId = targetId;
            _activeDocumentId = documentId;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }
        public ConcurrentQueue<JObject> Requests { get; } = new();
        public ConcurrentQueue<string> Handled { get; } = new();
        public string[] Commands => Requests.Select(r => (string)r["command"]!).ToArray();

        /// <summary>Replaces the reply to document_target; a null reply is never sent.</summary>
        public Func<JObject, JObject?>? DocumentTargetReply { get; set; }

        /// <summary>When set, document_target waits for it before replying.</summary>
        public TaskCompletionSource? Hold { get; init; }

        public TaskCompletionSource VerifyArrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Activate(string documentId) => _activeDocumentId = documentId;

        public JObject Last(string command) => Requests.Last(r => (string?)r["command"] == command);

        private static string Title(string documentId) => documentId == DocA ? "A.ipt" : "B.ipt";

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch { return; }
                _ = Task.Run(() => Serve(client));
            }
        }

        private async Task Serve(TcpClient client)
        {
            try
            {
                using (client)
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                    var line = await reader.ReadLineAsync(_stop.Token);
                    if (string.IsNullOrWhiteSpace(line)) return;
                    var request = JObject.Parse(line);
                    Requests.Enqueue(request);
                    var reply = await Reply(request);
                    if (reply is null) { await Task.Delay(Timeout.Infinite, _stop.Token); return; }
                    await writer.WriteLineAsync(reply.ToString(Formatting.None));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) { }
        }

        private async Task<JObject?> Reply(JObject request)
        {
            var command = (string?)request["command"] ?? "";
            var active = _activeDocumentId;
            if (command == "report_tool_activity") return Ok(request, new JObject { ["ok"] = true });
            if (command == "document_target")
            {
                VerifyArrived.TrySetResult();
                if (Hold is { } hold) await hold.Task.WaitAsync(_stop.Token);
                if (DocumentTargetReply is { } custom) return custom(request);
                Handled.Enqueue(command);
                return Ok(request, new JObject
                {
                    ["protocol"] = DocumentTargetPolicy.Protocol, ["document_id"] = active, ["document_title"] = Title(active),
                });
            }
            var isReadOnly = !ToolCatalog.IsKnownCommand(command) || ToolCatalog.IsReadOnly(command);
            var refusal = DocumentTargetPolicy.Check(command, isReadOnly, request["params"] as JObject,
                request["document_target"]?.ToObject<DocumentTargetEnvelope>(), active, Title(active));
            if (refusal is { } refused) return Fail(request, refused.Code, refused.Message);
            Handled.Enqueue(command);
            return Ok(request, new JObject { ["ok"] = true });
        }

        internal static JObject Ok(JObject request, JObject data) =>
            new() { ["id"] = request["id"], ["ok"] = true, ["data"] = data, ["meta"] = new JObject() };

        internal static JObject Fail(JObject request, string code, string message) => new()
        {
            ["id"] = request["id"], ["ok"] = false, ["error"] = new JObject { ["code"] = code, ["message"] = message }, ["meta"] = new JObject(),
        };

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    // ---- In-process MCP server over stdio pipes ----

    private sealed record Call(bool IsError, string Text, JToken Data);

    private sealed class Rpc : IAsyncDisposable
    {
        private readonly Pipe _c2s = new();
        private readonly Pipe _s2c = new();
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(90));
        private readonly string? _savedClientName = PluginClient.ClientName;
        private IHost? _host;
        private StreamWriter? _writer;
        private StreamReader? _reader;
        private int _nextId = 2;

        public static async Task<Rpc> StartAsync(PluginClient client)
        {
            var cfg = client.Config;
            var rpc = new Rpc();
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(cfg);
            builder.Services.AddSingleton<ServerState>();
            builder.Services.AddSingleton(client);
            builder.Services.AddSingleton(_ => new CodeModuleStore(Path.Combine(cfg.DescriptorDirectory, "modules")));
            var mcp = builder.Services.AddMcpServer().WithStreamServerTransport(rpc._c2s.Reader.AsStream(), rpc._s2c.Writer.AsStream());
            mcp = Program.RegisterCallToolFilter(mcp, cfg);
            Program.RegisterToolsets(mcp, Program.ResolveToolTypesForRegistration(cfg), readOnly: false, client.GatewayIdentity);
            rpc._host = builder.Build();
            await rpc._host.StartAsync(rpc._deadline.Token);
            rpc._writer = new StreamWriter(rpc._c2s.Writer.AsStream(), new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            rpc._reader = new StreamReader(rpc._s2c.Reader.AsStream(), Encoding.UTF8, leaveOpen: true);
            await rpc._writer.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"bw-switch-tests","version":"1.0"}}}""");
            await rpc.ReceiveAsync(1);
            await rpc._writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
            return rpc;
        }

        public async Task<Call> CallAsync(string tool, JObject arguments)
        {
            var id = _nextId++;
            var request = new JObject
            {
                ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = tool, ["arguments"] = arguments },
            };
            await _writer!.WriteLineAsync(request.ToString(Formatting.None));
            var result = (JObject)(await ReceiveAsync(id))["result"]!;
            var text = (string)result["content"]![0]!["text"]!;
            return new Call(result.Value<bool?>("isError") == true, text, JToken.Parse(text));
        }

        private async Task<JObject> ReceiveAsync(int id)
        {
            while (true)
            {
                var line = await _reader!.ReadLineAsync().WaitAsync(_deadline.Token);
                if (line is null) throw new EndOfStreamException("Server closed MCP stream unexpectedly.");
                var message = JObject.Parse(line);
                if (message["id"]?.Type == JTokenType.Integer && message.Value<int>("id") == id) return message;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                _writer?.Dispose();
                _reader?.Dispose();
                _c2s.Writer.Complete();
                _s2c.Reader.Complete();
                if (_host is not null)
                {
                    await _host.StopAsync(TimeSpan.FromSeconds(5));
                    _host.Dispose();
                }
            }
            finally
            {
                _deadline.Dispose();
                PluginClient.ClientName = _savedClientName;
            }
        }
    }
}
