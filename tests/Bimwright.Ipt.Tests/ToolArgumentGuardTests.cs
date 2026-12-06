using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

[Collection("CallLog")]
public sealed class ToolArgumentGuardTests
{
    private const string SecretMarker = "TOP-SECRET-BW-ARGS-9f4e2a1b";

    [Fact]
    public async Task Missing_required_parameter_returns_INVALID_ARGUMENT_before_dispatch()
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync("inventor_set_units", "{}");

        Assert.True(result.IsError);
        Assert.NotNull(result.Data);
        Assert.False(result.Data!.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data["error"]?["code"]);
        Assert.Contains("lengthUnit", result.Data["data"]!["missing"]!.Values<string>());
        Assert.Contains(result.Data["data"]!["expected_parameters"]!, p => (string?)p["name"] == "lengthUnit" && p.Value<bool>("required"));
    }

    [Fact]
    public async Task Unknown_key_on_write_tool_returns_INVALID_ARGUMENT_with_did_you_mean()
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync("inventor_set_units", """{"lengthUnit":"mm","extraFlag":true}""");

        Assert.True(result.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data!["error"]?["code"]);
        Assert.Contains("extraFlag", result.Data["data"]!["unknown"]!.Values<string>());

        var typo = await h.CallAsync("inventor_set_units", """{"length_unit":"mm"}""");
        Assert.True(typo.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)typo.Data!["error"]?["code"]);
        Assert.Contains("lengthUnit", typo.Data["data"]!["missing"]!.Values<string>());
        Assert.Equal("lengthUnit", (string?)typo.Data["data"]?["did_you_mean"]?["length_unit"]);
    }

    [Theory]
    [InlineData("inventor_delete_occurrences", """{"selector":"Part:1","dryRun":true}""")]
    [InlineData("inventor_save_all", """{"dryRun":true}""")]
    [InlineData("inventor_create_part", """{"recipe":{"features":[]},"dryRun":true}""")]
    public async Task DryRun_typo_on_mutating_tools_is_rejected_before_dispatch_with_did_you_mean(string tool, string args)
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync(tool, args);

        Assert.True(result.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data!["error"]?["code"]);
        Assert.Contains("dryRun", result.Data["data"]!["unknown"]!.Values<string>());
        Assert.Equal("dry_run", (string?)result.Data["data"]?["did_you_mean"]?["dryRun"]);
    }

    [Theory]
    [InlineData("inventor_list_bodies", """{"maxItems":5}""")]
    [InlineData("inventor_list_parameters", """{"scope":"all"}""")]
    [InlineData("inventor_get_document_info", """{"dryRun":true}""")]
    public async Task Unknown_safety_or_scope_key_on_read_only_tool_is_rejected(string tool, string args)
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync(tool, args);

        Assert.True(result.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data!["error"]?["code"]);
        Assert.NotEmpty(result.Data["data"]!["unknown"]!);
    }

    [Theory]
    [InlineData("inventor_list_occurrences", """{" max_depth ":2}""", null)]
    [InlineData("inventor_list_occurrences", """{" output ":"file"}""", "output")]
    [InlineData("inventor_list_bodies", """{" max_items ":5}""", "max_items")]
    [InlineData("inventor_list_parameters", """{" scope ":"all"}""", null)]
    [InlineData("inventor_get_document_info", "{\"\\tdry_run\\n\":true}", null)]
    public async Task Whitespace_padded_safety_or_scope_keys_on_read_only_tools_are_rejected(
        string tool, string args, string? expectedSuggestion)
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync(tool, args);

        Assert.True(result.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data!["error"]?["code"]);
        Assert.NotEmpty(result.Data["data"]!["unknown"]!);
        if (expectedSuggestion is not null)
        {
            var unknownKey = result.Data["data"]!["unknown"]![0]!.Value<string>()!;
            Assert.Equal(expectedSuggestion, (string?)result.Data["data"]?["did_you_mean"]?[unknownKey]);
        }
    }

    [Fact]
    public async Task Ordinary_unknown_key_on_read_only_tool_succeeds_and_attaches_ignored_arguments()
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync("inventor_get_current_target", """{"extra_note":"ignored"}""");

        Assert.False(result.IsError);
        Assert.NotNull(result.Data);
        var ignored = result.Data!["_ignored_arguments"] as JObject;
        Assert.NotNull(ignored);
        Assert.Contains(ignored!["unknown"]!, item => (string?)item["key"] == "extra_note");
        Assert.Contains("ignored", (string?)ignored["note"]);
    }

    [Fact]
    public async Task Unknown_key_on_send_code_with_null_annotations_is_rejected()
    {
        await using var h = await Harness.StartAsync();

        var result = await h.CallAsync("inventor_send_code", """{"code":"return 1;","compileOnly":true}""");

        Assert.True(result.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data!["error"]?["code"]);
        Assert.Contains("compileOnly", result.Data["data"]!["unknown"]!.Values<string>());
        Assert.Equal("compile_only", (string?)result.Data["data"]?["did_you_mean"]?["compileOnly"]);
    }

    [Fact]
    public async Task Zero_param_tool_with_unknown_key_is_rejected()
    {
        await using var h = await Harness.StartAsync(includeZeroParamWriteTool: true);

        // Real 0-param read-only tool with a safety/scope key (type:"object" without "properties").
        var roScope = await h.CallAsync("inventor_list_available_targets", """{"document":"Part1.ipt"}""");
        Assert.True(roScope.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)roScope.Data!["error"]?["code"]);
        Assert.Contains("document", roScope.Data["data"]!["unknown"]!.Values<string>());

        // 0-param non-read-only tool with an ordinary unknown key.
        var writeZero = await h.CallAsync("inventor_test_zero_param_write", """{"foo":"bar"}""");
        Assert.True(writeZero.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)writeZero.Data!["error"]?["code"]);
        Assert.Contains("foo", writeZero.Data["data"]!["unknown"]!.Values<string>());
    }

    [Fact]
    public async Task Rejected_call_logs_only_keys_and_never_writes_secret_values_to_server_log()
    {
        await using var h = await Harness.StartAsync(enableCallLog: true);

        var result = await h.CallAsync(
            "inventor_delete_occurrences",
            $$$"""{"selector":"Part:1","dryRun":true,"custom_field":"{{{SecretMarker}}}"}""");

        Assert.True(result.IsError);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result.Data!["error"]?["code"]);
        Assert.DoesNotContain(SecretMarker, result.Text);

        var logText = h.ReadLogText();
        Assert.NotEmpty(logText);
        Assert.Contains("\"rejected\":true", logText);
        Assert.Contains("custom_field", logText);
        Assert.DoesNotContain(SecretMarker, logText);
    }

    [McpServerToolType]
    public sealed class ZeroParamWriteProbeTools
    {
        [McpServerTool(Name = "inventor_test_zero_param_write", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false),
         Description("Test-only 0-parameter write tool for ToolArgumentGuard.")]
        public string Ping() => """{"ok":true}""";
    }

    private sealed record CallResult(bool IsError, string Text, JObject? Data);

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-args-guard-" + Guid.NewGuid().ToString("N"));
        private readonly string? _savedClientName = PluginClient.ClientName;
        private readonly string _logPath;
        private readonly bool _enableCallLog;
        private readonly Pipe _c2s = new();
        private readonly Pipe _s2c = new();
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(15));
        private IHost? _host;
        private StreamWriter? _writer;
        private StreamReader? _reader;
        private int _nextId = 2;

        private Harness(bool enableCallLog)
        {
            _enableCallLog = enableCallLog;
            Directory.CreateDirectory(_root);
            _logPath = Path.Combine(_root, "calls.jsonl");
        }

        public static async Task<Harness> StartAsync(bool enableCallLog = false, bool includeZeroParamWriteTool = false)
        {
            var h = new Harness(enableCallLog);
            await h.InitAsync(includeZeroParamWriteTool);
            return h;
        }

        private async Task InitAsync(bool includeZeroParamWriteTool)
        {
            if (_enableCallLog)
                ServerLogger.Configure(true, _logPath);

            var cfg = new InventorMcpConfig
            {
                DescriptorDirectory = _root,
                BakeDirectory = Path.Combine(_root, "baked"),
                EnableSendCode = true,
                EnableToolBaker = true,
                EnableCallLog = _enableCallLog,
                TimeoutMs = 5000,
            };
            var pluginClient = new PluginClient(cfg);
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(cfg);
            builder.Services.AddSingleton<ServerState>();
            builder.Services.AddSingleton(pluginClient);
            builder.Services.AddSingleton(_ => new CodeModuleStore(Path.Combine(_root, "modules")));

            var mcp = builder.Services
                .AddMcpServer()
                .WithStreamServerTransport(_c2s.Reader.AsStream(), _s2c.Writer.AsStream());
            mcp = Program.RegisterCallToolFilter(mcp, cfg);
            var types = Program.ResolveToolTypesForRegistration(cfg).ToList();
            if (includeZeroParamWriteTool)
                types.Add(typeof(ZeroParamWriteProbeTools));
            Program.RegisterToolsets(mcp, types, readOnly: false, pluginClient.GatewayIdentity);

            _host = builder.Build();
            await _host.StartAsync(_deadline.Token);

            _writer = new StreamWriter(_c2s.Writer.AsStream(), new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            _reader = new StreamReader(_s2c.Reader.AsStream(), Encoding.UTF8, leaveOpen: true);

            await _writer.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"bw-args-tests","version":"1.0"}}}""");
            await ReceiveAsync(1);
            await _writer.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
        }

        public async Task<CallResult> CallAsync(string tool, string argumentsJson)
        {
            var id = _nextId++;
            await _writer!.WriteLineAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"tools/call","params":{"name":"{{{tool}}}","arguments": {{{argumentsJson}}} }}""");
            var response = await ReceiveAsync(id);
            var result = (JObject)response["result"]!;
            var text = (string)result["content"]![0]!["text"]!;
            JObject? data = null;
            try { data = JObject.Parse(text); } catch { }
            return new CallResult(result.Value<bool?>("isError") == true, text, data);
        }

        public string ReadLogText()
        {
            if (!File.Exists(_logPath)) return "";
            using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private async Task<JObject> ReceiveAsync(int id)
        {
            while (true)
            {
                var line = await _reader!.ReadLineAsync().WaitAsync(_deadline.Token);
                if (line is null) throw new EndOfStreamException("Server closed MCP stream unexpectedly.");
                var msg = JObject.Parse(line);
                if (msg["id"]?.Type == JTokenType.Integer && msg.Value<int>("id") == id)
                    return msg;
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
                if (_enableCallLog)
                    ServerLogger.Configure(false, ServerLogger.ResolveLogPath(Environment.GetEnvironmentVariable(ServerLogger.LogPathEnvVar)));
                try
                {
                    if (Directory.Exists(_root))
                        Directory.Delete(_root, recursive: true);
                }
                catch (IOException) { }
            }
        }
    }
}
