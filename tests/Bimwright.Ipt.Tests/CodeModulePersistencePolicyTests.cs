using System.IO.Pipes;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Bake;
using Bimwright.Ipt.Server.Handlers;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Security;
using Bimwright.Ipt.Shared.ToolBaker;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// R4-01: CodeModuleStore.ValidateSourceForPersistence uses targeted credential-only patterns
/// matching rvt-mcp / dwg-mcp / nwd-mcp, decoupled from SecretMasker's 24-char long-token
/// heuristic so valid Inventor/.NET type names remain storable while SecretMasker stays
/// unchanged for log/journal redaction.
/// </summary>
[Collection("Process-wide privacy state")]
public sealed class CodeModulePersistencePolicyTests : IDisposable
{
    private const string ValidInventorHelperCode = """
        public static class AssemblyInspectionHelpers
        {
            public static int CountLeafParts(AssemblyComponentDefinition asmDef)
            {
                if (asmDef == null) throw new InvalidOperationException("Assembly definition is null.");
                ComponentOccurrencesEnumerator occs = asmDef.Occurrences.AllLeafOccurrences;
                return occs.Count;
            }

            public static bool IsSheetMetal(Document doc)
                => doc is PartDocument part && part.ComponentDefinition is SheetMetalComponentDefinition;
        }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-modpersist-" + Guid.NewGuid().ToString("N"));
    private readonly string _pipeName = "BimwrightIptPersistTests-" + Guid.NewGuid().ToString("N");
    private readonly bool _previousMaskLongTokens = SecretMasker.MaskLongTokens;

    public CodeModulePersistencePolicyTests()
    {
        Directory.CreateDirectory(_dir);
        SecretMasker.MaskLongTokens = true;
    }

    public void Dispose()
    {
        SecretMasker.MaskLongTokens = _previousMaskLongTokens;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public async Task Valid_inventor_code_with_24_char_identifiers_passes_and_saves_when_long_token_masking_is_on()
    {
        Assert.True(SecretMasker.MaskLongTokens);
        // SecretMasker itself remains unchanged for log/journal redaction.
        Assert.DoesNotContain("AssemblyComponentDefinition", SecretMasker.Mask(ValidInventorHelperCode));
        Assert.DoesNotContain("ComponentOccurrencesEnumerator", SecretMasker.Mask(ValidInventorHelperCode));

        // Persistence validation allows ordinary 24+ char Inventor/.NET identifiers.
        Assert.Null(CodeModuleStore.ValidateSourceForPersistence(ValidInventorHelperCode));

        var store = new CodeModuleStore(Path.Combine(_dir, "modules-direct"));
        var savedDirect = store.Save("asm_helpers", ValidInventorHelperCode, "Assembly helpers", Array.Empty<string>(), null);
        Assert.Equal("asm_helpers", savedDirect.Name);
        Assert.True(store.TryGet("asm_helpers", out _, out var storedCode));
        Assert.Equal(ValidInventorHelperCode, storedCode);

        // Real tool path (CodeTools.SaveCodeModule) dry-compiles via add-in pipe and persists cleanly.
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

        var client = new PluginClient(new InventorMcpConfig { DescriptorDirectory = _dir, TimeoutMs = 5000 }).Confirmed();
        var toolStore = new CodeModuleStore(Path.Combine(_dir, "modules-tool"));
        var tools = new CodeTools(client, toolStore);

        using var server = new NamedPipeServerStream(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var replyTask = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, leaveOpen: true);
            using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
            var envelope = JObject.Parse((await reader.ReadLineAsync())!);
            var response = new JObject
            {
                ["id"] = envelope["id"],
                ["ok"] = true,
                ["data"] = new JObject
                {
                    ["ok"] = true,
                    ["signatures"] = new JArray(new JObject
                    {
                        ["module"] = "asm_helpers",
                        ["signatures"] = new JArray("int CountLeafParts(AssemblyComponentDefinition asmDef)"),
                    }),
                },
                ["meta"] = new JObject(),
            };
            await writer.WriteLineAsync(response.ToString(Formatting.None));
        });

        var result = JObject.Parse(await tools.SaveCodeModule("asm_helpers", ValidInventorHelperCode, "Assembly helpers"));
        await replyTask;

        Assert.True(result.Value<bool>("ok"), result.ToString());
        Assert.True(result.Value<bool>("saved"));
        Assert.Equal("asm_helpers", (string?)result["name"]);
        Assert.True(toolStore.TryGet("asm_helpers", out _, out var persisted));
        Assert.Equal(ValidInventorHelperCode, persisted);
    }

    [Theory]
    [InlineData("public static class C { const string K = \"sk-1234567890abcdef\"; }")]
    [InlineData("public static class C { const string H = \"Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9\"; }")]
    [InlineData("public static class C { static string api_key = \"secret123\"; }")]
    [InlineData("public static class C { static string password = \"hunter2\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"access_token\\\": \\\"tok_xyz\\\"}\"; }")]
    [InlineData("public static class C { const string J = @\"{\"\"api_key\"\": \"\"secret123\"\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"authorization\\\": \\\"Basic dXNlcjpwYXNz\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"api-key\\\": \\\"k-123\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"apikey\\\": \\\"k-123\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"password\\\": \\\"hunter2\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"auth_token\\\": \\\"tok_1\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"token\\\": \\\"tok_1\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"refresh_token\\\": \\\"rt_1\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"secret\\\": \\\"sec_1\\\"}\"; }")]
    [InlineData("public static class C { const string J = \"{\\\"client_secret\\\": \\\"cs_1\\\"}\"; }")]
    [InlineData("public static class C { static string access_token = \"tok_xyz\"; }")]
    [InlineData("public static class C { static string client_secret = \"cs_123\"; }")]
    [InlineData("public static class C { static string authorization = \"Basic abc\"; }")]
    [InlineData("public static class C { const string U = \"https://example.test/?auth_token=abc123def456\"; }")]
    [InlineData("public static class C { const string S = \"password = \\\"hunter2\\\"\"; }")]
    [InlineData("public static class C { const string S = @\"api_key = \"\"secret123\"\"\"; }")]
    [InlineData("public static class C { const string Id = \"AKIAIOSFODNN7EXAMPLE\"; }")]
    [InlineData("public static class C { const string Id = \"ASIAIOSFODNN7EXAMPLE\"; }")]
    [InlineData("public static class C { const string Pat = \"ghp_1234567890abcdefghij1234567890abcd\"; }")]
    [InlineData("public static class C { const string Pat = \"github_pat_11AAAAAA0123456789abcdef_XYZ\"; }")]
    [InlineData("public static class C { const string Pem = \"-----BEGIN RSA PRIVATE KEY-----\"; }")]
    public async Task Embedded_credentials_are_rejected_with_INVALID_ARGUMENT(string code)
    {
        Assert.NotNull(CodeModuleStore.ValidateSourceForPersistence(code));

        var modulesDir = Path.Combine(_dir, "rejected-" + Guid.NewGuid().ToString("N"));
        var store = new CodeModuleStore(modulesDir);
        var tools = new CodeTools(new PluginClient(new InventorMcpConfig { DescriptorDirectory = _dir }), store);

        var result = JObject.Parse(await tools.SaveCodeModule("bad_mod", code));
        Assert.False(result.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result["error"]?["code"]);
        Assert.Contains("credential-like", (string?)result["error"]?["message"]);
        Assert.Throws<ArgumentException>(() => store.Save("bad_mod", code, null, Array.Empty<string>(), null));
        Assert.False(Directory.Exists(modulesDir));
    }

    [Fact]
    public async Task Embedded_credentials_in_description_are_rejected_before_dry_compile()
    {
        var modulesDir = Path.Combine(_dir, "rejected-desc-" + Guid.NewGuid().ToString("N"));
        var store = new CodeModuleStore(modulesDir);
        var tools = new CodeTools(new PluginClient(new InventorMcpConfig { DescriptorDirectory = _dir }), store);

        var result = JObject.Parse(await tools.SaveCodeModule("bad_desc", ValidInventorHelperCode, "Uses AKIAIOSFODNN7EXAMPLE"));
        Assert.False(result.Value<bool>("ok"));
        Assert.Equal(InventorErrorCodes.INVALID_ARGUMENT, (string?)result["error"]?["code"]);
        Assert.Contains("credential-like", (string?)result["error"]?["message"]);
        Assert.Throws<ArgumentException>(() => store.Save("bad_desc", ValidInventorHelperCode, "Uses AKIAIOSFODNN7EXAMPLE", Array.Empty<string>(), null));
        Assert.False(Directory.Exists(modulesDir));
    }

    [Fact]
    public void Empty_password_literal_and_ordinary_non_secret_json_keys_remain_storable()
    {
        const string safeCode = """
            public static class SafeHelper
            {
                public static string Meta()
                {
                    const string password = "";
                    const string other = "AssemblyComponentDefinition";
                    const string partTag = "disk-1234567890";
                    const string json = "{\"token_is_appcontainer\": true, \"tokens\": 12, \"page_token\": \"next-2\"}";
                    return password + other + partTag + json;
                }
            }
            """;

        Assert.Null(CodeModuleStore.ValidateSourceForPersistence(safeCode));
    }

    [Fact]
    public async Task Script_bake_acceptance_allows_24_char_inventor_type_names_when_long_token_masking_is_on()
    {
        const string script = "var def = (AssemblyComponentDefinition)((AssemblyDocument)doc).ComponentDefinition; ComponentOccurrencesEnumerator occs = def.Occurrences.AllLeafOccurrences; return occs.Count;";
        var config = new InventorMcpConfig
        {
            BakeDirectory = Path.Combine(_dir, "baked"),
            DescriptorDirectory = _dir,
            EnableAdaptiveBake = true,
        };
        for (var i = 0; i < 3; i++)
            ScriptBake.Observe(config, script, null, JObject.Parse($"{{\"i\":{i}}}"), ok: true, 10);

        using var db = new BakeDb(BakePaths.Db(config));
        db.Migrate();
        var suggestionId = Assert.Single(db.ListSuggestions()).Id;

        var accepted = JObject.Parse(await AcceptBakeSuggestionHandler.HandleAsync(
            db, suggestionId, "count_leaf_occs",
            pluginApply: req =>
            {
                var rec = BakedToolRuntimeCommandFactory.FromApplyRequest(req);
                return Task.FromResult(new JObject
                {
                    ["success"] = true,
                    ["source_code"] = rec.SourceCode,
                    ["params_schema"] = rec.ParamsSchema,
                });
            },
            code: script));

        Assert.True(accepted.Value<bool>("ok"), accepted.ToString());
        Assert.Equal("count_leaf_occs", (string?)accepted["tool_name"]);
    }
}
