using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Reports;

/// <summary>One write the gateway recorded for a report (see the server's <c>ReportTracker</c>).</summary>
public sealed record ReportCall(string Tool, string? DocumentTitle, DateTimeOffset? Utc, bool UnconfirmedChange);

/// <summary>One saved agent report, as the server wrote it (schema 1).</summary>
public sealed record ReportItem(
    string ReportId,
    string TaskId,
    string Outcome,
    string Summary,
    string? Body,
    DateTimeOffset? CreatedUtc,
    DateTimeOffset? UpdatedUtc,
    string? TargetId,
    IReadOnlyList<ReportCall> Calls,
    bool CallsTruncated);

/// <summary>
/// The reports the MCP server saves in <c>&lt;data&gt;\reports\</c> (<c>yyyyMMddTHHmmssfffZ-&lt;id&gt;.json</c>,
/// newest 500 kept). The add-in reads them and deletes one only when the user asks in the Reports window.
/// Host-free; reading never throws for a missing folder or an unreadable file.
/// </summary>
public static class ReportFiles
{
    /// <summary>The server keeps this many reports; the window never lists more.</summary>
    public const int MaxListed = 500;

    public static string DirectoryFor(string dataRoot) => Path.Combine(dataRoot, "reports");

    /// <summary>A report id is 32 hexadecimal digits (a GUID in "N" format).</summary>
    public static bool IsReportId(string? id) =>
        id is { Length: 32 } && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    /// <summary>Newest first (file names sort by time). Unreadable files are skipped.</summary>
    public static IReadOnlyList<ReportItem> List(string directory)
    {
        var items = new List<ReportItem>();
        foreach (var path in Files(directory).Take(MaxListed))
            if (Read(path) is { } item) items.Add(item);
        return items;
    }

    /// <summary>The report with this id, or null.</summary>
    public static ReportItem? Find(string directory, string reportId)
    {
        if (!IsReportId(reportId)) return null;
        var path = Files(directory).FirstOrDefault(f =>
            Path.GetFileNameWithoutExtension(f).EndsWith("-" + reportId, StringComparison.OrdinalIgnoreCase));
        return path == null ? null : Read(path);
    }

    /// <summary>
    /// Deletes the local report file with this id in top-level <c>reports\</c> (imported reports live in
    /// <see cref="Storage.ImportedReportStore"/>). A malformed id or missing file deletes nothing; an undeletable
    /// file throws so the window can report the failure.
    /// </summary>
    public static void Delete(string directory, string reportId)
    {
        if (!IsReportId(reportId) || !Directory.Exists(directory)) return;
        foreach (var path in Directory.GetFiles(directory, "*-" + reportId + ".json"))
            if (Path.GetFileNameWithoutExtension(path).EndsWith("-" + reportId, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
    }

    /// <summary>Parses one report file; null when it cannot be read or is not a report.</summary>
    public static ReportItem? Read(string path) => TryRead(path, out var item, out _) ? item : null;

    internal static bool TryRead(string path, out ReportItem? item, out bool ioError)
    {
        item = null;
        ioError = false;
        JObject json;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!TryReadBoundedUtf8(stream, ReportFileCache.MaxReadBytes, out var content)) return false;
            // Timestamps stay text: a culture-dependent DateTime conversion must not shift them.
            using var reader = new JsonTextReader(new StringReader(content)) { DateParseHandling = DateParseHandling.None, MaxDepth = 32 };
            if (JToken.ReadFrom(reader) is not JObject obj) return false;
            while (reader.Read())
                if (reader.TokenType != JsonToken.Comment) return false;
            json = obj;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
        {
            ioError = true;
            return false;
        }
        catch (JsonException) { return false; }

        var id = Str(json, "report_id");
        if (!IsReportId(id)) return false;
        var calls = new List<ReportCall>();
        foreach (var call in json["calls"] as JArray ?? new JArray())
        {
            if (call is not JObject c || Str(c, "tool") is not { } tool) continue;
            calls.Add(new ReportCall(tool, Str(c, "document_title"), Time(c, "utc"),
                c["unconfirmed_change"] is JValue { Type: JTokenType.Boolean } u && (bool)u));
        }
        item = new ReportItem(
            id!.ToLowerInvariant(),
            Str(json, "task_id") ?? "",
            Str(json, "outcome") ?? "",
            Str(json, "summary") ?? "",
            Str(json, "body"),
            Time(json, "created_utc"),
            Time(json, "updated_utc"),
            Str(json["source"] as JObject, "target_id"),
            calls,
            json["calls_truncated"] is JValue { Type: JTokenType.Boolean } t && (bool)t);
        return true;
    }

    private static bool TryReadBoundedUtf8(FileStream stream, long maxBytes, out string text)
    {
        if (stream.CanSeek && stream.Length > maxBytes) { text = ""; return false; }
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        long total = 0;
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > maxBytes) { text = ""; return false; }
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        text = reader.ReadToEnd();
        return true;
    }

    internal static IEnumerable<string> Files(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return Array.Empty<string>();
            return Directory.GetFiles(directory, "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    private static string? Str(JObject? obj, string key) =>
        obj?[key] is JValue { Type: JTokenType.String } v ? (string?)v : null;

    private static DateTimeOffset? Time(JObject obj, string key) =>
        Str(obj, key) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value) ? value : null;
}

/// <summary>
/// <see cref="ReportFiles.List"/> for a window that reloads often (BW-REPORT-001 RC-PRF-01): a file whose write time
/// and length are unchanged since the last call is not read again, a file over <see cref="MaxReadBytes"/> is skipped
/// unread, and a deleted file leaves the cache. Safe from any thread; file reads hold no lock.
/// </summary>
public sealed class ReportFileCache
{
    /// <summary>Report files larger than this are skipped without being read.</summary>
    public const long MaxReadBytes = 8L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private int _parsedFiles;

    /// <summary>Files opened and parsed since this cache was created (test counter).</summary>
    public int ParsedFileCount => Volatile.Read(ref _parsedFiles);

    /// <summary>Newest first, paired with file names so local and imported reports merge by UTC timestamp filename.</summary>
    internal IReadOnlyList<(string FileName, ReportItem Item)> ListWithNames(string directory)
    {
        var items = new List<(string FileName, ReportItem Item)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ReportFiles.Files(directory).Take(ReportFiles.MaxListed))
        {
            seen.Add(path);
            FileInfo file;
            (DateTime WriteUtc, long Length) stamp;
            try
            {
                file = new FileInfo(path);
                if (!file.Exists) continue;
                stamp = (file.LastWriteTimeUtc, file.Length);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException) { continue; }
            Entry? cached;
            lock (_gate) _entries.TryGetValue(path, out cached);
            if (cached != null && cached.Stamp == stamp)
            {
                if (cached.Item != null) items.Add((file.Name, cached.Item));
                continue;
            }
            ReportItem? item = null;
            if (stamp.Length <= MaxReadBytes)
            {
                Interlocked.Increment(ref _parsedFiles);
                if (!ReportFiles.TryRead(path, out item, out var ioError) && ioError)
                {
                    lock (_gate) _entries.Remove(path);
                    continue;
                }
            }
            bool stable;
            try
            {
                file.Refresh();
                stable = file.Exists && (file.LastWriteTimeUtc, file.Length) == stamp;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                stable = false;
            }
            if (stable)
                lock (_gate) _entries[path] = new Entry(stamp, item);
            if (item != null) items.Add((file.Name, item));
        }
        lock (_gate)
        {
            foreach (var stale in _entries.Keys.Where(k => !seen.Contains(k)).ToList()) _entries.Remove(stale);
        }
        return items;
    }

    /// <summary>Newest first, at most <see cref="ReportFiles.MaxListed"/> files looked at. Unreadable files are skipped.</summary>
    public IReadOnlyList<ReportItem> List(string directory) => ListWithNames(directory).Select(x => x.Item).ToList();

    private sealed record Entry((DateTime WriteUtc, long Length) Stamp, ReportItem? Item);
}
