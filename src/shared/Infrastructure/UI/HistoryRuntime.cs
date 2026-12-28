#nullable enable
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Presentation.History;
using Bimwright.Ipt.Shared.Security;
using Bimwright.Ipt.Shared.ToolCatalog;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Infrastructure.UI
{
    public sealed class HistoryRuntime : IHistoryRuntime
    {
        private readonly McpSessionLog _log;
        private readonly CommandDispatcher _commands;
        private readonly Func<string, string?, Task<InventorCommandResult>> _rerunAsync;
        private readonly SynchronizationContext? _ui = SynchronizationContext.Current;   // built on the History thread
        private bool _active, _disposed;

        public HistoryRuntime(
            McpSessionLog log,
            CommandDispatcher commands,
            Func<string, string?, Task<InventorCommandResult>> rerunAsync)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _commands = commands ?? throw new ArgumentNullException(nameof(commands));
            _rerunAsync = rerunAsync ?? throw new ArgumentNullException(nameof(rerunAsync));
            L.Changed += OnLanguageChanged;
        }

        public ObservableCollection<McpCallEntry> Entries => _log.Entries;
        public event EventHandler? LanguageChanged;
        public int LanguageVersion => L.Version;

        /// <summary>The Status dialog changes the language on Inventor's thread; the window refreshes on its own.</summary>
        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            void Raise() { if (!_disposed) LanguageChanged?.Invoke(this, EventArgs.Empty); }
            if (_ui == null || _ui == SynchronizationContext.Current) Raise();
            else _ui.Post(_ => Raise(), null);
        }

        public void Activate()
        {
            if (!_active && !_disposed)
                _active = true;
        }

        public void Deactivate() => _active = false;

        public void RefreshSummaries()
        {
            foreach (var entry in Entries)
                McpSessionLog.RefreshSummary(entry);
        }

        public string? Description(string? toolName)
            => ToolCatalogStore.FindTool(toolName)?.ShortDescriptionEn;

        public string? ServerDescription(string? toolName)
        {
            var entry = ToolCatalogStore.FindTool(toolName);
            return entry?.FullDescriptionEn ?? entry?.ShortDescriptionEn;
        }

        public string? ParametersSchema(string? toolName)
            => ToolCatalogStore.FindTool(toolName)?.ParametersSchema;

        public bool? IsReadOnly(string? toolName)
        {
            if (string.IsNullOrWhiteSpace(toolName)) return null;
            if (_commands.Commands.TryGetValue(toolName!, out var cmd))
                return cmd.IsReadOnly;
            return ToolCatalogStore.FindTool(toolName)?.ReadOnly;
        }

        public string? FindCode(string hash) => SendCodeJournal.TryFindCodeByHash(hash);

        public void ClearSession() => _log.Clear();

        public int LoadPastSessions()
        {
            var folder = !string.IsNullOrEmpty(McpLogger.CurrentLogPath)
                ? Path.GetDirectoryName(McpLogger.CurrentLogPath)!
                : McpLogger.LogDir;
            var entries = SessionLogHistoryLoader.LoadPastSessions(
                folder,
                McpLogger.CurrentSessionId,
                _log.Count,
                maxEntries: 200,
                liveEntries: Entries.Where(e => !e.IsHistorical));
            foreach (var entry in entries)
            {
                entry.ToolDescription ??= Description(entry.ToolName);
                entry.ServerDescription ??= ServerDescription(entry.ToolName);
                entry.IsReadOnly ??= IsReadOnly(entry.ToolName);
            }
            _log.RefreshHistory(entries, limit: 200);
            return Entries.Count;
        }

        public void OpenLogs()
        {
            var folder = McpLogger.LogDir;
            try
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch { }
        }

        public async Task<HistoryRerunOutput> Rerun(HistoryRerunRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var sw = Stopwatch.StartNew();
            var result = await _rerunAsync(request.ToolName, request.ParamsJson).ConfigureAwait(false);
            sw.Stop();

            string? json = null;
            try { json = result.Data != null ? JsonConvert.SerializeObject(result.Data, Formatting.None) : null; }
            catch { }

            var rawSpillPath = ActivityCodeFormatter.ExtractSpillPath(result.Data as JObject);
            var outputSpilled = !string.IsNullOrWhiteSpace(rawSpillPath);
            var inputBytes = Encoding.UTF8.GetByteCount(request.ParamsJson ?? string.Empty);
            var errorRaw = result.Ok ? null : (result.Error?.Message ?? result.Error?.Code ?? "failed");
            int outputBytes;
            if (outputSpilled && result.Data is JObject spillObj)
            {
                var origToken = spillObj["result_bytes"] ?? spillObj["original_response_byte_count"];
                if (origToken != null && origToken.Type == JTokenType.Integer)
                {
                    var rawCount = origToken.Value<long>();
                    outputBytes = rawCount < 0 ? 0 : rawCount > int.MaxValue ? int.MaxValue : (int)rawCount;
                }
                else
                {
                    var safePath = ActivityCodeFormatter.TryResolveSafeSpillPath(rawSpillPath);
                    if (!string.IsNullOrEmpty(safePath) && File.Exists(safePath))
                        outputBytes = (int)Math.Min(int.MaxValue, new FileInfo(safePath).Length);
                    else
                        outputBytes = Encoding.UTF8.GetByteCount(json ?? string.Empty);
                }
            }
            else
            {
                outputBytes = Encoding.UTF8.GetByteCount((result.Ok ? json : errorRaw) ?? string.Empty);
            }

            var outputTruncated = result.Ok && !outputSpilled && json != null && json.Length > 10240;
            var bounded = json != null && json.Length > 10240 ? json.Substring(0, 10240) : json;

            var sourceField = CallLogPrivacy.SourceField(request.ToolName);
            string? rerunSnippet = null;
            if (sourceField != null)
            {
                try { rerunSnippet = JObject.Parse(request.ParamsJson ?? "{}").Value<string>(sourceField); }
                catch { }
            }

            var safeResultJson = BakeRedactor.RedactForBake(bounded, redactResultFields: sourceField != null);
            var safeError = McpResponsePrivacy.RedactErrorForResponse(errorRaw);
            var toolMeta = ToolCatalogStore.FindTool(request.ToolName);
            var isReadOnly = IsReadOnly(request.ToolName);

            var entry = new McpCallEntry
            {
                ToolName = request.ToolName,
                ParamsJson = request.ParamsJson,
                Success = result.Ok,
                DurationMs = sw.ElapsedMilliseconds,
                ErrorMessage = safeError,
                CodeSnippet = rerunSnippet,
                ResultJson = safeResultJson,
                ToolDescription = toolMeta?.ShortDescriptionEn,
                ServerDescription = toolMeta?.FullDescriptionEn ?? toolMeta?.ShortDescriptionEn,
                IsReadOnly = isReadOnly,
                InputBytes = inputBytes,
                OutputBytes = outputBytes,
                OutputTruncated = outputTruncated,
                OutputSpilled = outputSpilled,
                SpillPath = rawSpillPath,
                Summary = SummaryGenerator.Generate(request.ToolName ?? string.Empty, request.ParamsJson, bounded, result.Ok, errorRaw),
                RerunOfIndex = request.OriginalIndex
            };
            _log.Add(entry);

            return new HistoryRerunOutput
            {
                Entry = entry,
                OriginalIndex = request.OriginalIndex,
                OriginalResultJson = request.OriginalResultJson,
                CompletedAt = DateTime.Now
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            L.Changed -= OnLanguageChanged;
            Deactivate();
            _disposed = true;
        }
    }
}
