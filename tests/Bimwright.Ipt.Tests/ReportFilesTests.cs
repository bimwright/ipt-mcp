using System.Globalization;
using Bimwright.Ipt.Shared.Reports;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>The add-in's view of the reports the server saves (Reports window).</summary>
public sealed class ReportFilesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ipt-report-files-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Write(string stamp, string id, JObject report)
    {
        report["report_id"] ??= id;
        var path = Path.Combine(_dir, stamp + "-" + id + ".json");
        File.WriteAllText(path, report.ToString());
        return path;
    }

    private static JObject Report(string task, string outcome = "completed") => new()
    {
        ["schema"] = 1, ["task_id"] = task, ["outcome"] = outcome, ["summary"] = "Summary " + task,
        ["body"] = "## Changed\n- Flange 8 mm", ["agent_reported"] = true,
        ["source"] = new JObject { ["server_session"] = "s1", ["target_id"] = "inventor-2027-1" },
        ["calls"] = new JArray(
            new JObject { ["request_id"] = "r1", ["tool"] = "inventor_extrude", ["utc"] = "2026-12-10T08:00:00.0000000Z", ["document_title"] = "Bracket.ipt" },
            new JObject { ["request_id"] = "r2", ["tool"] = "inventor_send_code", ["utc"] = "2026-12-10T08:01:00.0000000Z", ["unconfirmed_change"] = true }),
        ["calls_truncated"] = false,
        ["created_utc"] = "2026-12-10T08:02:00.1000000Z", ["updated_utc"] = "2026-12-10T08:03:00.9000000Z",
    };

    [Fact]
    public void Reports_list_newest_first_with_their_calls_and_unreadable_files_are_skipped()
    {
        Write("20261210T080000000Z", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Report("old"));
        Write("20261210T090000000Z", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Report("new", "failed"));
        File.WriteAllText(Path.Combine(_dir, "20261210T100000000Z-cccccccccccccccccccccccccccccccc.json"), "{ broken");
        File.WriteAllText(Path.Combine(_dir, "20261210T110000000Z-dddddddddddddddddddddddddddddddd.json"), "{\"task_id\":\"no id\"}");

        var reports = ReportFiles.List(_dir);
        Assert.Equal(new[] { "new", "old" }, reports.Select(r => r.TaskId));
        var newest = reports[0];
        Assert.Equal("failed", newest.Outcome);
        Assert.Equal("## Changed\n- Flange 8 mm", newest.Body);
        Assert.Equal("inventor-2027-1", newest.TargetId);
        Assert.Equal(2, newest.Calls.Count);
        Assert.Equal(("inventor_extrude", "Bracket.ipt", false), (newest.Calls[0].Tool, newest.Calls[0].DocumentTitle, newest.Calls[0].UnconfirmedChange));
        Assert.True(newest.Calls[1].UnconfirmedChange);
    }

    [Theory]
    [InlineData("en-GB")]
    [InlineData("he-IL")]
    [InlineData("vi-VN")]
    public void Report_times_are_read_as_written_in_any_culture(string culture)
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var report = Report("t");
            report["created_utc"] = "2026-12-03T10:00:00.1000000+02:00";
            var item = ReportFiles.Read(Write("20261203T080000100Z", "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", report))!;
            Assert.Equal(new DateTimeOffset(2026, 12, 3, 8, 0, 0, 100, TimeSpan.Zero), item.CreatedUtc);
            Assert.Equal(new DateTimeOffset(2026, 12, 10, 8, 3, 0, 900, TimeSpan.Zero), item.UpdatedUtc);
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void Find_takes_only_a_report_id_and_a_missing_folder_is_empty()
    {
        Write("20261210T080000000Z", "0123456789abcdef0123456789abcdef", Report("job"));
        Assert.Equal("job", ReportFiles.Find(_dir, "0123456789ABCDEF0123456789ABCDEF")?.TaskId);
        Assert.Null(ReportFiles.Find(_dir, "ffffffffffffffffffffffffffffffff"));
        Assert.Null(ReportFiles.Find(_dir, "..\\x"));
        Assert.Empty(ReportFiles.List(Path.Combine(_dir, "missing")));
        Assert.Equal(Path.Combine("C:\\data", "reports"), ReportFiles.DirectoryFor("C:\\data"));
    }

    [Fact]
    public void Delete_removes_only_the_named_report_and_ignores_anything_else()
    {
        var keep = Write("20261210T080000000Z", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Report("keep"));
        var gone = Write("20261210T090000000Z", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Report("gone"));
        var other = Path.Combine(_dir, "notes-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbx.json");
        File.WriteAllText(other, "{}");

        ReportFiles.Delete(_dir, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB");   // ids are not case-sensitive

        Assert.False(File.Exists(gone));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(other));
        ReportFiles.Delete(_dir, "*");                                  // not a report id: nothing happens
        ReportFiles.Delete(_dir, "..\\aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        ReportFiles.Delete(Path.Combine(_dir, "missing"), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Assert.True(File.Exists(keep));
        Assert.Equal("keep", Assert.Single(ReportFiles.List(_dir)).TaskId);
    }

    private static string Stamp(int second) =>
        new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc).AddSeconds(second).ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);

    // BW-REPORT-001 RC-PRF-01: with 500 cached files, adding one file opens and parses exactly that one file.
    [Fact]
    public void Cache_reload_parses_only_new_or_changed_files()
    {
        var cache = new ReportFileCache();
        for (var i = 0; i < 500; i++) Write(Stamp(i), Guid.NewGuid().ToString("N"), Report("t" + i));
        Assert.Equal(500, cache.List(_dir).Count);
        Assert.Equal(500, cache.ParsedFileCount);

        Assert.Equal(500, cache.List(_dir).Count);
        Assert.Equal(500, cache.ParsedFileCount);

        Write(Stamp(500), Guid.NewGuid().ToString("N"), Report("t500"));
        var reports = cache.List(_dir);
        Assert.Equal(500, reports.Count);
        Assert.Equal("t500", reports[0].TaskId);
        Assert.Equal(501, cache.ParsedFileCount);
    }

    // BW-REPORT-001 RC-PRF-01: a changed file is read again; a deleted file leaves the list.
    [Fact]
    public void Cache_rereads_a_changed_file_and_drops_a_deleted_one()
    {
        var cache = new ReportFileCache();
        var paths = Enumerable.Range(0, 3).Select(i => Write(Stamp(i), Guid.NewGuid().ToString("N"), Report("t" + i))).ToList();
        Assert.Equal(3, cache.List(_dir).Count);

        var changed = Report("changed and longer");
        changed["report_id"] = Path.GetFileNameWithoutExtension(paths[2])[^32..];
        File.WriteAllText(paths[2], changed.ToString());
        File.SetLastWriteTimeUtc(paths[2], DateTime.UtcNow.AddMinutes(1));
        File.Delete(paths[1]);
        var reports = cache.List(_dir);

        Assert.Equal(4, cache.ParsedFileCount);
        Assert.Equal(new[] { "changed and longer", "t0" }, reports.Select(r => r.TaskId));
    }

    // BW-REPORT-001 RC-PRF-01: a file over the 8 MiB read cap is skipped without being read.
    [Fact]
    public void Cache_skips_files_over_the_read_cap_unread()
    {
        var cache = new ReportFileCache();
        Write(Stamp(0), Guid.NewGuid().ToString("N"), Report("small"));
        var large = Path.Combine(_dir, Stamp(1) + "-" + Guid.NewGuid().ToString("N") + ".json");
        using (var stream = new FileStream(large, FileMode.CreateNew)) stream.SetLength(ReportFileCache.MaxReadBytes + 1);

        var reports = cache.List(_dir);
        cache.List(_dir);

        Assert.Equal("small", Assert.Single(reports).TaskId);
        Assert.Equal(1, cache.ParsedFileCount);
    }

    // BW-REPORT-001 RC-PRF-01 / RC-SEC-02: direct Read enforces the 8 MiB stream cap and MaxDepth = 32.
    [Fact]
    public void Direct_read_refuses_files_over_8_MiB_and_deep_nesting()
    {
        var large = Path.Combine(_dir, Stamp(1) + "-" + Guid.NewGuid().ToString("N") + ".json");
        using (var stream = new FileStream(large, FileMode.CreateNew)) stream.SetLength(ReportFileCache.MaxReadBytes + 1);
        Assert.Null(ReportFiles.Read(large));

        JToken deep = new JObject();
        for (var i = 0; i < 40; i++) deep = new JObject { ["n"] = deep };
        var nested = Report("deep");
        nested["extra"] = deep;
        var nestedPath = Write(Stamp(2), Guid.NewGuid().ToString("N"), nested);
        Assert.Null(ReportFiles.Read(nestedPath));

        var trailingPath = Path.Combine(_dir, Stamp(3) + "-" + Guid.NewGuid().ToString("N") + ".json");
        var valid = Report("trailing");
        valid["report_id"] = Guid.NewGuid().ToString("N");
        File.WriteAllText(trailingPath, valid.ToString() + " trailing");
        Assert.Null(ReportFiles.Read(trailingPath));
    }

    // BW-REPORT-001 RC-PRF-01: a transient IO lock is not permanently negative-cached in ReportFileCache.
    [Fact]
    public void Cache_retries_after_transient_io_lock()
    {
        var cache = new ReportFileCache();
        var path = Write(Stamp(0), Guid.NewGuid().ToString("N"), Report("locked"));
        using (var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Empty(cache.List(_dir));
        }
        Assert.Equal("locked", Assert.Single(cache.List(_dir)).TaskId);
    }

    // BW-REPORT-001 RC-SEC-02: server ReportStore.Get enforces 8 MiB and MaxDepth = 32 caps.
    [Fact]
    public void Server_report_store_refuses_files_over_8_MiB_and_deep_nesting()
    {
        var store = new Bimwright.Ipt.Server.Reports.ReportStore(_dir);
        var largeId = Guid.NewGuid().ToString("N");
        var large = Path.Combine(_dir, Stamp(1) + "-" + largeId + ".json");
        using (var stream = new FileStream(large, FileMode.CreateNew)) stream.SetLength(Bimwright.Ipt.Server.Reports.ReportStore.MaxReadBytes + 1);
        Assert.Null(store.Get(largeId));

        JToken deep = new JObject();
        for (var i = 0; i < 40; i++) deep = new JObject { ["n"] = deep };
        var deepId = Guid.NewGuid().ToString("N");
        var nested = Report("deep");
        nested["extra"] = deep;
        Write(Stamp(2), deepId, nested);
        Assert.Null(store.Get(deepId));
    }
}
