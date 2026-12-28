using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Logging
{
    public class McpCallEntry
    {
        public int Index { get; set; }
        /// <summary>Per-execution identity shared by memory and the persistent call log.</summary>
        public string? CallId { get; set; }
        public DateTime Timestamp { get; set; }
        public string ToolName { get; set; } = "";
        public bool Success { get; set; }
        public long DurationMs { get; set; }
        public string? ParamsJson { get; set; }
        public string? ErrorMessage { get; set; }
        public string? CodeSnippet { get; set; }
        public string? ResultJson { get; set; }
        public string? Summary { get; set; }
        public string? ToolDescription { get; set; }
        /// <summary>Full description exposed by the MCP server to the agent, when known.</summary>
        public string? ServerDescription { get; set; }
        /// <summary>Exact UTF-8 byte length of the raw input payload before in-memory truncation.</summary>
        public int? InputBytes { get; set; }
        /// <summary>Exact UTF-8 byte length of the wire output/error (or pre-spill payload size when spilled).</summary>
        public int? OutputBytes { get; set; }
        /// <summary>ResultJson exceeded the 10 KiB in-memory display cap and was truncated.</summary>
        public bool OutputTruncated { get; set; }
        /// <summary>Oversized output was spilled to a local file rather than returned inline.</summary>
        public bool OutputSpilled { get; set; }
        /// <summary>Trusted local spill path set directly by the host when <see cref="OutputSpilled"/> is true (never parsed from untrusted JSON).</summary>
        public string? SpillPath { get; set; }
        public int? RerunOfIndex { get; set; }
        /// <summary>ParamsJson exceeded the in-memory cap and was truncated — entry cannot be re-run.</summary>
        public bool ParamsTruncated { get; set; }
        /// <summary>Source body was removed by the cache policy; the stored params cannot be re-run.</summary>
        public bool SourceBodyRedacted { get; set; }
        /// <summary>Summary cannot be regenerated from stored fields — RefreshSummary must keep it.</summary>
        public bool PreserveSummary { get; set; }
        /// <summary>Loaded from mcp-calls.jsonl (a previous session) — read-only, never re-runnable.</summary>
        public bool IsHistorical { get; set; }
        /// <summary>Short session tag for historical entries (e.g. "0923-1442").</summary>
        public string? SessionTag { get; set; }
        /// <summary>
        /// The handler's IsReadOnly at capture time — drives the History "Kind" filter.
        /// Null for unknown commands / historical rows (resolved via the dispatcher then).
        /// ipt-mcp uses the handler flag (authoritative) where rvt classifies by name.
        /// </summary>
        public bool? IsReadOnly { get; set; }
        /// <summary>Non-null for synthetic child rows expanded beneath a <c>batch_execute</c> call.</summary>
        public McpCallEntry? BatchParent { get; set; }
        /// <summary>1-based position inside the parent <c>batch_execute</c> (e.g. 1 → "15.1").</summary>
        public int BatchChildIndex { get; set; }
        /// <summary>True when an earlier failure stopped the batch before this sub-command ran.</summary>
        public bool BatchSkipped { get; set; }
        /// <summary>True when per-subcommand result data was unavailable (e.g. parent batch output was spilled or truncated).</summary>
        public bool BatchOutcomeUnknown { get; set; }
        public bool IsBatchChild => BatchParent != null;
        /// <summary>Sort tie-breaker keeping expanded batch children immediately after their parent in order.</summary>
        public int BatchChildOrder => BatchParent != null ? BatchChildIndex : 0;
        /// <summary>Structured script telemetry (execution_kind, compile_only) when send_code ran with non-default modifiers.</summary>
        public JObject? Script { get; set; }
        /// <summary>Grid label: historical rows get a date prefix; batch children show a subtle nesting marker.</summary>
        public string TimeLabel => IsBatchChild
            ? "↳"
            : IsHistorical
                ? L.MonthDay(Timestamp) + Timestamp.ToString(" HH:mm", CultureInfo.InvariantCulture)
                : Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Per-session in-memory call log behind the History window. Ported from rvt-mcp's
    /// McpSessionLog. Wire commands complete on the transport listener thread while the
    /// bound collection lives on the history window's UI thread, so <see cref="Add"/>
    /// prepares the entry on the caller thread and marshals the collection mutation
    /// through the optional <paramref name="marshal"/> delegate (tests pass null → inline).
    /// </summary>
    public class McpSessionLog
    {
        private const int MaxParamsJsonLength = 64 * 1024;
        private const int MaxCodeSnippetLength = 128 * 1024;
        private const int MaxEntries = 1000;
        private int _nextIndex = 1;
        private int _liveCount;   // live entries only — loaded history is pinned, never evicted
        private readonly Action<Action> _marshal;
        /// <summary>Test seam: swap the privacy config source.</summary>
        public static Func<IptPrivacyConfig> ConfigLoader = IptPrivacyConfig.Load;

        public McpSessionLog(Action<Action>? marshal = null)
        {
            _marshal = marshal ?? (a => a());
        }

        public ObservableCollection<McpCallEntry> Entries { get; } = new ObservableCollection<McpCallEntry>();

        public event Action<McpCallEntry>? EntryAdded;
        /// <summary>Fires after Clear — the ribbon count depends on it (no live rows left).</summary>
        public event Action? Cleared;
        /// <summary>Fires after RefreshHistory — the ribbon count depends on it when Load Latest reconciles live rows.</summary>
        public event Action? Refreshed;

        public void Add(McpCallEntry entry)
        {
            ApplyPrivacyPolicy(entry);
            if (string.IsNullOrEmpty(entry.CallId))
                entry.CallId = Guid.NewGuid().ToString("N");
            entry.Index = Interlocked.Increment(ref _nextIndex) - 1;
            if (entry.Timestamp == default)
                entry.Timestamp = DateTime.Now;
            // Bound live memory: evict the oldest LIVE row beyond the cap — historical
            // rows loaded via Entries.Insert are pinned and never evicted. Runs on the
            // UI thread via _marshal so the bound DataGrid never sees a cross-thread write.
            _marshal(() =>
            {
                while (_liveCount >= MaxEntries && RemoveOldestLive()) _liveCount--;
                Entries.Add(entry);
                _liveCount++;
                EntryAdded?.Invoke(entry);
            });
        }

        public void RefreshHistory(IEnumerable<McpCallEntry> history, int limit = 200)
        {
            if (history == null) return;
            var historySnapshot = history.Where(e => e != null).ToArray();
            _marshal(() =>
            {
                // Keep live objects (and their rerun identities) when also present in the file.
                var existing = Entries.Where(e => !string.IsNullOrEmpty(e.CallId))
                    .GroupBy(e => e.CallId!)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                var latest = Entries.Where(e => !e.IsHistorical).Concat(historySnapshot)
                    .GroupBy(e => e.CallId ?? "memory:" + e.Index.ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal)
                    .Select(g => g.First())
                    .OrderByDescending(e => e.Timestamp)
                    .ThenByDescending(e => e.Index)
                    .Take(Math.Max(0, limit))
                    .Select(e => e.IsHistorical && e.CallId != null && existing.TryGetValue(e.CallId, out var old) ? old : e)
                    .ToArray();
                var keep = new HashSet<McpCallEntry>(latest);
                for (var i = Entries.Count - 1; i >= 0; i--)
                    if (!keep.Contains(Entries[i])) Entries.RemoveAt(i);
                foreach (var entry in latest)
                    if (!Entries.Contains(entry)) Entries.Add(entry);
                _liveCount = Entries.Count(e => !e.IsHistorical);
                Refreshed?.Invoke();
            });
        }

        /// <summary>Removes the oldest non-historical row; false when none exists.</summary>
        private bool RemoveOldestLive()
        {
            for (var i = 0; i < Entries.Count; i++)
                if (!Entries[i].IsHistorical)
                {
                    Entries.RemoveAt(i);
                    return true;
                }
            return false;
        }

        public void Clear()
        {
            // "Clear Session" drops live rows only — historical rows loaded from
            // the file log are not part of this session and stay visible.
            _marshal(() =>
            {
                for (var i = Entries.Count - 1; i >= 0; i--)
                    if (!Entries[i].IsHistorical)
                        Entries.RemoveAt(i);
                Interlocked.Exchange(ref _nextIndex, 1);
                _liveCount = 0;
                Cleared?.Invoke();
            });
        }

        /// <summary>Live session call count (the ribbon "History (N)" value) — excludes historical rows.</summary>
        public int Count => _liveCount;

        private static void ApplyPrivacyPolicy(McpCallEntry entry)
        {
            if (entry == null)
                return;

            entry.Script = DetectScriptMetadata(entry.ToolName, entry.ParamsJson, entry.Script);

            var sourceField = CallLogPrivacy.SourceField(entry.ToolName);
            entry.ErrorMessage = McpResponsePrivacy.RedactErrorForResponse(entry.ErrorMessage);
            entry.ResultJson = BakeRedactor.RedactForBake(entry.ResultJson, redactResultFields: sourceField is not null);
            // The grid binds Summary — it is generated from the raw error/result, so it
            // must pass the same redaction or a path like D:\secret\model.ipt leaks.
            entry.Summary = BakeRedactor.RedactForBake(entry.Summary);

            if (sourceField is null)
            {
                // Bound in-memory size for fat payloads (e.g. batch_execute); the
                // file log caps params separately at 8KB.
                if (entry.ParamsJson != null && entry.ParamsJson.Length > MaxParamsJsonLength)
                {
                    entry.ParamsJson = entry.ParamsJson.Substring(0, MaxParamsJsonLength) + "... (truncated)";
                    entry.ParamsTruncated = true;
                }
                return;
            }

            var cacheBodies = false;
            try { cacheBodies = ConfigLoader?.Invoke()?.CacheSendCodeBodiesOrDefault ?? false; }
            catch { }

            if (cacheBodies)
            {
                // ParamsJson keeps the full body so re-run still works; bound only
                // the display copy (CodeSnippet feeds the INPUT code view).
                if (entry.CodeSnippet != null && entry.CodeSnippet.Length > MaxCodeSnippetLength)
                    entry.CodeSnippet = entry.CodeSnippet.Substring(0, MaxCodeSnippetLength) + "... (truncated)";
                return;
            }

            var code = ExtractCodeBody(entry.ParamsJson, entry.CodeSnippet, sourceField);
            var codeHash = BakeRedactor.HashBody(code);
            entry.ParamsJson = JsonConvert.SerializeObject(new
            {
                code_hash = codeHash,
                code_length = code.Length
            }, Formatting.None);
            entry.CodeSnippet = null;
            entry.SourceBodyRedacted = true;
            entry.PreserveSummary = true;
            entry.Summary = $"{entry.ToolName} body redacted; code_hash={codeHash}; code_length={code.Length}";
        }

        /// <summary>
        /// Recompute Summary in the current language. Truncated params and redacted/preserved
        /// summaries keep the stored summary. Output goes through the same bake-redaction as Add.
        /// </summary>
        public static void RefreshSummary(McpCallEntry? entry)
        {
            if (entry == null || entry.ParamsTruncated || entry.PreserveSummary)
                return;
            var summary = SummaryGenerator.Generate(
                entry.ToolName, entry.ParamsJson, entry.ResultJson, entry.Success, entry.ErrorMessage);
            entry.Summary = BakeRedactor.RedactForBake(summary);
        }

        private static string ExtractCodeBody(string? paramsJson, string? codeSnippet, string sourceField)
        {
            if (!string.IsNullOrEmpty(codeSnippet))
                return codeSnippet;
            if (string.IsNullOrEmpty(paramsJson))
                return string.Empty;

            try
            {
                var obj = JObject.Parse(paramsJson);
                var code = obj[sourceField];
                if (code == null || code.Type == JTokenType.Null)
                    return string.Empty;
                if (code.Type == JTokenType.String)
                    return code.Value<string>() ?? string.Empty;
                return JsonConvert.SerializeObject(code, Formatting.None);
            }
            catch
            {
                return paramsJson;
            }
        }

        internal static JObject? DetectScriptMetadata(string? toolName, string? paramsJson, JObject? existingScript = null)
        {
            var isSendCode = string.Equals(toolName, "send_code", StringComparison.OrdinalIgnoreCase);
            var compileOnly = existingScript != null && existingScript.Value<bool?>("compile_only") == true;
            var hasModifiers = existingScript != null;

            if (isSendCode && !string.IsNullOrWhiteSpace(paramsJson))
            {
                try
                {
                    if (JToken.Parse(paramsJson!) is JObject obj)
                    {
                        if (obj["compile_only"] is JValue co && co.Type == JTokenType.Boolean && (bool)co.Value!)
                        {
                            compileOnly = true;
                            hasModifiers = true;
                        }
                        if (IsNonEmptyToken(obj["data"]) || IsNonEmptyToken(obj["data_json"])
                            || IsNonEmptyArrayOrValue(obj["modules"]) || IsNonEmptyArrayOrValue(obj["resolved_modules"])
                            || (obj["silent"] is JValue sv && sv.Type == JTokenType.Boolean && (bool)sv.Value!)
                            || (obj["raw_numbers"] is JValue rv && rv.Type == JTokenType.Boolean && (bool)rv.Value!)
                            || (obj["result_contract"] is JValue rcv && rcv.Type == JTokenType.String
                                && !string.IsNullOrWhiteSpace(rcv.Value<string>())
                                && !string.Equals(rcv.Value<string>(), "legacy", StringComparison.OrdinalIgnoreCase)))
                        {
                            hasModifiers = true;
                        }
                    }
                }
                catch { }
            }

            if (!hasModifiers)
                return null;

            return new JObject
            {
                ["execution_kind"] = "script",
                ["compile_only"] = compileOnly
            };
        }

        private static bool IsNonEmptyToken(JToken? token)
        {
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token.Type == JTokenType.String) return !string.IsNullOrWhiteSpace(token.Value<string>());
            if (token is JArray arr) return arr.Count > 0;
            if (token is JObject obj) return obj.Count > 0;
            return true;
        }

        private static bool IsNonEmptyArrayOrValue(JToken? token)
        {
            if (token == null || token.Type == JTokenType.Null) return false;
            if (token is JArray arr) return arr.Count > 0;
            if (token.Type == JTokenType.String) return !string.IsNullOrWhiteSpace(token.Value<string>());
            return true;
        }
    }
}
