using System.IO.Pipes;
using System.Reflection;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Q9 9.2 (rvt-mcp parity): optional <c>expected_hash</c> on inventor_save_code_module and
/// inventor_delete_code_module. A stale hash returns MODULE_CONFLICT and changes nothing; an omitted hash
/// keeps the plain save/delete. Shell cases call the real tool methods against a fake add-in on a named pipe.
/// </summary>
public sealed class CodeModuleExpectedHashTests : IDisposable
{
    private const string Geo = "static double Sq(double x) => x * x;";
    private const string GeoV2 = "static double Sq(double x) => x * x * 1.0;";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-modhash-" + Guid.NewGuid().ToString("N"));
    private readonly string _pipeName = "BimwrightIptTests-" + Guid.NewGuid().ToString("N");
    private readonly PluginClient _client;
    private readonly CodeModuleStore _store;
    private readonly CodeTools _tools;

    public CodeModuleExpectedHashTests()
    {
        Directory.CreateDirectory(_dir);
        var descriptor = new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            InventorYear = 2027,
            ProcessId = Environment.ProcessId,
            HostApp = "Inventor",
            Transport = "pipe",
            PipeName = _pipeName,
            AuthToken = "test-token",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };
        File.WriteAllText(Path.Combine(_dir, "target.json"), JsonConvert.SerializeObject(descriptor));
        _client = new PluginClient(new InventorMcpConfig { DescriptorDirectory = _dir, TimeoutMs = 5000 }).Confirmed();
        _store = new CodeModuleStore(Path.Combine(_dir, "modules"));
        _tools = new CodeTools(_client, _store);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    // Q9 9.2: the parameter is optional in both schemas, so existing callers keep working.
    [Theory]
    [InlineData(nameof(CodeTools.SaveCodeModule))]
    [InlineData(nameof(CodeTools.DeleteCodeModule))]
    public void Expected_hash_is_an_optional_string_parameter(string method)
    {
        var info = typeof(CodeTools).GetMethod(method)!;
        var parameter = Assert.Single(info.GetParameters(), p => p.Name == "expected_hash");
        Assert.Equal(typeof(string), parameter.ParameterType);
        Assert.True(parameter.HasDefaultValue);
        Assert.Null(parameter.DefaultValue);

        var tool = McpServerTool.Create(info, _ => _tools);
        var schema = JObject.Parse(tool.ProtocolTool.InputSchema.GetRawText());
        Assert.NotNull(schema["properties"]?["expected_hash"]);
        Assert.DoesNotContain("expected_hash", (schema["required"] as JArray)?.Select(r => (string)r!) ?? []);
        Assert.Contains("MODULE_CONFLICT", info.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>()!.Description);
    }

    // Q9 9.2: a matching hash replaces the module after the dry compile; the wire call is unchanged.
    [Fact]
    public async Task Save_with_the_current_hash_dry_compiles_and_replaces_the_module()
    {
        await SaveAsync("geo", Geo);
        var current = HashOf("geo");

        var (sent, saved) = await CaptureWithResultAsync(
            () => _tools.SaveCodeModule("geo", GeoV2, expected_hash: current.ToUpperInvariant()), Compiled("geo"));

        Assert.Equal("send_code", (string?)sent["command"]);
        Assert.True(sent["params"]!.Value<bool>("compile_only"));
        Assert.True(saved.Value<bool>("saved"));
        Assert.Equal(SendCodeSource.Hash(GeoV2), (string?)saved["hash"]);
        Assert.Equal(SendCodeSource.Hash(GeoV2), HashOf("geo"));
    }

    // Q9 9.2, FC-ERR-02/03: a stale hash is refused before anything is sent (no add-in is listening here, so a
    // send would fail with a target error instead) and the stored module stays as it was.
    [Fact]
    public async Task Save_with_a_stale_hash_returns_MODULE_CONFLICT_before_anything_is_sent()
    {
        await SaveAsync("geo", Geo);
        var before = HashOf("geo");

        var refused = JObject.Parse(await _tools.SaveCodeModule("geo", GeoV2, expected_hash: "0123456789abcdef"));

        Assert.False(refused.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.MODULE_CONFLICT, (string?)refused["error"]?["code"]);
        Assert.Equal("geo", (string?)refused["data"]?["name"]);
        Assert.False(refused["data"]!.Value<bool>("saved"));
        Assert.Equal(before, HashOf("geo"));
        Assert.Equal(Geo, File.ReadAllText(Path.Combine(_store.Directory, "geo.csx")));
    }

    // Q9 9.2 (rvt-mcp: a missing module never matches): a hash for a name that is not saved is a conflict.
    [Fact]
    public async Task Save_with_a_hash_for_a_module_that_does_not_exist_returns_MODULE_CONFLICT()
    {
        var refused = JObject.Parse(await _tools.SaveCodeModule("geo", Geo, expected_hash: SendCodeSource.Hash(Geo)));

        Assert.Equal(InventorErrorCodes.MODULE_CONFLICT, (string?)refused["error"]?["code"]);
        Assert.Empty(_store.List());
    }

    // Q9 9.2: the hash is checked again under the store lock after the compile, so a module replaced while the
    // add-in compiled the candidate is not overwritten.
    [Fact]
    public async Task Save_refuses_a_module_that_changed_while_the_add_in_compiled_it()
    {
        await SaveAsync("geo", Geo);
        var current = HashOf("geo");
        const string raced = "static double Sq(double x) => x * x * 2.0;";

        var (_, refused) = await CaptureWithResultAsync(
            () => _tools.SaveCodeModule("geo", GeoV2, expected_hash: current), Compiled("geo"),
            beforeReply: () => _store.Save("geo", raced, null, Array.Empty<string>(), null));

        Assert.Equal(InventorErrorCodes.MODULE_CONFLICT, (string?)refused["error"]?["code"]);
        Assert.False(refused["data"]!.Value<bool>("saved"));
        Assert.Equal(SendCodeSource.Hash(raced), HashOf("geo"));
    }

    // Q9 9.2: delete with a stale hash is refused (before the dependents check, as in rvt-mcp); the current hash deletes.
    [Fact]
    public async Task Delete_with_expected_hash_deletes_only_the_listed_version()
    {
        await SaveAsync("geo", Geo);
        await SaveAsync("shapes", "static double Area(double r) => 3.14159 * Sq(r);", "geo");

        var stale = JObject.Parse(await _tools.DeleteCodeModule("geo", expected_hash: "fedcba9876543210"));
        Assert.Equal(InventorErrorCodes.MODULE_CONFLICT, (string?)stale["error"]?["code"]);
        Assert.False(stale["data"]!.Value<bool>("deleted"));
        Assert.Equal(2, _store.List().Count);

        var deleted = JObject.Parse(await _tools.DeleteCodeModule("shapes", expected_hash: HashOf("shapes")));
        Assert.True(deleted.Value<bool>("ok"));
        Assert.Equal("shapes", (string?)deleted["deleted"]);

        var gone = JObject.Parse(await _tools.DeleteCodeModule("shapes", expected_hash: SendCodeSource.Hash("x")));
        Assert.Equal(InventorErrorCodes.MODULE_CONFLICT, (string?)gone["error"]?["code"]);
        Assert.Equal(new[] { "geo" }, _store.List().Select(e => e.Name));
    }

    // Q9 9.2: an omitted hash keeps today's behaviour: plain overwrite, plain delete, INVALID_ARGUMENT when missing.
    [Fact]
    public async Task Omitted_expected_hash_keeps_plain_overwrite_and_delete()
    {
        await SaveAsync("geo", Geo);
        var (_, overwritten) = await CaptureWithResultAsync(() => _tools.SaveCodeModule("geo", GeoV2), Compiled("geo"));
        Assert.True(overwritten.Value<bool>("saved"));
        Assert.Equal(SendCodeSource.Hash(GeoV2), HashOf("geo"));

        Assert.True(JObject.Parse(await _tools.DeleteCodeModule("geo")).Value<bool>("ok"));
        var missing = JObject.Parse(await _tools.DeleteCodeModule("geo"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)missing["error"]?["code"]);
    }

    // Q9 9.2, FC-ERR-02: a malformed hash is INVALID_ARGUMENT for both tools; nothing is sent or changed.
    // ipt-mcp hashes are 16 hex characters, so rvt-mcp's 64-character form is refused too.
    [Theory]
    [InlineData("")]
    [InlineData("xyz")]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789abcdef0")]
    [InlineData("0123456789abcdeg")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public async Task Malformed_expected_hash_is_INVALID_ARGUMENT_for_save_and_delete(string hash)
    {
        await SaveAsync("geo", Geo);
        var before = HashOf("geo");

        var save = JObject.Parse(await _tools.SaveCodeModule("geo", GeoV2, expected_hash: hash));
        var delete = JObject.Parse(await _tools.DeleteCodeModule("geo", expected_hash: hash));

        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)save["error"]?["code"]);
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)delete["error"]?["code"]);
        Assert.Contains("expected_hash", (string?)save["error"]?["message"]);
        Assert.Equal(before, HashOf("geo"));
    }

    private string HashOf(string name) => _store.List().Single(e => e.Name == name).Hash;

    private async Task SaveAsync(string name, string code, params string[] requires)
    {
        var (_, saved) = await CaptureWithResultAsync(
            () => _tools.SaveCodeModule(name, code, requires: requires.Length == 0 ? null : requires), Compiled(name));
        Assert.True(saved.Value<bool>("saved"), saved.ToString());
    }

    private static JObject Compiled(string module) => new()
    {
        ["ok"] = true,
        ["signatures"] = new JArray(new JObject { ["module"] = module, ["signatures"] = new JArray("sig") }),
    };

    private async Task<(JObject Envelope, JObject Result)> CaptureWithResultAsync(
        Func<Task<string>> invoke, JObject data, Action? beforeReply = null)
    {
        using var server = new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var receive = ReceiveOnceAsync(server, data, beforeReply);
        var invokeTask = invoke();
        var envelope = await receive;
        return (envelope, JObject.Parse(await invokeTask));
    }

    private static async Task<JObject> ReceiveOnceAsync(NamedPipeServerStream server, JObject data, Action? beforeReply)
    {
        await server.WaitForConnectionAsync();
        using var reader = new StreamReader(server, leaveOpen: true);
        using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
        var envelope = JObject.Parse((await reader.ReadLineAsync())!);
        beforeReply?.Invoke();
        await writer.WriteLineAsync(new JObject
        {
            ["id"] = envelope["id"],
            ["ok"] = true,
            ["data"] = data,
            ["meta"] = new JObject(),
        }.ToString(Formatting.None));
        return envelope;
    }
}
