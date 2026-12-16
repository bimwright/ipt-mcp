using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Bimwright.Ipt.Shared.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Logging
{
    /// <summary>
    /// Loads past-session entries from mcp-calls.jsonl (+ rotated archives) for the
    /// History window. File entries are already privacy-redacted at write time, so
    /// they bypass McpSessionLog.Add and go straight into Entries as read-only
    /// rows (IsHistorical = true, negative Index counting up toward the live session).
    /// </summary>
    public static class SessionLogHistoryLoader
    {
        /// <summary>
        /// Past-session entries, oldest first. Reads rotated archives (mcp-calls-*.jsonl)
        /// then the current log; keeps only the newest <paramref name="maxEntries"/>.
        /// The file holds every call of the live session, but the in-memory log only
        /// keeps the newest <paramref name="liveSessionCount"/> (cap) — the evicted
        /// head of the current session is loaded back as view-only history.
        /// </summary>
        public static List<McpCallEntry> LoadPastSessions(
            string logDir, string currentSessionId, int liveSessionCount, int maxEntries = 1500,
            IEnumerable<McpCallEntry>? liveEntries = null)
        {
            if (maxEntries <= 0 || string.IsNullOrEmpty(logDir) || !Directory.Exists(logDir)) return new List<McpCallEntry>();
            maxEntries = Math.Min(maxEntries, 50000);
            var liveIds = liveEntries == null
                ? null
                : new HashSet<string>(
                    liveEntries.Where(e => !string.IsNullOrEmpty(e.CallId)).Select(e => e.CallId!),
                    StringComparer.Ordinal);

            // Archive names carry a timestamp (mcp-calls-yyyyMMdd-HHmmss.jsonl) so
            // ordinal sort = chronological order; the live file is always newest.
            string[] owned;
            try { owned = BoundedLogFile.Files(logDir, "mcp-calls"); }
            catch (IOException) { return new List<McpCallEntry>(); }
            catch (UnauthorizedAccessException) { return new List<McpCallEntry>(); }
            var current = Path.GetFullPath(Path.Combine(logDir, "mcp-calls.jsonl"));
            var files = new List<string>(Array.FindAll(owned, p => !string.Equals(p, current, StringComparison.OrdinalIgnoreCase)));
            files.Sort(StringComparer.OrdinalIgnoreCase);
            if (Array.Exists(owned, p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase))) files.Add(current);

            // Bound memory while selecting by event time, including out-of-order appends.
            var retained = new SortedSet<Row>(Comparer<Row>.Create((a, b) =>
            {
                var byTime = a.Entry.Timestamp.CompareTo(b.Entry.Timestamp);
                return byTime != 0 ? byTime : a.Sequence.CompareTo(b.Sequence);
            }));
            var byId = new Dictionary<string, Row>(StringComparer.Ordinal);
            var capacity = (int)Math.Min(50000L, (long)maxEntries + (liveIds == null ? Math.Max(0, liveSessionCount) : 0));
            long sequence = 0;
            foreach (var file in files)
                foreach (var line in BoundedLogFile.ReadLinesSafe(file))
                {
                    var row = ParseLine(line);
                    if (row == null) continue;
                    var callId = row.Entry.CallId!;
                    if (liveIds != null && liveIds.Contains(callId)) continue;
                    row.Sequence = sequence++;
                    if (byId.TryGetValue(callId, out var duplicate)) retained.Remove(duplicate);
                    retained.Add(row);
                    byId[callId] = row;
                    if (retained.Count > capacity)
                    {
                        var oldest = retained.Min;
                        if (oldest != null)
                        {
                            retained.Remove(oldest);
                            if (oldest.Entry.CallId != null) byId.Remove(oldest.Entry.CallId);
                        }
                    }
                }
            var rows = new List<Row>(retained);

            // Hide exactly the live-session rows still in memory — the LAST
            // liveSessionCount of them; file order matches memory order.
            var currentIndexes = new List<int>();
            for (var i = 0; i < rows.Count; i++)
                if (string.Equals(rows[i].SessionId, currentSessionId, StringComparison.Ordinal))
                    currentIndexes.Add(i);
            // Count fallback is retained for callers without live identities (legacy logs).
            var hide = liveIds == null ? Math.Min(Math.Max(liveSessionCount, 0), currentIndexes.Count) : 0;
            for (var k = 0; k < hide; k++)
                rows[currentIndexes[currentIndexes.Count - 1 - k]].Hidden = true;

            var entries = new List<McpCallEntry>();
            foreach (var row in rows)
                if (!row.Hidden) entries.Add(row.Entry);

            if (entries.Count > maxEntries)
                entries.RemoveRange(0, entries.Count - maxEntries);

            for (var i = 0; i < entries.Count; i++)
                entries[i].Index = i - entries.Count;

            return entries;
        }

        private sealed class Row
        {
            public McpCallEntry Entry = null!;
            public string? SessionId;
            public bool Hidden;
            public long Sequence;
        }

        private static Row? ParseLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            try
            {
                // Keep "timestamp" as the stored ISO 8601 text: JObject.Parse would turn it into a
                // DateTime and drop its sub-second part and offset.
                JObject obj;
                using (var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None })
                {
                    obj = JObject.Load(reader);
                }
                var sessionId = ReadString(obj, "session_id");

                var tool = ReadString(obj, "tool");
                if (string.IsNullOrEmpty(tool)) return null;

                var paramsToken = obj["params"];
                var paramsJson = paramsToken == null || paramsToken.Type == JTokenType.Null
                    ? null
                    : JsonConvert.SerializeObject(paramsToken, Formatting.None);
                var resultJson = ReadString(obj, "result");
                var error = ReadString(obj, "error");
                var success = ReadBool(obj, "success") ?? false;
                var callId = ReadString(obj, "call_id");
                if (string.IsNullOrWhiteSpace(callId))
                    callId = "legacy:" + BakeRedactor.HashBody(line);
                var inputBytes = ReadInt(obj, "input_bytes");
                var outputBytes = ReadInt(obj, "output_bytes");
                var outputTruncated = ReadBool(obj, "output_truncated") ?? false;
                var outputSpilled = ReadBool(obj, "output_spilled") ?? false;

                // File log timestamps are UTC ("o"); session log uses local time.
                // AssumeUniversal|AdjustToUniversal is required: plain TryParse maps
                // the "Z" suffix to the *local* offset instead of UTC on .NET.
                var timestamp = DateTimeOffset.TryParse(ReadString(obj, "timestamp"),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out var dto)
                    ? dto.LocalDateTime
                    : DateTime.MinValue;

                return new Row
                {
                    SessionId = sessionId,
                    Entry = new McpCallEntry
                    {
                        IsHistorical = true,
                        CallId = callId,
                        SessionTag = ShortSessionTag(sessionId),
                        Timestamp = timestamp,
                        ToolName = tool!,
                        Success = success,
                        DurationMs = ReadLong(obj, "duration_ms") ?? 0,
                        ParamsJson = paramsJson,
                        ErrorMessage = error,
                        ResultJson = resultJson,
                        InputBytes = inputBytes,
                        OutputBytes = outputBytes,
                        OutputTruncated = outputTruncated,
                        OutputSpilled = outputSpilled,
                        // Never trust historical spill paths read back from disk logs.
                        SpillPath = null,
                        Script = McpSessionLog.DetectScriptMetadata(tool, paramsJson, obj["_script"] as JObject),
                        Summary = SummaryGenerator.Generate(tool!, paramsJson, resultJson, success, error)
                    }
                };
            }
            catch { return null; } // skip malformed lines
        }

        private static string? ReadString(JObject obj, string key)
        {
            var token = obj[key];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        private static bool? ReadBool(JObject obj, string key)
        {
            var token = obj[key];
            return token != null && token.Type == JTokenType.Boolean ? token.Value<bool>() : (bool?)null;
        }

        private static int? ReadInt(JObject obj, string key)
        {
            var token = obj[key];
            if (token == null || token.Type != JTokenType.Integer) return null;
            var raw = token.Value<long>();
            return raw < 0 ? 0 : raw > int.MaxValue ? int.MaxValue : (int)raw;
        }

        private static long? ReadLong(JObject obj, string key)
        {
            var token = obj[key];
            return token != null && token.Type == JTokenType.Integer ? token.Value<long>() : (long?)null;
        }

        /// <summary>"yyyyMMdd-HHmmss-xxxx" → "MMdd-HHmm"; passthrough on other shapes.</summary>
        private static string ShortSessionTag(string? sessionId)
        {
            if (string.IsNullOrEmpty(sessionId)) return "?";
            if (sessionId!.Length >= 13 && sessionId[8] == '-')
                return sessionId.Substring(4, 4) + "-" + sessionId.Substring(9, 4);
            return sessionId;
        }
    }
}
