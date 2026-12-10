using Bimwright.Ipt.Shared.Infrastructure;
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
}
