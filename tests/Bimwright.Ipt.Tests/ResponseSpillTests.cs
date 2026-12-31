using System.Text;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Handlers.Assembly;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Security;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// Spec F3-b: oversized send_code stdout / run_baked_tool results spill to
/// <c>%LOCALAPPDATA%\Bimwright\ipt-mcp\spill\</c> (24 h TTL, 50-file cap).
/// </summary>
[Collection("Process-wide privacy state")]
public sealed class ResponseSpillTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-spill-tests-" + Guid.NewGuid().ToString("N"));
    private readonly bool _previousMaskLongTokens = Bimwright.Ipt.Shared.Security.SecretMasker.MaskLongTokens;

    public ResponseSpillTests()
    {
        // These tests assert the default heuristic, independently of the user's opt-out.
        Bimwright.Ipt.Shared.Security.SecretMasker.MaskLongTokens = true;
    }

    public void Dispose()
    {
        Bimwright.Ipt.Shared.Security.SecretMasker.MaskLongTokens = _previousMaskLongTokens;
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void ShouldSpill_AtThreshold()
    {
        Assert.False(ResponseSpillWriter.ShouldSpill(new string('x', ResponseSpillWriter.SpillThresholdBytes)));
        Assert.True(ResponseSpillWriter.ShouldSpill(new string('x', ResponseSpillWriter.SpillThresholdBytes + 1)));
        Assert.False(ResponseSpillWriter.ShouldSpill(null));
        Assert.False(ResponseSpillWriter.ShouldSpill(""));
    }

    [Fact]
    public void Utf8Prefix_DoesNotSplitMultibyteChar()
    {
        // 'ố' is 3 UTF-8 bytes — a cut landing inside it must back off to the char boundary.
        var text = new string('a', 10) + "ố" + new string('b', 10);
        var prefix = ResponseSpillWriter.Utf8Prefix(text, 12);   // cuts inside 'ố'
        Assert.Equal(new string('a', 10), prefix);

        Assert.Equal(text, ResponseSpillWriter.Utf8Prefix(text, 10_000));
        Assert.Equal("", ResponseSpillWriter.Utf8Prefix(null!, 8));
    }

    [Fact]
    public void Write_PersistsContentUnderNamedFile()
    {
        var w = new ResponseSpillWriter(_dir);
        var path = w.Write("send_code", ".txt", "hello spill");

        Assert.True(File.Exists(path));
        Assert.StartsWith(Path.GetFullPath(_dir), path);
        Assert.Matches(@"send_code-\d{8}-\d{6}-[0-9a-f]{8}\.txt$", Path.GetFileName(path));
        Assert.Equal("hello spill", File.ReadAllText(path));
    }

    [Fact]
    public void AttachStdout_SmallOutputStaysInline()
    {
        var data = new JObject();
        ResponseSpillWriter.AttachStdout("send_code", data, "tiny");
        Assert.Equal("tiny", data["stdout"]!.Value<string>());
        Assert.Null(data["stdout_truncated"]);
        Assert.Null(data["stdout_file"]);
    }

    [Fact]
    public void AttachStdout_LargeOutputSpillsWithPrefix()
    {
        var stdout = new string('.', ResponseSpillWriter.SpillThresholdBytes + 1000);
        var data = new JObject();
        ResponseSpillWriter.AttachStdout("send_code", data, stdout, new ResponseSpillWriter(_dir));

        Assert.Equal(true, data["stdout_truncated"]!.Value<bool>());
        var file = data["stdout_file"]!.Value<string>();
        Assert.True(File.Exists(file));
        Assert.Equal(stdout, File.ReadAllText(file));                  // full text spilled
        var inline = data["stdout"]!.Value<string>();
        Assert.True(inline!.Length <= ResponseSpillWriter.InlineKeepBytes);
        Assert.Equal(stdout.Substring(0, inline.Length), inline);      // inline is a true prefix
    }

    [Fact]
    public void AttachResults_LargeArraySpillsWithPreview()
    {
        // pad uses '.' — a run of [A-Za-z0-9+/=]{24,} would trip the pre-spill secret masker.
        var results = new JArray(Enumerable.Range(0, 3000).Select(i => new JObject { ["n"] = i, ["pad"] = new string('.', 30) }));
        Assert.True(ResponseSpillWriter.ShouldSpill(results.ToString(Newtonsoft.Json.Formatting.None)));

        var data = new JObject();
        ResponseSpillWriter.AttachResults("run_baked_tool", data, results, new ResponseSpillWriter(_dir));

        Assert.Null(data["results"]);
        Assert.Equal(true, data["results_truncated"]!.Value<bool>());
        Assert.Equal(3000, data["results_count"]!.Value<int>());
        var file = data["results_file"]!.Value<string>();
        Assert.EndsWith(".json", file);
        Assert.Equal(results.ToString(Newtonsoft.Json.Formatting.None), File.ReadAllText(file));
        Assert.True(data["results_preview"]!.Value<string>()!.Length <= ResponseSpillWriter.InlineKeepBytes);
    }

    [Fact]
    public void AttachResults_SanitizesErrorFieldsBeforeSpill()
    {
        // Review fix: the dispatcher sanitizes error/message fields only AFTER AttachResults
        // returns, so the spill file and results_preview must be cleaned here — a raw path or
        // secret in a step error must not persist to disk.
        var path = @"C:\Users\Somebody\secret-project\part.ipt";
        var secret = "Z9x8Y7w6V5u4T3s2R1q0P9o8N7m6";   // 28 chars — matches the token heuristic
        var results = new JArray(
            new JObject { ["ok"] = false, ["error"] = $"cannot open {path} auth_token \"{secret}\"" },
            new JObject { ["ok"] = true, ["pad"] = new string('.', ResponseSpillWriter.SpillThresholdBytes + 1000) });

        var data = new JObject();
        ResponseSpillWriter.AttachResults("batch_execute", data, results, new ResponseSpillWriter(_dir));

        Assert.Equal(true, data["results_truncated"]!.Value<bool>());
        Assert.Equal(2, data["results_count"]!.Value<int>());

        var spilled = File.ReadAllText(data["results_file"]!.Value<string>()!);
        var preview = data["results_preview"]!.Value<string>()!;
        foreach (var content in new[] { spilled, preview })
        {
            Assert.DoesNotContain(path, content);
            Assert.DoesNotContain(secret, content);
            Assert.Contains("<path>", content);
        }
        // The in-place error-field pass mirrors what the dispatcher does to inline data.
        Assert.Contains("<path>", (string?)results[0]!["error"]);
    }

    [Fact]
    public void AttachResults_SmallArrayStaysInline()
    {
        var data = new JObject();
        var results = new JArray(1, 2, 3);
        ResponseSpillWriter.AttachResults("run_baked_tool", data, results);
        Assert.Equal(3, data["results"]!.Count());
        Assert.Null(data["results_truncated"]);
    }

    [Fact]
    public void Cleanup_DeletesExpiredButNeverEvictsFreshFiles()
    {
        var w = new ResponseSpillWriter(_dir);
        Directory.CreateDirectory(_dir);

        // 3 expired spill files backdated past the 36 h TTL
        for (var i = 0; i < 3; i++)
        {
            var p = Path.Combine(_dir, $"send_code-20250101-000000-0000000{i}.txt");
            File.WriteAllText(p, "x");
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow - TimeSpan.FromHours(37));
        }
        // Eighty young spill files exceed the cleanup cap without permitting early eviction.
        for (var i = 0; i < 80; i++)
        {
            var p = Path.Combine(_dir, $"send_code-20250102-000000-0000{i:x4}.txt");
            File.WriteAllText(p, "x");
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow - TimeSpan.FromMinutes(80 - i));
        }

        var deleted = w.Cleanup(DateTime.UtcNow);
        Assert.Equal(3, deleted);
        Assert.Equal(80, Directory.GetFiles(_dir).Length);
        // Every fresh spill survives, including the oldest, beyond the cleanup batch size.
        var names = Directory.GetFiles(_dir).Select(Path.GetFileName).ToArray();
        Assert.Contains("send_code-20250102-000000-00000036.txt", names);
        Assert.Contains("send_code-20250102-000000-00000000.txt", names);
    }

    [Fact]
    public void Cleanup_EmptyOrMissingDirIsNoOp()
    {
        var w = new ResponseSpillWriter(Path.Combine(_dir, "does-not-exist"));
        Assert.Equal(0, w.Cleanup(DateTime.UtcNow));
    }

    [Theory]
    [InlineData(36, 35, false)]
    [InlineData(36, 37, true)]
    [InlineData(48, 47, false)]
    [InlineData(48, 49, true)]
    public void Cleanup_uses_configured_age_without_count_eviction(int retention, int age, bool expired)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "send_code-20250101-000000-abcdef01.txt"); File.WriteAllText(path, "fixture");
        var now = DateTime.UtcNow; File.SetLastWriteTimeUtc(path, now.AddHours(-age));
        Assert.Equal(expired ? 1 : 0, new ResponseSpillWriter(_dir, retention).Cleanup(now));
        Assert.Equal(!expired, File.Exists(path));
    }

    [Fact]
    public void Cleanup_NeverDeletesNonSpillFilesEvenWhenExpired()
    {
        Directory.CreateDirectory(_dir);
        var config = Path.Combine(_dir, "iptmcp.config.json");
        var notes = Path.Combine(_dir, "notes.txt");
        var part = Path.Combine(_dir, "bracket.ipt");
        foreach (var file in new[] { config, notes, part })
        {
            File.WriteAllText(file, "keep");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - TimeSpan.FromHours(100));
        }

        Assert.Equal(0, new ResponseSpillWriter(_dir).Cleanup(DateTime.UtcNow));
        Assert.True(File.Exists(config));
        Assert.True(File.Exists(notes));
        Assert.True(File.Exists(part));
    }

    [Fact]
    public void Write_And_Cleanup_Refuse_Directory_Junction()
    {
        if (!OperatingSystem.IsWindows()) return;

        Directory.CreateDirectory(_dir);
        var targetDir = Path.Combine(_dir, "real-target");
        var junctionDir = Path.Combine(_dir, "spill-junction");
        Directory.CreateDirectory(targetDir);
        var expiredInTarget = Path.Combine(targetDir, "send_code-20250101-000000-deadbeef.txt");
        File.WriteAllText(expiredInTarget, "do not touch");
        File.SetLastWriteTimeUtc(expiredInTarget, DateTime.UtcNow - TimeSpan.FromHours(72));

        using (var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionDir}\" \"{targetDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            proc.WaitForExit(5000);
            Assert.Equal(0, proc.ExitCode);
        }

        try
        {
            // Leaf junction check works with and without trailing separator.
            Assert.Throws<IOException>(() => Bimwright.Ipt.Shared.Logging.BoundedLogFile.RefuseLink(junctionDir));
            Assert.Throws<IOException>(() => Bimwright.Ipt.Shared.Logging.BoundedLogFile.RefuseLink(junctionDir + Path.DirectorySeparatorChar));

            var writer = new ResponseSpillWriter(junctionDir);
            Assert.Throws<IOException>(() => writer.Write("send_code", ".txt", "must not cross junction"));
            Assert.Single(Directory.GetFiles(targetDir)); // nothing written through junction

            Assert.Throws<IOException>(() => writer.Cleanup(DateTime.UtcNow));
            Assert.True(File.Exists(expiredInTarget)); // nothing deleted across junction
        }
        finally
        {
            try { if (Directory.Exists(junctionDir)) Directory.Delete(junctionDir, recursive: false); } catch { }
        }
    }

    private static int CompactWireDelta(string value)
    {
        static int MeasureString(string s)
        {
            var json = new JObject { ["v"] = s }.ToString(Formatting.None);
            return AgentOutputGuard.Measure(new CallToolResult
            {
                Content = new[] { new TextContentBlock { Text = json } }
            });
        }

        return MeasureString(value) - MeasureString(string.Empty);
    }

    [Fact]
    public void McpWireBytes_Matches_AgentOutputGuard_Measure_Across_Ascii_Unicode_And_Emoji()
    {
        Assert.Equal(0, ResponseSpillWriter.McpWireBytes(null));
        Assert.Equal(0, ResponseSpillWriter.McpWireBytes(string.Empty));

        // Every ASCII code point 0x00..0x7F must match real Newtonsoft -> System.Text.Json serialization.
        for (var i = 0; i <= 0x7F; i++)
        {
            var s = ((char)i).ToString();
            Assert.Equal(CompactWireDelta(s), ResponseSpillWriter.McpWireBytes(s));
        }

        // Non-ASCII characters escaped by Newtonsoft Layer 1 (\u0085, \u2028, \u2029 -> 7 wire bytes).
        foreach (var ch in new[] { '\u0085', '\u2028', '\u2029' })
        {
            var s = ch.ToString();
            Assert.Equal(CompactWireDelta(s), ResponseSpillWriter.McpWireBytes(s));
        }

        var samples = new[]
        {
            "שלום עולם מכלול בורג",                                            // Hebrew
            "Bản vẽ lắp ráp ống nước thải tiếng Việt có dấu ố ệ ữ",          // Vietnamese
            "組立体フレーム鉄骨柱梁座標系",                                     // CJK
            "3/4\" x 1-1/2\" NPT 12'6\" flange",                              // Imperial quotes
            new string('"', 500),                                             // pure quotes (8x)
            string.Concat(Enumerable.Repeat("\\\"", 500)),                    // escaped quotes (12x)
            "🔧📐🔩😀🚀",                                                      // 4-byte UTF-8 emoji (surrogate pairs)
            "<tag attr='a+b&c'>`code`\t\r\n\0\u001F\u007F\u0085\u2028\u2029", // HTML + backtick + controls
        };

        foreach (var sample in samples)
            Assert.Equal(CompactWireDelta(sample), ResponseSpillWriter.McpWireBytes(sample));
    }

    [Fact]
    public void TakePreview_Bounds_Both_Raw_And_Wire_Bytes_Without_Replacement_Chars()
    {
        Assert.Equal(string.Empty, ResponseSpillWriter.TakePreview(null, 128, 256, out var nullTrunc));
        Assert.False(nullTrunc);
        Assert.Equal(string.Empty, ResponseSpillWriter.TakePreview(string.Empty, 128, 256, out var emptyTrunc));
        Assert.False(emptyTrunc);
        Assert.Equal("abc", ResponseSpillWriter.TakePreview("abc", 128, 256, out var shortTrunc));
        Assert.False(shortTrunc);
        Assert.Equal(string.Empty, ResponseSpillWriter.TakePreview("abc", 0, 256, out var zeroRawTrunc));
        Assert.True(zeroRawTrunc);
        Assert.Equal(string.Empty, ResponseSpillWriter.TakePreview("abc", 128, 0, out var zeroWireTrunc));
        Assert.True(zeroWireTrunc);

        var adversarial = new[]
        {
            new string('"', 10_000),
            string.Concat(Enumerable.Repeat("שלום ", 4_000)),
            string.Concat(Enumerable.Repeat("Bản vẽ ống ố ", 2_000)),
            string.Concat(Enumerable.Repeat("組立体座標系", 3_000)),
            string.Concat(Enumerable.Repeat("🔧😀", 3_000)),
        };

        foreach (var text in adversarial)
        {
            var preview = ResponseSpillWriter.TakePreview(text, ResponseSpillWriter.InlineKeepBytes, ResponseSpillWriter.PreviewMaxWireBytes, out var truncated);
            Assert.True(truncated);
            Assert.True(Encoding.UTF8.GetByteCount(preview) <= ResponseSpillWriter.InlineKeepBytes);
            Assert.True(ResponseSpillWriter.McpWireBytes(preview) <= ResponseSpillWriter.PreviewMaxWireBytes);
            Assert.DoesNotContain("\uFFFD", preview);
            Assert.StartsWith(preview, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Spill_Previews_And_Dual_Spilled_SendCode_Stay_Under_Wire_Cap_With_No_False_Warnings()
    {
        var writer = new ResponseSpillWriter(_dir);
        var defaultConfig = new InventorMcpConfig();

        // Quote-heavy + Hebrew + Vietnamese + CJK + 4-byte emoji payload (> 64 KiB raw UTF-8).
        var unit = "\"3/4\\\" שלום ố 組立体 🔧\" ";
        var bigText = string.Concat(Enumerable.Repeat(unit, 2_500));
        Assert.True(ResponseSpillWriter.ShouldSpill(bigText));

        // 1) AttachStdout
        var stdoutData = new JObject { ["ok"] = true };
        ResponseSpillWriter.AttachStdout("send_code", stdoutData, bigText, writer);
        var stdoutPreview = (string)stdoutData["stdout"]!;
        Assert.True(ResponseSpillWriter.McpWireBytes(stdoutPreview) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.DoesNotContain("\uFFFD", stdoutPreview);
        var stdoutGuard = AgentOutputGuard.Evaluate("inventor_send_code", AgentOutputGuardTests.Result(stdoutData), defaultConfig);
        Assert.Equal("pass", stdoutGuard.Action);
        Assert.True(stdoutGuard.FinalBytes < defaultConfig.OutputWarningBytes);

        // 2) AttachResults
        var bigRows = new JArray(Enumerable.Range(0, 1_500).Select(i => new JObject
        {
            ["i"] = i,
            ["label"] = "\"3/4\\\" שלום ố 組立体 🔧\"",
        }));
        var resultsData = new JObject { ["ok"] = true };
        ResponseSpillWriter.AttachResults("batch_execute", resultsData, bigRows, writer);
        var resultsPreview = (string)resultsData["results_preview"]!;
        Assert.True(ResponseSpillWriter.McpWireBytes(resultsPreview) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.DoesNotContain("\uFFFD", resultsPreview);
        var resultsGuard = AgentOutputGuard.Evaluate("inventor_batch_execute", AgentOutputGuardTests.Result(resultsData), defaultConfig);
        Assert.Equal("pass", resultsGuard.Action);
        Assert.True(resultsGuard.FinalBytes < defaultConfig.OutputWarningBytes);

        // 3) AttachResult
        var resultData = new JObject { ["ok"] = true };
        ResponseSpillWriter.AttachResult("send_code", resultData, bigRows, writer);
        var resultPreview = (string)resultData["result_preview"]!;
        Assert.True(ResponseSpillWriter.McpWireBytes(resultPreview) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.DoesNotContain("\uFFFD", resultPreview);
        var resultGuard = AgentOutputGuard.Evaluate("inventor_send_code", AgentOutputGuardTests.Result(resultData), defaultConfig);
        Assert.Equal("pass", resultGuard.Action);
        Assert.True(resultGuard.FinalBytes < defaultConfig.OutputWarningBytes);

        // 4) Dual-spilled send_code carrying BOTH stdout + result_preview simultaneously
        var dual = new JObject
        {
            ["ok"] = true,
            ["error"] = null,
            ["result"] = null,
            ["warnings"] = new JArray(),
            ["transaction_scope"] = "active_document",
            ["mutation_applied"] = JValue.CreateNull(),
        };
        ResponseSpillWriter.AttachStdout("send_code", dual, new string('"', ResponseSpillWriter.SpillThresholdBytes + 2_000), writer);
        ResponseSpillWriter.AttachResult("send_code", dual, bigRows, writer);

        Assert.True((bool)dual["stdout_truncated"]!);
        Assert.True((bool)dual["result_truncated"]!);
        Assert.True(ResponseSpillWriter.McpWireBytes((string)dual["stdout"]!) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.True(ResponseSpillWriter.McpWireBytes((string)dual["result_preview"]!) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.DoesNotContain("\uFFFD", (string)dual["stdout"]!);
        Assert.DoesNotContain("\uFFFD", (string)dual["result_preview"]!);

        var dualGuard = AgentOutputGuard.Evaluate("inventor_send_code", AgentOutputGuardTests.Result(dual), defaultConfig);
        Assert.Equal("pass", dualGuard.Action);
        Assert.True(dualGuard.FinalBytes < defaultConfig.OutputWarningBytes);
    }

    [Fact]
    public void ListOccurrences_AttachFileOutput_Respects_Writer_Sanitizes_Errors_And_Secrets_And_Bounds_Preview()
    {
        var writer = new ResponseSpillWriter(_dir, retentionHours: 48);
        var secretPath = @"C:\Users\Alice\SecretProject\Pump Body.ipt";
        var bearer = "tok_secret_9876543210";
        var apiKey = "sk-abcdefghijklmnop1234";

        var rows = new JArray
        {
            new JObject
            {
                ["name"] = "Bracket:1 password=hunter2",
                ["file"] = @"C:\Jobs\Pump\Bracket.ipt",
                ["mass_g"] = null,
                ["mass_g_error"] = $"Failed reading {secretPath} Bearer {bearer}",
                ["bbox_mm_error"] = "Cannot load Top Frame.iam auth_token=\"secret999\"",
            },
            new JObject
            {
                ["name"] = "Valve:1",
                ["material"] = $"Steel {apiKey}",
                ["error"] = "Bad reference Main Skid.iam",
            },
        };

        var data = new JObject { ["assembly"] = "Top.iam", ["count"] = rows.Count };
        ListOccurrencesHandler.AttachFileOutput("list_occurrences", data, rows, writer);

        var file = (string)data["file"]!;
        Assert.StartsWith(Path.GetFullPath(_dir), file);
        Assert.True(File.Exists(file));
        Assert.Null(data["preview_truncated"]);

        var spilledText = File.ReadAllText(file);
        var preview = Assert.IsType<JArray>(data["preview"]);
        Assert.Equal(2, preview.Count);
        var previewText = preview.ToString(Formatting.None);

        foreach (var content in new[] { spilledText, previewText })
        {
            Assert.DoesNotContain(secretPath, content);
            Assert.DoesNotContain("Pump Body.ipt", content);
            Assert.DoesNotContain("Top Frame.iam", content);
            Assert.DoesNotContain("Main Skid.iam", content);
            Assert.DoesNotContain(bearer, content);
            Assert.DoesNotContain("hunter2", content);
            Assert.DoesNotContain("secret999", content);
            Assert.DoesNotContain(apiKey, content);
            Assert.Contains("<path>", content);
            Assert.Contains("<inventor_file>", content);
        }

        // Legitimate occurrence file column is preserved while *_error paths are redacted.
        Assert.Equal(@"C:\Jobs\Pump\Bracket.ipt", (string?)preview[0]!["file"]);
    }

    [Fact]
    public void ListOccurrences_AttachFileOutput_Bounds_Preview_By_Row_Count_And_Wire_Bytes()
    {
        var writer = new ResponseSpillWriter(_dir);

        // 15 compact rows -> capped at 10 rows with preview_truncated=true.
        var manyRows = new JArray(Enumerable.Range(0, 15).Select(i => new JObject { ["name"] = $"Part:{i}" }));
        var manyData = new JObject { ["assembly"] = "Top.iam", ["count"] = manyRows.Count };
        ListOccurrencesHandler.AttachFileOutput("list_occurrences", manyData, manyRows, writer);
        var manyPreview = Assert.IsType<JArray>(manyData["preview"]);
        Assert.Equal(ListOccurrencesHandler.MaxFilePreviewRows, manyPreview.Count);
        Assert.True((bool)manyData["preview_truncated"]!);
        Assert.Equal(15, JArray.Parse(File.ReadAllText((string)manyData["file"]!)).Count);

        // 10 quote-heavy + Unicode/emoji rows -> bounded under PreviewMaxWireBytes with preview_truncated=true.
        var heavyUnit = string.Concat(Enumerable.Repeat("\"3/4\\\" שלום ố 組立体 🔧\" ", 40));
        var heavyRows = new JArray(Enumerable.Range(0, 10).Select(i => new JObject
        {
            ["name"] = $"Heavy:{i}",
            ["path"] = heavyUnit,
        }));
        var heavyData = new JObject { ["assembly"] = "Top.iam", ["count"] = heavyRows.Count };
        ListOccurrencesHandler.AttachFileOutput("list_occurrences", heavyData, heavyRows, writer);
        var heavyPreview = Assert.IsType<JArray>(heavyData["preview"]);
        Assert.InRange(heavyPreview.Count, 1, 9);
        Assert.True(ResponseSpillWriter.McpWireBytes(heavyPreview.ToString(Formatting.None)) <= ResponseSpillWriter.PreviewMaxWireBytes);
        Assert.True((bool)heavyData["preview_truncated"]!);
        Assert.Equal(10, JArray.Parse(File.ReadAllText((string)heavyData["file"]!)).Count);

        var guard = AgentOutputGuard.Evaluate("inventor_list_occurrences", AgentOutputGuardTests.Result(heavyData), new InventorMcpConfig());
        Assert.Equal("pass", guard.Action);
        Assert.True(guard.FinalBytes < new InventorMcpConfig().OutputWarningBytes);

        // Even a single row exceeding PreviewMaxWireBytes yields an empty preview with preview_truncated=true.
        var hugeRows = new JArray(
            new JObject { ["name"] = "Huge:1", ["path"] = new string('"', 3_000) },
            new JObject { ["name"] = "Tiny:2" });
        var hugeData = new JObject { ["assembly"] = "Top.iam", ["count"] = hugeRows.Count };
        ListOccurrencesHandler.AttachFileOutput("list_occurrences", hugeData, hugeRows, writer);
        Assert.Empty(Assert.IsType<JArray>(hugeData["preview"]));
        Assert.True((bool)hugeData["preview_truncated"]!);
    }

    [Fact]
    public void ErrorSanitizer_SanitizeErrorFields_Sanitizes_Suffixed_Error_Properties()
    {
        var obj = new JObject
        {
            ["file"] = @"C:\Jobs\Pump\Bracket.ipt",
            ["mass_g_error"] = @"COM failed for C:\Users\Alice\Private\Cover.ipt password=secret",
            ["bbox_mm_error"] = "Cannot evaluate Main Skid.iam",
        };

        ErrorSanitizer.SanitizeErrorFields(obj);

        Assert.Equal(@"C:\Jobs\Pump\Bracket.ipt", (string?)obj["file"]);
        Assert.DoesNotContain("Alice", (string?)obj["mass_g_error"]);
        Assert.DoesNotContain("secret", (string?)obj["mass_g_error"]);
        Assert.Contains("<path>", (string?)obj["mass_g_error"]);
        Assert.DoesNotContain("Main Skid.iam", (string?)obj["bbox_mm_error"]);
        Assert.Contains("<inventor_file>", (string?)obj["bbox_mm_error"]);
    }
}
