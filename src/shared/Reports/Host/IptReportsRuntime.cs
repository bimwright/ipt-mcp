#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Reports.Storage;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Shared.Reports.Host
{
    /// <summary>
    /// The Reports view model's view of Inventor: the report files the server saves and their folder watcher, the
    /// active document (pushed from Inventor's thread by <see cref="IptReportsModule"/>), the window's dispatcher
    /// and the clipboard. Never touches Inventor COM: it runs on the history UI thread.
    /// </summary>
    internal sealed class IptReportsRuntime : IReportsRuntime, IDisposable
    {
        private readonly string _directory;
        private readonly string _configPath;
        private readonly Dispatcher _dispatcher;
        private readonly ReportFolderWatcher _watcher;
        private readonly Func<ReportHostStatus> _hostStatus;
        private readonly ReportFileCache _files = new ReportFileCache();
        private readonly ImportedReportStore _imported;
        private volatile string _memorySharedBy = "";
        private volatile ActiveDocumentIdentity _active;
        private volatile ReportHostStatus _host;

        public IptReportsRuntime(string directory, Dispatcher dispatcher, Func<ReportHostStatus> hostStatus, ActiveDocumentIdentity active, string configPath = null)
        {
            _directory = directory ?? throw new ArgumentNullException(nameof(directory));
            _configPath = configPath;
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _hostStatus = hostStatus ?? throw new ArgumentNullException(nameof(hostStatus));
            _imported = new ImportedReportStore(directory, message => System.Diagnostics.Trace.WriteLine("[ipt-mcp] Reports: " + message));
            _active = active;
            _host = Capture();
            _watcher = new ReportFolderWatcher(directory, message => System.Diagnostics.Trace.WriteLine("[ipt-mcp] Reports: " + message));
            _watcher.Changed += OnFolderChanged;
        }

        public event EventHandler ReportsChanged;
        public event EventHandler ActiveDocumentChanged;
        public event EventHandler HostStatusChanged;

        public ReportHostStatus HostStatus => _host;
        public ActiveDocumentIdentity ActiveDocument => _active;

        /// <summary>ipt-mcp reports carry no links, so no link ever navigates to a document.</summary>
        public bool IsDocumentOpen(ReportDocument document) => false;

        public DateTime Now => DateTime.Now;

        public TimeZoneInfo LocalTimeZone
        {
            get
            {
                // An open Reports window must notice an OS time-zone change without restarting Inventor.
                TimeZoneInfo.ClearCachedData();
                return TimeZoneInfo.Local;
            }
        }

        public IReadOnlyList<AgentReport> LoadReports()
        {
            var local = _files.ListWithNames(_directory)
                .Select(entry => (entry.FileName, Report: IptReportAdapter.ToAgentReport(entry.Item)));
            var imported = _imported.ListWithNames();
            return local.Concat(imported)
                .OrderByDescending(entry => entry.FileName, StringComparer.Ordinal)
                .Take(ReportFiles.MaxListed)
                .Select(entry => entry.Report)
                .ToList();
        }

        public void DeleteReport(string reportId)
        {
            ReportFiles.Delete(_directory, reportId);
            _imported.Delete(reportId);
        }

        public ReportImportOutcome ImportReport(string path)
        {
            var parsed = ReportShareFile.Read(path, DateTime.UtcNow);
            if (parsed.Error != ReportShareError.None)
                return new ReportImportOutcome { Error = parsed.Error, SourceHost = parsed.SourceHost };
            try
            {
                var saved = _imported.SaveImported(parsed.Report);
                return new ReportImportOutcome { ReportId = saved.ReportId, Replaced = saved.Replaced };
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                System.Diagnostics.Trace.WriteLine("[ipt-mcp] Reports: import write failed: " + ex.Message);
                return new ReportImportOutcome { Error = ReportShareError.WriteFailed };
            }
        }

        public ReportShareError ExportReport(AgentReport report, string sharedBy, string note, string path)
        {
            var exported = ReportShareFile.Export(report, sharedBy, note, DateTime.UtcNow);
            if (exported.Error != ReportShareError.None) return exported.Error;
            try
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, exported.Bytes);
                return ReportShareError.None;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                System.Diagnostics.Trace.WriteLine("[ipt-mcp] Reports: export write failed: " + ex.Message);
                return ReportShareError.WriteFailed;
            }
        }

        public string ShareFileName(AgentReport report) => ReportShareFile.FileName(report?.Summary, DateTime.Now);

        public string SharedBy => _configPath != null ? ToastConfigStore.LoadReportsShareFrom(_configPath) : _memorySharedBy;

        public void RememberSharedBy(string name)
        {
            var normalized = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
            if (string.Equals(normalized, SharedBy, StringComparison.Ordinal)) return;
            if (_configPath == null) { _memorySharedBy = normalized; return; }
            if (!ToastConfigStore.SaveReportsShareFrom(_configPath, normalized))
                System.Diagnostics.Trace.WriteLine("[ipt-mcp] Reports: could not save reportsShareFrom.");
        }

        public bool Post(Action action)
        {
            if (action == null || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return false;
            try
            {
                var op = _dispatcher.BeginInvoke(action);
                return op != null && op.Status != DispatcherOperationStatus.Aborted;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        public bool CopyText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                return true;
            }
            catch (Exception) // another program can hold the clipboard open
            {
                return false;
            }
        }

        /// <summary>Any thread: the active document changed (title is what the recorded writes name).</summary>
        internal void SetActiveDocument(ActiveDocumentIdentity next)
        {
            var current = _active;
            if (string.Equals(current?.Token, next?.Token, StringComparison.Ordinal)
                && string.Equals(current?.Path, next?.Path, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current?.Title, next?.Title, StringComparison.Ordinal)
                && string.Equals(current?.MatchName, next?.MatchName, StringComparison.Ordinal)) return;
            _active = next;
            ActiveDocumentChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void RefreshHostStatus()
        {
            var next = Capture();
            var current = _host;
            if (current != null && current.Pid == next.Pid && current.Running == next.Running
                && current.Transport == next.Transport && current.Endpoint == next.Endpoint) return;
            _host = next;
            HostStatusChanged?.Invoke(this, EventArgs.Empty);
        }

        private ReportHostStatus Capture()
        {
            try { return _hostStatus() ?? new ReportHostStatus(0, false, null); }
            catch { return new ReportHostStatus(0, false, null); }
        }

        public void Dispose()
        {
            _watcher.Changed -= OnFolderChanged;
            _watcher.Dispose();
        }

        private void OnFolderChanged(object sender, EventArgs e) => ReportsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>ipt-mcp reports have no links, so nothing is ever navigated.</summary>
    internal sealed class NoReportNavigation : INavigationService
    {
        public void Navigate(ReportNavigationRequest request) { }
        public event EventHandler<ReportNavigationRequest> Started { add { } remove { } }
        public event EventHandler<ReportNavigationResult> Completed { add { } remove { } }
    }
}
#endif
