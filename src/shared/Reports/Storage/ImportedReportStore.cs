#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Reports.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Reports.Storage
{
    public sealed class ImportedSaveResult
    {
        public string ReportId { get; set; }
        public bool Replaced { get; set; }
    }

    /// <summary>
    /// Stores and caches reports imported from <c>.bwreport</c> files under <c>&lt;reports&gt;\imported\</c>
    /// (BW-REPORT-001 RC-SHR-04, RC-PRF-01, RC-SEC-05). The MCP server's <c>ReportStore</c> scans only the
    /// top-level <c>reports\</c> folder, so imported reports stay invisible to <c>inventor_get_report_history</c>.
    /// </summary>
    public sealed class ImportedReportStore
    {
        public const int MaxImported = 200;
        public const long MaxReadBytes = ReportFileCache.MaxReadBytes;

        private readonly string _reportsDirectory;
        private readonly Action<string> _log;
        private readonly object _importGate = new object();
        private readonly object _cacheGate = new object();
        private readonly Dictionary<string, CachedEntry> _cache = new Dictionary<string, CachedEntry>(StringComparer.OrdinalIgnoreCase);
        private long _cacheVersion;
        private int _parsedFiles;

        public ImportedReportStore(string reportsDirectory, Action<string> log = null)
        {
            _reportsDirectory = Path.GetFullPath(reportsDirectory ?? throw new ArgumentNullException(nameof(reportsDirectory)));
            _log = log;
        }

        public string ImportedDirectory => Path.Combine(_reportsDirectory, "imported");

        /// <summary>Imported files opened and parsed since this store was created (RC-PRF-01 test counter).</summary>
        public int ParsedFileCount => Volatile.Read(ref _parsedFiles);

        /// <summary>
        /// Saves an imported report under <c>imported\yyyyMMddTHHmmssfffZ-&lt;id&gt;.json</c>. Re-importing the same
        /// <c>(source_product, source_report_id)</c> preserves the local ID, refreshes the timestamp filename, removes
        /// prior copies and prunes the folder to at most <see cref="MaxImported"/> files (unless <see cref="LogRetentionPolicy.KeepAll"/>).
        /// </summary>
        public ImportedSaveResult SaveImported(AgentReport report)
        {
            if (report?.Share?.SourceReportId == null) throw new ArgumentException("An imported report needs its source.", nameof(report));
            var directory = ImportedDirectory;
            Directory.CreateDirectory(directory);
            lock (_importGate)
            {
                var matches = Files(directory).Select(f => (File: f, Report: ReadCached(f)))
                    .Where(r => r.Report?.Share != null
                        && string.Equals(r.Report.Share.SourceReportId, report.Share.SourceReportId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(r.Report.Share.SourceProduct, report.Share.SourceProduct, StringComparison.Ordinal))
                    .ToList();
                var replaced = matches.Count > 0;
                var existingId = matches.Select(m => m.Report.ReportId)
                    .FirstOrDefault(id => ReportFiles.IsReportId(id));
                report.ReportId = existingId != null ? existingId.ToLowerInvariant() : Guid.NewGuid().ToString("N");

                var path = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)
                    + "-" + report.ReportId + ".json");
                Write(path, report);
                InvalidateCache(path);

                foreach (var previous in matches)
                {
                    if (string.Equals(previous.File.FullName, path, StringComparison.OrdinalIgnoreCase)) continue;
                    TryDeleteWithRetry(previous.File.FullName, "previous imported report");
                    InvalidateCache(previous.File.FullName);
                }

                PruneImported(directory, path);
                return new ImportedSaveResult { ReportId = report.ReportId, Replaced = replaced };
            }
        }

        /// <summary>Lists imported reports newest-first with mtime/length caching (RC-PRF-01).</summary>
        public IReadOnlyList<(string FileName, AgentReport Report)> ListWithNames()
        {
            var items = new List<(string FileName, AgentReport Report)>();
            var directory = ImportedDirectory;
            FileInfo[] files;
            try
            {
                if (!Directory.Exists(directory))
                {
                    lock (_cacheGate) { _cache.Clear(); _cacheVersion++; }
                    return items;
                }
                files = Files(directory).Take(ReportFiles.MaxListed).ToArray();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return items;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                seen.Add(file.FullName);
                var report = ReadCached(file);
                if (report != null) items.Add((file.Name, report));
            }
            lock (_cacheGate)
            {
                foreach (var stale in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
                    _cache.Remove(stale);
            }
            return items;
        }

        /// <summary>Deletes any imported report file matching the validated 32-hex <paramref name="reportId"/>.</summary>
        public void Delete(string reportId)
        {
            if (!ReportFiles.IsReportId(reportId)) return;
            var normalized = reportId.ToLowerInvariant();
            var directory = ImportedDirectory;
            // Fast path: avoid contending on _importGate when deleting a local report that has no imported file.
            if (!Directory.Exists(directory) || Directory.GetFiles(directory, "*-" + normalized + ".json").Length == 0) return;
            lock (_importGate)
            {
                if (!Directory.Exists(directory)) return;
                foreach (var path in Directory.GetFiles(directory, "*-" + normalized + ".json"))
                {
                    if (!Path.GetFileNameWithoutExtension(path).EndsWith("-" + normalized, StringComparison.OrdinalIgnoreCase)) continue;
                    File.Delete(path);
                    InvalidateCache(path);
                }
            }
        }

        /// <summary>The full path of an imported report by 32-hex ID, or null if absent.</summary>
        public string FindPath(string reportId)
        {
            if (!ReportFiles.IsReportId(reportId)) return null;
            var normalized = reportId.ToLowerInvariant();
            var directory = ImportedDirectory;
            try
            {
                if (!Directory.Exists(directory)) return null;
                var paths = Directory.GetFiles(directory, "*-" + normalized + ".json")
                    .Where(p => Path.GetFileNameWithoutExtension(p).EndsWith("-" + normalized, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                    .ToArray();
                return paths.Length == 0 ? null : paths[0];
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return null;
            }
        }

        private AgentReport ReadCached(FileInfo file)
        {
            var path = file.FullName;
            try
            {
                file.Refresh();
                if (!file.Exists) return null;
                var stamp = (file.LastWriteTimeUtc, file.Length);
                CachedEntry cached;
                long version;
                lock (_cacheGate)
                {
                    _cache.TryGetValue(path, out cached);
                    version = _cacheVersion;
                }
                if (cached != null && cached.Stamp == stamp) return cached.Report;

                AgentReport report = null;
                if (stamp.Length <= MaxReadBytes)
                {
                    Interlocked.Increment(ref _parsedFiles);
                    if (!TryReadImported(path, out report, out var ioError) && ioError)
                    {
                        InvalidateCache(path);
                        return null;
                    }
                }

                file.Refresh();
                var stable = file.Exists && (file.LastWriteTimeUtc, file.Length) == stamp;
                if (stable)
                {
                    lock (_cacheGate)
                    {
                        if (_cacheVersion == version)
                            _cache[path] = new CachedEntry(stamp, report);
                    }
                }
                return report;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                InvalidateCache(path);
                return null;
            }
        }

        private static bool TryReadImported(string path, out AgentReport report, out bool ioError)
        {
            report = null;
            ioError = false;
            JObject json;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (!TryReadBoundedUtf8(stream, MaxReadBytes, out var content)) return false;
                    using (var reader = new JsonTextReader(new StringReader(content))
                        { DateParseHandling = DateParseHandling.None, MaxDepth = ReportShareFile.MaxDepth })
                    {
                        if (!(JToken.ReadFrom(reader) is JObject obj)) return false;
                        while (reader.Read())
                            if (reader.TokenType != JsonToken.Comment) return false;
                        json = obj;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                ioError = true;
                return false;
            }
            catch (JsonException) { return false; }

            if (!ReportShareFile.TryReadReport(json, out var parsed) || !ReportFiles.IsReportId(parsed.ReportId)) return false;
            if (!(json["share"] is JObject shareObj)) return false;
            var sourceId = Str(shareObj, "source_report_id");
            var sourceProduct = Str(shareObj, "source_product");
            var importedUtc = Str(shareObj, "imported_utc");
            if (string.IsNullOrWhiteSpace(sourceId) || string.IsNullOrWhiteSpace(sourceProduct) || string.IsNullOrWhiteSpace(importedUtc))
                return false;

            parsed.ReportId = parsed.ReportId.ToLowerInvariant();
            parsed.Links = new List<ReportLink>();
            parsed.Changes = null;
            parsed.Source = null;
            parsed.HasRawBody = true;
            parsed.RawBody = parsed.Body;
            foreach (var doc in parsed.Documents)
            {
                doc.Token = null;
                doc.Path = null;
                doc.MatchName = string.IsNullOrWhiteSpace(doc.MatchName)
                    ? ReportMatchName.Normalize(doc.Title)
                    : doc.MatchName.Trim();
            }
            parsed.Share = new ReportShare
            {
                SourceProduct = sourceProduct,
                SourceReportId = sourceId,
                SharedBy = Str(shareObj, "shared_by"),
                SharedNote = Str(shareObj, "shared_note"),
                ExportedUtc = Str(shareObj, "exported_utc"),
                ImportedUtc = importedUtc
            };
            report = parsed;
            return true;
        }

        private void PruneImported(string directory, string keep)
        {
            if (LogRetentionPolicy.KeepAll) return;
            foreach (var old in Files(directory)
                .Where(f => !string.Equals(f.FullName, keep, StringComparison.OrdinalIgnoreCase))
                .Skip(MaxImported - 1))
            {
                TryDeleteWithRetry(old.FullName, "old imported report");
                InvalidateCache(old.FullName);
            }
        }

        private void InvalidateCache(string path)
        {
            lock (_cacheGate)
            {
                _cache.Remove(path);
                _cacheVersion++;
            }
        }

        private void TryDeleteWithRetry(string path, string label)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 5)
                {
                    Thread.Sleep(attempt * 10);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _log?.Invoke("Cannot remove " + label + " " + path + ": " + ex.Message);
                    return;
                }
            }
        }

        private static void Write(string path, AgentReport report)
        {
            var docs = new JArray();
            foreach (var doc in report.Documents ?? new List<ReportDocument>())
            {
                if (doc == null) continue;
                var d = new JObject { ["ref"] = doc.Ref };
                if (doc.Title != null) d["title"] = doc.Title;
                if (doc.MatchName != null) d["match_name"] = doc.MatchName;
                docs.Add(d);
            }
            var share = new JObject
            {
                ["source_product"] = report.Share.SourceProduct,
                ["source_report_id"] = report.Share.SourceReportId,
                ["imported_utc"] = report.Share.ImportedUtc
            };
            if (report.Share.SharedBy != null) share["shared_by"] = report.Share.SharedBy;
            if (report.Share.SharedNote != null) share["shared_note"] = report.Share.SharedNote;
            if (report.Share.ExportedUtc != null) share["exported_utc"] = report.Share.ExportedUtc;

            var json = new JObject
            {
                ["schema_version"] = ReportShareFile.SchemaVersion,
                ["report_id"] = report.ReportId,
                ["task_id"] = report.TaskId,
                ["outcome"] = report.Outcome,
                ["summary"] = report.Summary,
                ["body"] = report.Body == null ? (JToken)JValue.CreateNull() : report.Body,
                ["created_utc"] = report.CreatedUtc,
                ["updated_utc"] = report.UpdatedUtc == null ? (JToken)JValue.CreateNull() : report.UpdatedUtc,
                ["source"] = JValue.CreateNull(),
                ["documents"] = docs,
                ["links"] = new JArray(),
                ["share"] = share
            };

            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(json.ToString(Formatting.Indented, Array.Empty<JsonConverter>()));
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(temp, path, null);
                        else File.Move(temp, path);
                        break;
                    }
                    catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                    catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private static bool TryReadBoundedUtf8(FileStream stream, long maxBytes, out string text)
        {
            if (stream.CanSeek && stream.Length > maxBytes) { text = ""; return false; }
            using (var buffer = new MemoryStream())
            {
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
                using (var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                    text = reader.ReadToEnd();
                return true;
            }
        }

        private static IEnumerable<FileInfo> Files(string directory)
        {
            var info = new DirectoryInfo(directory);
            return info.Exists ? info.GetFiles("*.json").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToArray() : new FileInfo[0];
        }

        private static string Str(JObject obj, string key) =>
            obj?[key] is JValue v && v.Type == JTokenType.String ? (string)v : null;

        private sealed class CachedEntry
        {
            public CachedEntry((DateTime WriteUtc, long Length) stamp, AgentReport report) { Stamp = stamp; Report = report; }
            public (DateTime WriteUtc, long Length) Stamp { get; }
            public AgentReport Report { get; }
        }
    }
}
