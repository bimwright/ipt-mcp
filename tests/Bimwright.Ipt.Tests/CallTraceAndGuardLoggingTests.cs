using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// End-to-end verification through the real MCP call-tool filter (Program.RegisterCallToolFilter),
/// AgentOutputGuard, ServerLogger, MetaTools and PluginClient:
/// - Nested verification calls (document_target inside inventor_switch_target) link via parent_request_id.
/// - confirmed_document_path is surfaced from document_target so same-named files in different folders stay distinct.
/// - Journal finish entries reflect the post-guard client outcome (RESPONSE_TOO_LARGE / spilled / pass) while
///   preserving raw plugin_ok and plugin_response_bytes separately.
/// - Pre-dispatch refusals (HOST_BUSY / TARGET_BUSY) vs post-dispatch uncertain outcomes (TIMEOUT / dropped stream)
///   carry machine-readable execution_state / outcome_unknown / retry_safe metadata.
/// </summary>
[Collection("CallLog")]
public sealed class CallTraceAndGuardLoggingTests : IDisposable
{
    private const int PidA = 515151;
    private static readonly DateTime Started = new(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
    private static readonly string TargetA = "inventor-2027-" + PidA;

    private readonly string _root = Directory.CreateTempSubdirectory("ipt-call-trace-").FullName;
    private readonly ConcurrentDictionary<int, TargetDescriptor> _live = new();
    private readonly ConcurrentDictionary<int, TargetBinding.ProcessProbe> _processes = new();

    private string JournalPath => Path.Combine(_root, "calls.jsonl");

    public CallTraceAndGuardLoggingTests()
    {
        ServerLogger.Configure(true, JournalPath);
    }

    public void Dispose()
    {
        ServerLogger.Configure(false, ServerLogger.ResolveLogPath(Environment.GetEnvironmentVariable(ServerLogger.LogPathEnvVar)));
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void AddTarget(int pid, int port, string? title = "valve.iam", string? path = null)
    {
        _live[pid] = new TargetDescriptor
        {
            TargetId = "inventor-2027-" + pid,
            ProcessId = pid,
            InventorYear = 2027,
            HostApp = "Inventor",
            Transport = "tcp",
            Port = port,
            AuthToken = "tok-" + pid,
            DocumentTitle = title,
            DocumentPath = path,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
            Capabilities = DocumentTargetFixture.Capabilities,
        };
        _processes[pid] = new TargetBinding.ProcessProbe(true, Started);
    }

    private InventorMcpConfig Config(int outputBudgetBytes = 64 * 1024, int timeoutMs = 1500) => new(ServerLayout.ForRoot(_root))
    {
        DescriptorDirectory = _root,
        BakeDirectory = Path.Combine(_root, "baked"),
        ReportDirectory = Path.Combine(_root, "reports"),
        EnableSendCode = true,
        EnableToolBaker = true,
        EnableCallLog = true,
        EnableOutputGuard = true,
        OutputWarningBytes = Math.Min(1024, outputBudgetBytes / 2),
        OutputStrongWarningBytes = Math.Min(2048, (outputBudgetBytes * 3) / 4),
        OutputBudgetBytes = outputBudgetBytes,
        TimeoutMs = timeoutMs,
    };

    private PluginClient Client(InventorMcpConfig cfg) =>
        new(cfg, pid => _processes.TryGetValue(pid, out var p) ? p : new TargetBinding.ProcessProbe(false, null))
        {
            ListTargetsOverride = () => _live.Values.OrderBy(t => t.ProcessId).ToArray(),
        };

    private JObject[] ReadJournal()
    {
        if (!File.Exists(JournalPath)) return Array.Empty<JObject>();
        using var fs = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(fs);
        var list = new List<JObject>();
        while (reader.ReadLine() is { } line)
            if (!string.IsNullOrWhiteSpace(line)) list.Add(JObject.Parse(line));
        return list.ToArray();
    }

    [Fact]
    public async Task SwitchTargetVerifyLinksDocumentTargetToParentRequestAndExposesConfirmedDocumentPath()
    {
        var activePath = @"D:\models\dirA\valve.iam";
        var activeDocId = "doc-dirA";
        using var host = new ScriptedAddIn(req =>
        {
            var cmd = (string?)req["command"];
            if (cmd == "document_target")
                return Ok(req, new JObject
                {
                    ["protocol"] = DocumentTargetPolicy.Protocol,
                    ["document_id"] = activeDocId,
                    ["document_title"] = "valve.iam",
                    ["document_path"] = activePath,
                });
            return Ok(req, new JObject { ["accepted"] = true });
        });
        AddTarget(PidA, host.Port, title: "valve.iam", path: @"D:\stale\valve.iam");
        await using var rpc = await Rpc.StartAsync(Client(Config()));

        var sw1 = await rpc.CallAsync("inventor_switch_target", new JObject { ["target"] = "pid:" + PidA, ["verify"] = true });
        Assert.False(sw1.IsError, sw1.Text);
        Assert.Equal("valve.iam", (string?)sw1.Data["confirmed_document_title"]);
        Assert.Equal(activePath, (string?)sw1.Data["confirmed_document_path"]);

        var cur1 = await rpc.CallAsync("inventor_get_current_target", new JObject());
        Assert.False(cur1.IsError, cur1.Text);
        Assert.Equal(activePath, (string?)cur1.Data["confirmed_document_path"]);

        // Switching to a second file with the exact same title in another folder exposes the new path.
        activePath = @"D:\models\dirB\valve.iam";
        activeDocId = "doc-dirB";
        var sw2 = await rpc.CallAsync("inventor_switch_target", new JObject { ["target"] = "pid:" + PidA, ["verify"] = true });
        Assert.False(sw2.IsError, sw2.Text);
        Assert.Equal("valve.iam", (string?)sw2.Data["confirmed_document_title"]);
        Assert.Equal(activePath, (string?)sw2.Data["confirmed_document_path"]);

        var entries = ReadJournal();
        var swFinishes = entries.Where(e => (string?)e["phase"] == "finish" && (string?)e["tool"] == "inventor_switch_target").ToArray();
        Assert.Equal(2, swFinishes.Length);
        var docFinishes = entries.Where(e => (string?)e["phase"] == "finish" && (string?)e["tool"] == "document_target").ToArray();
        Assert.Equal(2, docFinishes.Length);

        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(JTokenType.Null, swFinishes[i]["parent_request_id"]!.Type);
            Assert.Equal("pass", (string?)swFinishes[i]["guard_action"]);
            var parentId = (string)swFinishes[i]["request_id"]!;
            Assert.Equal(parentId, (string?)docFinishes[i]["parent_request_id"]);
            Assert.True((bool)docFinishes[i]["plugin_ok"]!);
            Assert.Contains(entries, e => (string?)e["phase"] == "start"
                && (string?)e["tool"] == "document_target"
                && (string?)e["parent_request_id"] == parentId);
        }
    }

    [Fact]
    public async Task OversizedReadOnlyResponseJournalsFinalFailureWhilePreservingPluginOutcome()
    {
        using var host = new ScriptedAddIn(req =>
        {
            var cmd = (string?)req["command"];
            if (cmd == "get_document_state")
                return Ok(req, new JObject
                {
                    ["document"] = "valve.iam",
                    ["blob"] = new string('x', 9000),
                }, durationMs: 37);
            return Ok(req, new JObject { ["accepted"] = true });
        });
        AddTarget(PidA, host.Port);
        await using var rpc = await Rpc.StartAsync(Client(Config(outputBudgetBytes: 4096)));

        var call = await rpc.CallAsync("inventor_get_document_state", new JObject());
        Assert.True(call.IsError);
        Assert.Equal("RESPONSE_TOO_LARGE", (string?)call.Data["error"]!["code"]);

        var finish = Assert.Single(ReadJournal(),
            e => (string?)e["phase"] == "finish" && (string?)e["tool"] == "get_document_state");
        Assert.False((bool)finish["success"]!);
        Assert.Equal("RESPONSE_TOO_LARGE", (string?)finish["error_code"]);
        Assert.Equal("rejected_too_large", (string?)finish["guard_action"]);
        Assert.True((bool)finish["plugin_ok"]!);
        Assert.Equal(37L, (long)finish["plugin_duration_ms"]!);
        Assert.True((long)finish["plugin_response_bytes"]! > 4096);
        Assert.True((long)finish["response_bytes"]! <= 4096);
        Assert.False((bool)finish["data_ok"]!);
        Assert.Equal(JTokenType.Null, finish["parent_request_id"]!.Type);
    }

    [Fact]
    public async Task OversizedSendCodeSpillJournalsGuardActionSpilledAndBothByteCounts()
    {
        using var host = new ScriptedAddIn(req =>
        {
            var cmd = (string?)req["command"];
            if (cmd == "document_target")
                return Ok(req, new JObject
                {
                    ["protocol"] = DocumentTargetPolicy.Protocol,
                    ["document_id"] = "doc-1",
                    ["document_title"] = "valve.iam",
                    ["document_path"] = @"D:\models\valve.iam",
                });
            if (cmd == "send_code")
                return Ok(req, new JObject
                {
                    ["ok"] = true,
                    ["stdout"] = new string('a', 9000),
                    ["result"] = "done",
                }, durationMs: 55);
            return Ok(req, new JObject { ["accepted"] = true });
        });
        AddTarget(PidA, host.Port);
        await using var rpc = await Rpc.StartAsync(Client(Config(outputBudgetBytes: 4096)));

        Assert.False((await rpc.CallAsync("inventor_switch_target", new JObject { ["target"] = "pid:" + PidA, ["verify"] = true })).IsError);
        var call = await rpc.CallAsync("inventor_send_code", new JObject { ["code"] = "return 1;" });
        Assert.False(call.IsError, call.Text);
        Assert.True((bool)call.Data["readback_required"]!);
        Assert.True(File.Exists((string)call.Data["response_file"]!));

        var finish = Assert.Single(ReadJournal(),
            e => (string?)e["phase"] == "finish" && (string?)e["tool"] == "send_code");
        Assert.True((bool)finish["success"]!);
        Assert.Equal("spilled", (string?)finish["guard_action"]);
        Assert.True((bool)finish["plugin_ok"]!);
        Assert.Equal(55L, (long)finish["plugin_duration_ms"]!);
        Assert.True((long)finish["plugin_response_bytes"]! > 4096);
        Assert.True((long)finish["response_bytes"]! <= 4096);
        Assert.Equal((string)call.Data["response_file"]!, (string?)finish["result"]!["response_file"]);
    }

    [Fact]
    public async Task SendCodeScriptFailureStaysDistinctFromOutputGuardAndTransportErrors()
    {
        using var host = new ScriptedAddIn(req =>
        {
            var cmd = (string?)req["command"];
            if (cmd == "document_target")
                return Ok(req, new JObject
                {
                    ["protocol"] = DocumentTargetPolicy.Protocol,
                    ["document_id"] = "doc-1",
                    ["document_title"] = "valve.iam",
                });
            if (cmd == "send_code")
                return Ok(req, new JObject
                {
                    ["ok"] = false,
                    ["stdout"] = "",
                    ["error"] = "compile error: CS1002",
                }, durationMs: 12);
            return Ok(req, new JObject { ["accepted"] = true });
        });
        AddTarget(PidA, host.Port);
        await using var rpc = await Rpc.StartAsync(Client(Config()));

        Assert.False((await rpc.CallAsync("inventor_switch_target", new JObject { ["target"] = "pid:" + PidA, ["verify"] = true })).IsError);
        var call = await rpc.CallAsync("inventor_send_code", new JObject { ["code"] = "broken" });
        Assert.True(call.IsError);

        var finish = Assert.Single(ReadJournal(),
            e => (string?)e["phase"] == "finish" && (string?)e["tool"] == "send_code");
        Assert.True((bool)finish["success"]!);
        Assert.True((bool)finish["plugin_ok"]!);
        Assert.False((bool)finish["data_ok"]!);
        Assert.Equal("pass", (string?)finish["guard_action"]);
        Assert.Equal(JTokenType.Null, finish["error_code"]!.Type);
    }

    [Fact]
    public async Task HostBusyAndTimeoutAndDroppedStreamExposeExplicitExecutionState()
    {
        var mode = "busy";
        using var host = new ScriptedAddIn(req =>
        {
            var cmd = (string?)req["command"];
            if (cmd == "document_target")
                return Ok(req, new JObject
                {
                    ["protocol"] = DocumentTargetPolicy.Protocol,
                    ["document_id"] = "doc-1",
                    ["document_title"] = "valve.iam",
                });
            if (cmd == "set_units")
            {
                return mode switch
                {
                    "busy" => Fail(req, InventorErrorCodes.HOST_BUSY, "A modal dialog is open."),
                    "timeout" => Fail(req, InventorErrorCodes.TIMEOUT, "Command still running on STA."),
                    "drop" => null, // close socket without replying
                    _ => Ok(req, new JObject { ["ok"] = true }),
                };
            }
            return Ok(req, new JObject { ["accepted"] = true });
        });
        AddTarget(PidA, host.Port);
        await using var rpc = await Rpc.StartAsync(Client(Config(timeoutMs: 1500)));

        Assert.False((await rpc.CallAsync("inventor_switch_target", new JObject { ["target"] = "pid:" + PidA, ["verify"] = true })).IsError);

        // 1. Pre-dispatch HOST_BUSY -> not_started, retry_safe=true
        mode = "busy";
        var busy = await rpc.CallAsync("inventor_set_units", new JObject { ["lengthUnit"] = "mm" });
        Assert.True(busy.IsError);
        Assert.Equal("HOST_BUSY", (string?)busy.Data["error"]!["code"]);
        Assert.Equal("not_started", (string?)busy.Data["data"]!["execution_state"]);
        Assert.True((bool)busy.Data["data"]!["retry_safe"]!);

        // 2. Post-dispatch TIMEOUT -> uncertain, outcome_unknown=true, retry_safe=false
        mode = "timeout";
        var timedOut = await rpc.CallAsync("inventor_set_units", new JObject { ["lengthUnit"] = "mm" });
        Assert.True(timedOut.IsError);
        Assert.Equal("TIMEOUT", (string?)timedOut.Data["error"]!["code"]);
        Assert.Equal("uncertain", (string?)timedOut.Data["data"]!["execution_state"]);
        Assert.True((bool)timedOut.Data["data"]!["outcome_unknown"]!);
        Assert.False((bool)timedOut.Data["data"]!["retry_safe"]!);

        // 3. Dropped stream after dispatch -> TARGET_UNAVAILABLE with uncertain + outcome_unknown=true
        mode = "drop";
        var dropped = await rpc.CallAsync("inventor_set_units", new JObject { ["lengthUnit"] = "mm" });
        Assert.True(dropped.IsError);
        Assert.Equal("TARGET_UNAVAILABLE", (string?)dropped.Data["error"]!["code"]);
        Assert.Equal("uncertain", (string?)dropped.Data["data"]!["execution_state"]);
        Assert.True((bool)dropped.Data["data"]!["outcome_unknown"]!);
        Assert.False((bool)dropped.Data["data"]!["retry_safe"]!);
    }

    private static JObject Ok(JObject req, JObject data, long durationMs = 5) =>
        new() { ["id"] = req["id"], ["ok"] = true, ["data"] = data, ["meta"] = new JObject { ["duration_ms"] = durationMs } };

    private static JObject Fail(JObject req, string code, string message) =>
        new() { ["id"] = req["id"], ["ok"] = false, ["error"] = new JObject { ["code"] = code, ["message"] = message }, ["meta"] = new JObject { ["duration_ms"] = 5 } };

    private sealed class ScriptedAddIn : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<JObject, JObject?> _handler;

        public int Port { get; }

        public ScriptedAddIn(Func<JObject, JObject?> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(ServeAsync);
        }

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch { break; }
                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                    var line = await reader.ReadLineAsync(_stop.Token);
                    if (line is null) return;
                    var req = JObject.Parse(line);
                    var reply = _handler(req);
                    if (reply is null) return; // drop without replying
                    var bytes = Encoding.UTF8.GetBytes(reply.ToString(Formatting.None) + "\n");
                    await stream.WriteAsync(bytes, _stop.Token);
                    await stream.FlushAsync(_stop.Token);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    private sealed record Call(bool IsError, string Text, JToken Data);

    private sealed class Rpc : IAsyncDisposable
    {
        private readonly Pipe _c2s = new();
        private readonly Pipe _s2c = new();
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));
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
            await rpc._writer.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"bw-p1-tests","version":"1.0"}}}""");
            await rpc.ReceiveAsync(1);
            await rpc._writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
            return rpc;
        }

        public async Task<Call> CallAsync(string tool, JObject arguments)
        {
            var id = _nextId++;
            var request = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = "tools/call",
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
