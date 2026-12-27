using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Bake;
using Bimwright.Ipt.Server.Tools;
using Bimwright.Ipt.Shared.Security;
using Bimwright.Ipt.Shared.ToolBaker;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// R4-02: inventor_create_bake_issue_draft redacts credentials, URLs, Windows/UNC paths, and
/// Inventor filenames across title, description, and PayloadJson while preserving normal
/// suggestion metadata (id, source, score, tool, script_key) even with MaskLongTokens=true.
/// </summary>
[Collection("Process-wide privacy state")]
public sealed class BakeIssueDraftRedactionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ipt-bakedraft-" + Guid.NewGuid().ToString("N"));
    private readonly bool _previousMaskLongTokens = SecretMasker.MaskLongTokens;

    public BakeIssueDraftRedactionTests()
    {
        Directory.CreateDirectory(_root);
        SecretMasker.MaskLongTokens = true;
    }

    public void Dispose()
    {
        SecretMasker.MaskLongTokens = _previousMaskLongTokens;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { }
    }

    private InventorMcpConfig Config() => new()
    {
        BakeDirectory = Path.Combine(_root, "baked"),
        DescriptorDirectory = _root,
        EnableToolBaker = true,
    };

    [Fact]
    public void CreateBakeIssueDraft_redacts_secrets_urls_paths_and_inventor_files_while_preserving_metadata()
    {
        var cfg = Config();
        BakePaths.EnsureDir(cfg);
        const string suggestionId = "sug_0123456789abcdef0123456789abcdef";
        const string scriptKey = "script:0123456789abcdef0123456789abcdef01234567";
        const string toolName = "inventor_export_bodies_sat";
        const string moduleName = "AssemblyComponentDefinitionHelpers";

        var rawPayload = new JObject
        {
            ["tool"] = toolName,
            ["script_key"] = scriptKey,
            ["modules"] = new JArray(moduleName),
            ["output_choices"] = new JArray("mcp_only"),
            ["fixed_args"] = new JObject
            {
                ["win_path"] = @"C:\Users\alice\Confidential\secret.iam",
                ["fwd_path"] = "D:/Projects/SecretClient/housing.ipt",
                ["unc_path"] = @"\\fileserver\eng-private\assembly\top_secret.iam",
                ["part_file"] = "flange_rev3.ipt",
                ["asm_file"] = "main_skid.iam",
                ["drw_file"] = "layout_sheet.idw",
                ["webhook"] = "https://internal.corp.example/hooks/bake?token=leak123",
                ["api_key"] = "raw-json-key-value",
                ["password"] = "hunter2-json",
                ["notes"] = "Use sk-1234567890abcdef and Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9 with api_key = \"secret123\" on bracket_v2.ipt",
            },
        }.ToString(Formatting.None);

        using (var db = new BakeDb(BakePaths.Db(cfg)))
        {
            db.Migrate();
            db.UpsertSuggestion(new BakeSuggestionRecord
            {
                Id = suggestionId,
                ClusterKey = scriptKey,
                Source = "script",
                Title = @"Export C:\Users\alice\Confidential\secret.iam with sk-1234567890abcdef and https://internal.corp.example/title",
                Description = "Repeated run on \\\\fileserver\\eng-private\\pump.ipt and top_assembly.iam and drawing_01.idw using Bearer eyJhbGciOiJIUzI1NiJ9 and api_key = \"desc-secret-99\" via https://internal.corp.example/desc",
                State = BakeSuggestionStates.Open,
                Score = 4.5,
                CreatedAt = DateTimeOffset.UtcNow.ToString("o"),
                UpdatedAt = DateTimeOffset.UtcNow.ToString("o"),
                PayloadJson = rawPayload,
            });
        }

        var tools = new ToolBakerTools(cfg);
        var response = JObject.Parse(tools.CreateBakeIssueDraft(suggestionId));

        Assert.True(response.Value<bool>("ok"), response.ToString());
        var title = (string)response["issue"]!["title"]!;
        var body = (string)response["issue"]!["body"]!;
        var combined = title + "\n" + body;

        // No sensitive data may survive in title or body.
        foreach (var leaked in new[]
        {
            "sk-1234567890abcdef",
            "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9",
            "eyJhbGciOiJIUzI1NiJ9",
            "secret123",
            "desc-secret-99",
            "raw-json-key-value",
            "hunter2-json",
            "internal.corp.example",
            "leak123",
            "alice",
            "Confidential",
            "SecretClient",
            "fileserver",
            "eng-private",
            "secret.iam",
            "housing.ipt",
            "top_secret.iam",
            "pump.ipt",
            "top_assembly.iam",
            "drawing_01.idw",
            "flange_rev3.ipt",
            "main_skid.iam",
            "layout_sheet.idw",
            "bracket_v2.ipt",
        })
        {
            Assert.DoesNotContain(leaked, combined, StringComparison.OrdinalIgnoreCase);
        }

        // Redaction markers are applied.
        Assert.StartsWith("[ToolBaker] ", title);
        Assert.Contains("<path>", title);
        Assert.Contains("<secret>", title);
        Assert.Contains("<url>", title);
        Assert.Contains("<path>", body);
        Assert.Contains("<url>", body);
        Assert.Contains("<inventor_file>", body);
        Assert.Contains("Bearer ***", body);

        // Normal suggestion metadata and long identifiers survive MaskLongTokens=true.
        Assert.Contains("- id: `" + suggestionId + "`", body);
        Assert.Contains("- source: `script`", body);
        Assert.Contains("- score: `4.5`", body);

        // Embedded payload fence stays valid JSON with metadata intact and sensitive leaves redacted.
        var fenceStart = body.IndexOf("```json\n", StringComparison.Ordinal);
        Assert.True(fenceStart >= 0, body);
        var jsonStart = fenceStart + "```json\n".Length;
        var fenceEnd = body.IndexOf("\n```", jsonStart, StringComparison.Ordinal);
        Assert.True(fenceEnd > jsonStart, body);
        var payloadJson = body.Substring(jsonStart, fenceEnd - jsonStart);

        var parsedPayload = JObject.Parse(payloadJson);
        Assert.Equal(toolName, (string?)parsedPayload["tool"]);
        Assert.Equal(scriptKey, (string?)parsedPayload["script_key"]);
        Assert.Equal(moduleName, (string?)parsedPayload["modules"]?[0]);
        Assert.Equal("<path>", (string?)parsedPayload["fixed_args"]?["win_path"]);
        Assert.Equal("<path>", (string?)parsedPayload["fixed_args"]?["fwd_path"]);
        Assert.Equal("<path>", (string?)parsedPayload["fixed_args"]?["unc_path"]);
        Assert.Equal("<inventor_file>", (string?)parsedPayload["fixed_args"]?["part_file"]);
        Assert.Equal("<inventor_file>", (string?)parsedPayload["fixed_args"]?["asm_file"]);
        Assert.Equal("<inventor_file>", (string?)parsedPayload["fixed_args"]?["drw_file"]);
        Assert.Equal("<url>", (string?)parsedPayload["fixed_args"]?["webhook"]);
        Assert.Equal("***", (string?)parsedPayload["fixed_args"]?["api_key"]);
        Assert.Equal("***", (string?)parsedPayload["fixed_args"]?["password"]);
        var notes = (string?)parsedPayload["fixed_args"]?["notes"];
        Assert.NotNull(notes);
        Assert.Contains("<secret>", notes);
        Assert.Contains("Bearer ***", notes);
        Assert.Contains("api_key = \"***\"", notes);
        Assert.Contains("<inventor_file>", notes);
    }

    [Fact]
    public void CreateBakeIssueDraft_redacts_malformed_non_json_payload_fallback()
    {
        var cfg = Config();
        BakePaths.EnsureDir(cfg);
        const string suggestionId = "sug-malformed-1";
        const string rawMalformed = "{not-json path=\"C:\\\\Users\\\\bob\\\\secret.iam\" unc=\"\\\\\\\\srv\\\\share\\\\part.ipt\" url=\"https://internal.local/x\" key=sk-abcdef1234567890 api_key = \\\"pw99\\\" file=sheet.idw}";

        using (var db = new BakeDb(BakePaths.Db(cfg)))
        {
            db.Migrate();
            db.UpsertSuggestion(new BakeSuggestionRecord
            {
                Id = suggestionId,
                ClusterKey = "preset:test",
                Source = "preset",
                Title = "Preset for inventor_list_parameters",
                Description = "Repeated preset",
                State = BakeSuggestionStates.Open,
                Score = 3,
                PayloadJson = rawMalformed,
            });
        }

        var response = JObject.Parse(new ToolBakerTools(cfg).CreateBakeIssueDraft(suggestionId));
        Assert.True(response.Value<bool>("ok"));
        var body = (string)response["issue"]!["body"]!;

        foreach (var leaked in new[] { "bob", "secret.iam", "srv", "part.ipt", "internal.local", "sk-abcdef1234567890", "pw99", "sheet.idw" })
            Assert.DoesNotContain(leaked, body, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("[ToolBaker] Preset for inventor_list_parameters", (string)response["issue"]!["title"]!);
        Assert.Contains("- id: `sug-malformed-1`", body);
        Assert.Contains("- source: `preset`", body);
        Assert.Contains("- score: `3`", body);
    }

    [Theory]
    [MemberData(nameof(RegionalFormats.All), MemberType = typeof(RegionalFormats))]
    public void CreateBakeIssueDraft_writes_the_score_with_a_dot_in_any_regional_format(string culture)
    {
        var cfg = Config();
        BakePaths.EnsureDir(cfg);
        using (var db = new BakeDb(BakePaths.Db(cfg)))
        {
            db.Migrate();
            db.UpsertSuggestion(new BakeSuggestionRecord
            {
                Id = "sug-score",
                ClusterKey = "preset:score",
                Source = "preset",
                Title = "Preset",
                Description = "Repeated preset",
                State = BakeSuggestionStates.Open,
                Score = 4.5,
                PayloadJson = "{}",
            });
        }

        var response = JObject.Parse(RegionalFormats.Run(culture, () => new ToolBakerTools(cfg).CreateBakeIssueDraft("sug-score")));

        Assert.True(response.Value<bool>("ok"), response.ToString());
        Assert.Contains("- score: `4.5`", (string)response["issue"]!["body"]!);
    }

    // BW-REDACT-001 FC-RED-03: real ipt-mcp handler refusals with bare extensions survive both wire and bake redaction.
    [Theory]
    [InlineData("output_path must end in .ipt")]
    [InlineData("must be a full path ending in .ipt")]
    [InlineData("NewPart needs a full path ending in .ipt.")]
    [InlineData("only .ipt, .iam, .idw, .dwg and .ipn files have checkpoints.")]
    [InlineData("not supported for .iam sources")]
    [InlineData("member must be a safe, nonempty file stem, without .ipt: bad")]
    [InlineData("Checkpoint extension must be .ipt, .iam, .idw, .dwg or .ipn.")]
    [InlineData("a part (.ipt) or an assembly (.iam) or `.idw`")]
    [InlineData(@"{""error"":""output_path must end in .ipt""}")]
    public void Redaction_preserves_bare_inventor_extensions(string message)
    {
        Assert.Equal(message, BakeRedactor.RedactForBake(message, maskLongTokens: false));
        Assert.Equal(message, ErrorSanitizer.Sanitize(message));
    }

    // BW-REDACT-001 FC-RED-01 / FC-RED-02 / FC-RED-04: spaced paths, UNC paths, and standalone/quoted filenames are masked on wire.
    [Theory]
    [InlineData(@"Cannot open C:\Users\alice\Client Acme\Valve Housing.ipt for reading.", "Client Acme", "Valve Housing", "<path>")]
    [InlineData(@"Cannot open \\fileserver\Shared Folder\Client Acme\Skid.iam for sync.", "fileserver", "Shared Folder", "<path>")]
    [InlineData(@"Cannot read D:/Projects/Client Acme/Valve.idw from disk.", "Client Acme", "Valve.idw", "<path>")]
    [InlineData(@"Failed to save Tower Bracket.ipt after export.", "Tower Bracket", "Tower Bracket.ipt", "<inventor_file>")]
    [InlineData(@"Component 'Main Skid Rev2.iam' is read-only.", "Main Skid", "Main Skid Rev2.iam", "<inventor_file>")]
    public void ErrorSanitizer_masks_spaced_paths_unc_and_inventor_filenames(string raw, string forbidden1, string forbidden2, string expectedMarker)
    {
        var sanitized = ErrorSanitizer.Sanitize(raw);

        Assert.DoesNotContain(forbidden1, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbidden2, sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(expectedMarker, sanitized);
    }

    [Fact]
    public void ErrorSanitizer_keeps_bare_extension_next_to_real_inventor_filename()
    {
        var sanitized = ErrorSanitizer.Sanitize("No .ipt file named Tower Bracket.ipt; give an .iam path, not Main Skid.iam.");

        Assert.DoesNotContain("Tower Bracket", sanitized);
        Assert.DoesNotContain("Main Skid", sanitized);
        Assert.StartsWith("No .ipt ", sanitized);
        Assert.Contains("; give an .iam path", sanitized);
        Assert.Contains("<inventor_file>", sanitized);
    }

    [Fact]
    public void ErrorSanitizer_keeps_text_after_single_quoted_path()
    {
        var sanitized = ErrorSanitizer.Sanitize(@"'C:\Jobs\O'Brien\Valve.ipt' is in use.");
        Assert.Equal("'<path>' is in use.", sanitized);
    }

    // BW-REDACT-001 FC-RED-05: linear-time redaction on long near-miss input.
    [Fact]
    public void RedactForBake_large_near_miss_completes_quickly()
    {
        var input = string.Join(" ", Enumerable.Repeat("Bracket", 25000)) + ".ipx";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var redacted = BakeRedactor.RedactForBake(input, maskLongTokens: false);
        sw.Stop();

        Assert.Equal(input, redacted);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Redaction took {sw.Elapsed.TotalMilliseconds:N0} ms.");
    }
}
