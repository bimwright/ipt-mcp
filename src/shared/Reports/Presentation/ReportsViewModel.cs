#nullable disable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Views.Toast;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Storage;

namespace Bimwright.Ipt.Shared.Reports.Presentation
{
    public enum ReportFilter { ActiveDrawing, All }
    public enum DisplayMode { Wide, Compact }
    public enum ReportStatusTone { Neutral, Success, Warning, Error }

    public sealed class ReportListUpdateEventArgs : EventArgs
    {
        public ReportListUpdateEventArgs(bool fromRefresh) { FromRefresh = fromRefresh; }
        public bool FromRefresh { get; }
    }

    public sealed class ReportsViewModel : ObservableObject, IDisposable
    {
        private readonly IReportsRuntime _runtime;
        private readonly INavigationService _navigation;
        private readonly object _gate = new object();
        private readonly List<ReportListItemViewModel> _all = new List<ReportListItemViewModel>();
        private readonly HashSet<TaskCompletionSource<bool>> _pendingPosts = new HashSet<TaskCompletionSource<bool>>();
        private bool _loading, _pending, _rebuildingVisible;
        private bool _relocalize;   // guarded by _gate: the next reload replaces every item, whose body holds catalog text
        private volatile bool _windowVisible = true;
        private bool _activeDirty;
        private volatile bool _disposed;
        private long _generation;
        private Task _refreshTask;
        private Task _importTail = Task.CompletedTask, _exportTail = Task.CompletedTask;
        private string _pendingReportId;
        private ReportFilter _filter = ReportFilter.ActiveDrawing;
        private DisplayMode _mode;
        private ReportListItemViewModel _selectedReport;
        private ReportDetailViewModel _selectedDetail;
        private bool _deleteConfirmation, _navigationPending, _revealKeepsStatus;
        private string _statusText = "";
        private ReportStatusTone _statusTone;
        private int _statusSequence;
        private DateTime _calendarDate;
        private TimeZoneInfo _calendarZone;

        public ReportsViewModel(IReportsRuntime runtime, INavigationService navigation, DisplayMode initialMode)
        {
            _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _mode = initialMode;
            Reports = new ObservableCollection<ReportListItemViewModel>();
            DeleteCommand = new RelayCommand(Delete, () => !_disposed && SelectedReport != null);
            CopyCommand = new RelayCommand(Copy, () => !_disposed && SelectedDetail != null);
            ShareCommand = new RelayCommand(() => ShareRequested?.Invoke(this, EventArgs.Empty), () => !_disposed && SelectedReport != null);
            ImportCommand = new RelayCommand(() => ImportRequested?.Invoke(this, EventArgs.Empty), () => !_disposed);
            runtime.ReportsChanged += OnReportsChanged;
            runtime.ActiveDocumentChanged += OnActiveDocumentChanged;
            runtime.HostStatusChanged += OnHostStatusChanged;
            navigation.Started += OnNavigationStarted;
            navigation.Completed += OnNavigationCompleted;
        }

        public ObservableCollection<ReportListItemViewModel> Reports { get; }
        public event EventHandler<ReportListUpdateEventArgs> ListUpdating;
        public event EventHandler<ReportListUpdateEventArgs> ListUpdated;
        public event EventHandler RevealRequested;
        public RelayCommand DeleteCommand { get; }
        public RelayCommand CopyCommand { get; }
        /// <summary>Opens the Share dialog for the selected report (the window owns the dialog).</summary>
        public RelayCommand ShareCommand { get; }
        public event EventHandler ShareRequested;
        /// <summary>Opens the file picker for Import (the window owns the dialog); always available (RC-UI-02).</summary>
        public RelayCommand ImportCommand { get; }
        public event EventHandler ImportRequested;
        /// <summary>Files read from one Import or drop; the rest are counted as skipped (RC-UI-02).</summary>
        public const int MaxImportFiles = 20;
        /// <summary>The import started last, or a completed task (tests await it).</summary>
        internal Task PendingImport { get; private set; } = Task.CompletedTask;
        /// <summary>The export started last, or a completed task (tests await it).</summary>
        internal Task PendingExport { get; private set; } = Task.CompletedTask;
        /// <summary>The "From" name the Share dialog starts with.</summary>
        public string SharedBy => _runtime.SharedBy ?? "";
        /// <summary>Default .bwreport file name for a specific report snapshot (RC-SHR-02).</summary>
        public string ShareFileNameFor(AgentReport report) => _runtime.ShareFileName(report);
        public int CopyAttempt { get; private set; }
        public bool LastCopySucceeded { get; private set; }
        /// <summary>The refresh running now, or a completed task (tests await it).</summary>
        internal Task PendingRefresh { get { lock (_gate) return _loading ? _refreshTask : Task.CompletedTask; } }
        internal ReportReadingPosition CompactReadingPosition { get; set; }
        internal ReportReadingPosition WideReadingPosition { get; set; }
        public ReportHostStatus HostStatus => _runtime.HostStatus;
        private void OnHostStatusChanged(object sender, EventArgs e) => _runtime.Post(() =>
        {
            if (!_disposed) OnPropertyChanged(nameof(HostStatus));
        });
        public ReportFilter Filter
        {
            get => _filter;
            set
            {
                if (!SetProperty(ref _filter, value)) return;
                CancelDelete();
                RebuildVisible();
            }
        }
        public DisplayMode Mode
        {
            get => _mode;
            set
            {
                if (!SetProperty(ref _mode, value)) return;
                CancelDelete();
                if (_mode == DisplayMode.Wide && SelectedReport == null && Reports.Count > 0)
                    SetSelection(Reports[0]);
            }
        }
        public ReportListItemViewModel SelectedReport
        {
            get => _selectedReport;
            set
            {
                if (_rebuildingVisible) return;
                if (value != null && !Reports.Contains(value)) return;
                if (value == null && Mode == DisplayMode.Wide && Reports.Count > 0) value = Reports[0];
                _revealKeepsStatus = false;
                SetSelection(value);
                CompactReadingPosition = WideReadingPosition = null;
                if (value != null) RevealRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        public ReportDetailViewModel SelectedDetail => _selectedDetail;
        public bool IsDeleteConfirmationPending => _deleteConfirmation;
        public string DeleteLabel => L.T(_deleteConfirmation ? "reports.delete.confirm" : "reports.delete.button");
        public string StatusText => _statusText;
        public ReportStatusTone StatusTone => _statusTone;
        public int StatusSequence => _statusSequence;
        public string EmptyText => Filter == ReportFilter.ActiveDrawing && _runtime.ActiveDocument == null
            ? L.T("reports.empty.noActiveDocument")
            : _all.Count == 0 ? L.T("reports.empty.noReports")
            : Filter == ReportFilter.ActiveDrawing ? L.T("reports.empty.noDrawingReports") : L.T("reports.empty.noReports");

        public Task RefreshAsync()
        {
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _generation++;
                if (_loading)
                {
                    _pending = true;
                    return _refreshTask;
                }
                _loading = true;
                _refreshTask = Task.Run(RefreshLoopAsync);
                return _refreshTask;
            }
        }

        private async Task RefreshLoopAsync()
        {
            while (true)
            {
                long generation;
                lock (_gate) { generation = _generation; _pending = false; }
                IReadOnlyList<AgentReport> loaded = null;
                Exception error = null;
                try { loaded = _runtime.LoadReports(); }
                catch (Exception ex) { error = ex; }
                try
                {
                    await PostAsync(() =>
                    {
                        lock (_gate)
                        {
                            if (_disposed || generation != _generation) return;
                            if (error != null) { SetStatus(L.T("reports.status.loadFailed"), ReportStatusTone.Error); return; }
                            // An unchanged report keeps its view models, so a reload does not reset what the user is reading.
                            var previous = new Dictionary<string, ReportListItemViewModel>(StringComparer.Ordinal);
                            foreach (var item in _all)
                                if (item.ReportId != null && !previous.ContainsKey(item.ReportId)) previous.Add(item.ReportId, item);
                            if (_relocalize) { previous.Clear(); _relocalize = false; }
                            _all.Clear();
                            foreach (var report in loaded ?? new AgentReport[0])
                            {
                                if (report == null) continue;
                                if (report.ReportId != null && previous.TryGetValue(report.ReportId, out var kept)
                                    && string.Equals(kept.Report.UpdatedUtc, report.UpdatedUtc, StringComparison.Ordinal)
                                    && string.Equals(kept.Report.Share?.ImportedUtc, report.Share?.ImportedUtc, StringComparison.Ordinal))
                                {
                                    previous.Remove(report.ReportId);
                                    _all.Add(kept);
                                }
                                else _all.Add(new ReportListItemViewModel(report, () => _runtime.ActiveDocument, () => _runtime.Now));
                            }
                            RebuildVisible(true);
                        }
                    }).ConfigureAwait(false);
                }
                catch
                {
                    lock (_gate) { _loading = false; }
                    throw;
                }
                lock (_gate)
                {
                    if (!_disposed && _pending) continue;
                    _loading = false;
                    return;
                }
            }
        }

        /// <summary>
        /// Runs <paramref name="action"/> on the UI thread. The task also ends (without running the action) when the
        /// runtime refuses the post or the view model is disposed, so a refresh never waits on a dispatcher that has
        /// shut down (BW-REPORT-001 RC-PRF-06a).
        /// </summary>
        private Task PostAsync(Action action)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                _pendingPosts.Add(completion);
            }
            bool queued;
            try
            {
                queued = _runtime.Post(() =>
                {
                    try { action(); completion.TrySetResult(true); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    finally { lock (_gate) _pendingPosts.Remove(completion); }
                });
            }
            catch
            {
                lock (_gate) _pendingPosts.Remove(completion);
                throw;
            }
            if (!queued)
            {
                lock (_gate) _pendingPosts.Remove(completion);
                completion.TrySetResult(false);
            }
            return completion.Task;
        }

        /// <summary>
        /// The window tells the view model when it is hidden or shown. While hidden, folder and active-document events
        /// only mark the list stale; showing the window applies them with one refresh (BW-REPORT-001 RC-PRF-02).
        /// </summary>
        public void SetWindowVisible(bool visible)
        {
            if (_disposed) return;
            _windowVisible = visible;
            if (!visible) return;
            if (_activeDirty)
            {
                _activeDirty = false;
                foreach (var item in _all) item.UpdateActiveDocument();
                _selectedDetail?.UpdateActiveDocument();
            }
            _ = RefreshAsync();
        }

        public void SelectReport(ReportListItemViewModel report)
        {
            if (Mode == DisplayMode.Compact && report != null && ReferenceEquals(report, SelectedReport)) SelectedReport = null;
            else SelectedReport = report;
        }

        public void ShowReport(string reportId)
        {
            if (_disposed || string.IsNullOrEmpty(reportId)) return;
            _pendingReportId = reportId;
            _revealKeepsStatus = false;
            if (_all.Any(r => string.Equals(r.ReportId, reportId, StringComparison.Ordinal))) RebuildVisible();
            else _ = RefreshAsync();
        }

        public void RefreshDates()
        {
            if (_disposed) return;
            var zone = _runtime.LocalTimeZone;
            if (_calendarDate == _runtime.Now.Date && Equals(_calendarZone, zone)) return;
            RebuildVisible();
        }

        /// <summary>
        /// The UI language changed: date headings now, the bodies (their "Recorded writes" section is catalog text)
        /// with a reload. The status line goes back to its hint, because it holds text in the old language.
        /// </summary>
        public void RefreshLocalization()
        {
            if (_disposed) return;
            lock (_gate) _relocalize = true;
            if (!_navigationPending) SetStatus("", ReportStatusTone.Neutral);
            RebuildVisible();
            OnPropertyChanged(nameof(DeleteLabel));
            if (_windowVisible) _ = RefreshAsync();
        }

        private void RebuildVisible(bool fromRefresh = false)
        {
            var update = new ReportListUpdateEventArgs(fromRefresh);
            ListUpdating?.Invoke(this, update);
            bool reveal;
            try { reveal = RebuildVisibleCore(); }
            finally { ListUpdated?.Invoke(this, update); }
            if (reveal)
            {
                CompactReadingPosition = WideReadingPosition = null;
                RevealRequested?.Invoke(this, EventArgs.Empty);
            }
        }

        private bool RebuildVisibleCore()
        {
            var reveal = false;
            var desiredId = _selectedReport?.ReportId;
            if (_pendingReportId != null)
            {
                var target = _all.FirstOrDefault(r => string.Equals(r.ReportId, _pendingReportId, StringComparison.Ordinal));
                if (target != null)
                {
                    if (_filter == ReportFilter.ActiveDrawing && target.IsOtherDrawing)
                    {
                        _filter = ReportFilter.All;
                        OnPropertyChanged(nameof(Filter));
                        CancelDelete();
                    }
                    desiredId = target.ReportId;
                    _pendingReportId = null;
                    reveal = true;
                }
            }
            var zone = _runtime.LocalTimeZone;
            var now = _runtime.Now;
            _calendarDate = now.Date;
            _calendarZone = zone;
            foreach (var item in _all) item.RefreshCalendar(now, zone);
            var visible = (_filter == ReportFilter.All ? _all : _all.Where(r => !r.IsOtherDrawing))
                .OrderByDescending(r => r.LocalDay).ThenByDescending(r => r.CreatedInstant).ToList();
            foreach (var day in visible.GroupBy(r => r.LocalDay))
            {
                var first = true;
                foreach (var item in day)
                {
                    item.SetDayHeading(first ? ReportCalendar.Header(day.Key, day.Count(), now) : "");
                    first = false;
                }
            }
            _rebuildingVisible = true;
            try
            {
                // Insert and move in place instead of resetting, so a bound list keeps its scroll position.
                for (var i = 0; i < visible.Count; i++)
                {
                    var index = Reports.IndexOf(visible[i]);
                    if (index == i) continue;
                    if (index < 0) Reports.Insert(i, visible[i]);
                    else Reports.Move(index, i);
                }
                while (Reports.Count > visible.Count) Reports.RemoveAt(Reports.Count - 1);
            }
            finally { _rebuildingVisible = false; }
            var selected = Reports.FirstOrDefault(r => string.Equals(r.ReportId, desiredId, StringComparison.Ordinal));
            if (selected == null && Mode == DisplayMode.Wide && Reports.Count > 0) selected = Reports[0];
            var retainedSelection = selected != null && ReferenceEquals(_selectedReport, selected);
            var keepStatus = reveal && _revealKeepsStatus;
            if (reveal) _revealKeepsStatus = false;
            SetSelection(selected, keepStatus);
            if (retainedSelection) OnPropertyChanged(nameof(SelectedReport));
            OnPropertyChanged(nameof(EmptyText));
            return reveal;
        }

        private void SetSelection(ReportListItemViewModel selected, bool keepStatus = false)
        {
            var changedId = !string.Equals(_selectedReport?.ReportId, selected?.ReportId, StringComparison.Ordinal);
            if (ReferenceEquals(_selectedReport, selected)) return;
            var previousDetail = _selectedDetail;
            _selectedReport = selected;
            _selectedDetail = selected == null ? null : new ReportDetailViewModel(selected.Report, _navigation,
                _runtime.IsDocumentOpen, () => _runtime.Now);
            if (!changedId && previousDetail != null && _selectedDetail != null
                && string.Equals(previousDetail.Report.Body, _selectedDetail.Report.Body, StringComparison.Ordinal))
            {
                foreach (var pair in previousDetail.ExpandedBodySections) _selectedDetail.ExpandedBodySections[pair.Key] = pair.Value;
                foreach (var pair in previousDetail.BodyTablePages) _selectedDetail.BodyTablePages[pair.Key] = pair.Value;
            }
            OnPropertyChanged(nameof(SelectedReport));
            OnPropertyChanged(nameof(SelectedDetail));
            if (changedId)
            {
                CancelDelete();
                if (!keepStatus) SetStatus("", ReportStatusTone.Neutral);
            }
            DeleteCommand.RaiseCanExecuteChanged();
            CopyCommand.RaiseCanExecuteChanged();
            ShareCommand.RaiseCanExecuteChanged();
        }

        private void Delete()
        {
            if (!_deleteConfirmation)
            {
                _deleteConfirmation = true;
                OnPropertyChanged(nameof(IsDeleteConfirmationPending));
                OnPropertyChanged(nameof(DeleteLabel));
                return;
            }
            var reportId = SelectedReport.ReportId;
            CancelDelete();
            try
            {
                _runtime.DeleteReport(reportId);
                lock (_gate)
                {
                    if (_loading) { _generation++; _pending = true; }
                }
                _all.RemoveAll(r => string.Equals(r.ReportId, reportId, StringComparison.Ordinal));
                RebuildVisible();
                SetStatus(L.T("reports.status.deleted"), ReportStatusTone.Success);
            }
            catch (Exception)
            {
                SetStatus(L.T("reports.status.deleteFailed"), ReportStatusTone.Error);
            }
        }

        private void CancelDelete()
        {
            if (!_deleteConfirmation) return;
            _deleteConfirmation = false;
            OnPropertyChanged(nameof(IsDeleteConfirmationPending));
            OnPropertyChanged(nameof(DeleteLabel));
        }

        private void Copy()
        {
            var plain = SelectedDetail.Body.ToPlainText();
            var text = SelectedDetail.Summary ?? "";
            if (!string.IsNullOrEmpty(plain)) text += "\n\n" + plain;
            var copied = _runtime.CopyText(text);
            LastCopySucceeded = copied;
            CopyAttempt++;
            OnPropertyChanged(nameof(CopyAttempt));
            SetStatus(copied ? L.T("reports.status.copied") : L.T("reports.status.copyFailed"),
                copied ? ReportStatusTone.Success : ReportStatusTone.Error);
        }

        /// <summary>
        /// Imports up to <see cref="MaxImportFiles"/> .bwreport files off the UI thread, reports a summary on the status
        /// line and opens the last imported report, switching the filter to All when it belongs to another document (RC-UI-02).
        /// </summary>
        public Task ImportAsync(IReadOnlyList<string> paths)
        {
            var files = (paths ?? new string[0]).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (files.Count == 0) return Task.CompletedTask;
            var extra = Math.Max(0, files.Count - MaxImportFiles);
            files = files.Take(MaxImportFiles).ToList();
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                var prior = _importTail;
                _importTail = PendingImport = RunAfterAsync(prior, () => ImportCoreAsync(files, extra));
                return PendingImport;
            }
        }

        private async Task ImportCoreAsync(List<string> files, int extra)
        {
            if (_disposed) return;
            var outcomes = await Task.Run(() => files.Select(ImportOne).ToList()).ConfigureAwait(false);
            await PostAsync(() =>
            {
                if (_disposed) return;
                var done = outcomes.Where(o => o.Error == ReportShareError.None && !string.IsNullOrEmpty(o.ReportId)).ToList();
                var skipped = outcomes.Count - done.Count + extra;
                if (outcomes.Count == 1 && extra == 0)
                {
                    if (done.Count == 1) SetStatus(L.T(done[0].Replaced ? "reports.status.importUpdated" : "reports.status.imported"), ReportStatusTone.Success);
                    else SetStatus(ImportErrorText(outcomes[0]), ReportStatusTone.Error);
                }
                else SetStatus(L.T("reports.status.importedMany", ("imported", done.Count), ("skipped", skipped)),
                    done.Count == 0 ? ReportStatusTone.Error : skipped > 0 ? ReportStatusTone.Warning : ReportStatusTone.Success);
                if (done.Count == 0) return;
                _pendingReportId = done[done.Count - 1].ReportId;
                _revealKeepsStatus = true;
                _ = RefreshAsync();
            }).ConfigureAwait(false);
        }

        private ReportImportOutcome ImportOne(string path)
        {
            try { return _runtime.ImportReport(path) ?? new ReportImportOutcome { Error = ReportShareError.ReadFailed }; }
            catch (Exception) { return new ReportImportOutcome { Error = ReportShareError.ReadFailed }; }
        }

        internal static string ImportErrorText(ReportImportOutcome outcome)
        {
            switch (outcome?.Error)
            {
                case ReportShareError.TooLarge: return L.T("reports.import.error.tooLarge");
                case ReportShareError.InvalidFormat: return L.T("reports.import.error.invalidFormat");
                case ReportShareError.WrongProduct: return L.T("reports.import.error.wrongProduct", ("host", outcome.SourceHost ?? ""));
                case ReportShareError.NewerVersion: return L.T("reports.import.error.newerVersion");
                case ReportShareError.Invalid: return L.T("reports.import.error.invalid");
                case ReportShareError.WriteFailed: return L.T("reports.import.error.writeFailed");
                default: return L.T("reports.import.error.readFailed");
            }
        }

        /// <summary>Writes the selected report to <paramref name="path"/> off the UI thread and remembers the "From" name (RC-UI-01, RC-UI-04).</summary>
        public Task ExportAsync(string path, string sharedBy, string note) =>
            ExportAsync(SelectedReport?.Report, path, sharedBy, note);

        /// <summary>Writes <paramref name="report"/> to <paramref name="path"/> off the UI thread (pinned when Share opened).</summary>
        public Task ExportAsync(AgentReport report, string path, string sharedBy, string note)
        {
            if (report == null || string.IsNullOrEmpty(path)) return Task.CompletedTask;
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                var prior = _exportTail;
                _exportTail = PendingExport = RunAfterAsync(prior, () => ExportCoreAsync(report, path, sharedBy, note));
                return PendingExport;
            }
        }

        private static async Task RunAfterAsync(Task prior, Func<Task> next)
        {
            try { await prior.ConfigureAwait(false); }
            catch (Exception) { }
            await next().ConfigureAwait(false);
        }

        private async Task ExportCoreAsync(AgentReport report, string path, string sharedBy, string note)
        {
            if (_disposed) return;
            var error = await Task.Run(() =>
            {
                ReportShareError result;
                try { result = _runtime.ExportReport(report, sharedBy, note, path); }
                catch (Exception) { return ReportShareError.WriteFailed; }
                if (result == ReportShareError.None)
                {
                    var maskedBy = string.IsNullOrWhiteSpace(sharedBy) ? null : ReportShareFile.MaskSecretText(sharedBy.Trim());
                    try { _runtime.RememberSharedBy(maskedBy); } catch (Exception) { }
                }
                return result;
            }).ConfigureAwait(false);
            await PostAsync(() =>
            {
                if (_disposed) return;
                if (error == ReportShareError.None) SetStatus(L.T("reports.status.exported", ("file", Path.GetFileName(path))), ReportStatusTone.Success);
                else SetStatus(ExportErrorText(error), ReportStatusTone.Error);
            }).ConfigureAwait(false);
        }

        internal static string ExportErrorText(ReportShareError error)
        {
            switch (error)
            {
                case ReportShareError.TooLarge: return L.T("reports.status.exportTooLarge");
                case ReportShareError.Invalid: return L.T("reports.status.exportInvalid");
                default: return L.T("reports.status.exportFailed");
            }
        }

        // A hidden window skips the reload; SetWindowVisible(true) reloads once when it is shown again (RC-PRF-02).
        private void OnReportsChanged(object sender, EventArgs e) { if (!_disposed && _windowVisible) _ = RefreshAsync(); }
        private void OnActiveDocumentChanged(object sender, EventArgs e)
        {
            _runtime.Post(() =>
            {
                if (_disposed) return;
                if (!_windowVisible) { _activeDirty = true; return; }
                foreach (var item in _all) item.UpdateActiveDocument();
                _selectedDetail?.UpdateActiveDocument();
                RebuildVisible();
            });
        }
        private void OnNavigationStarted(object sender, ReportNavigationRequest request)
        {
            _runtime.Post(() =>
            {
                if (_disposed) return;
                _navigationPending = true;
                SetStatus(L.T("reports.navigation.pending"), ReportStatusTone.Neutral);
            });
        }
        private void OnNavigationCompleted(object sender, ReportNavigationResult result)
        {
            _runtime.Post(() =>
            {
                if (_disposed || result == null) return;
                if (result.Outcome == ReportNavigationOutcome.NotMatched)
                {
                    if (_navigationPending) SetStatus("", ReportStatusTone.Neutral);
                    _navigationPending = false;
                    return;
                }
                _navigationPending = false;
                switch (result.Outcome)
                {
                    case ReportNavigationOutcome.Selected:
                        if (result.MissingCount > 0)
                            SetStatus(L.T("reports.navigation.selectedSome", ("selected", result.SelectedCount), ("missing", result.MissingCount),
                                ("total", result.SelectedCount + result.MissingCount), ("layout", result.LayoutName ?? "")), ReportStatusTone.Warning);
                        else SetStatus(L.T("reports.navigation.selected", ("selected", result.SelectedCount), ("layout", result.LayoutName ?? "")), ReportStatusTone.Success);
                        break;
                    case ReportNavigationOutcome.EntitiesGone: SetStatus(L.T("reports.navigation.entitiesGone"), ReportStatusTone.Warning); break;
                    case ReportNavigationOutcome.NoExtents: SetStatus(L.T("reports.navigation.noExtents"), ReportStatusTone.Warning); break;
                    case ReportNavigationOutcome.Failed: SetStatus(L.T("reports.navigation.failed"), ReportStatusTone.Error); break;
                }
            });
        }
        private void SetStatus(string text, ReportStatusTone tone)
        {
            _revealKeepsStatus = false;
            SetProperty(ref _statusText, text, nameof(StatusText));
            SetProperty(ref _statusTone, tone, nameof(StatusTone));
            _statusSequence++;
            OnPropertyChanged(nameof(StatusSequence));
        }
        public void Dispose()
        {
            List<TaskCompletionSource<bool>> pending;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _generation++;
                _pending = false;
                pending = _pendingPosts.ToList();
                _pendingPosts.Clear();
            }
            // A post the dispatcher dropped during shutdown would never run; end the waits here.
            foreach (var completion in pending) completion.TrySetResult(false);
            _runtime.ReportsChanged -= OnReportsChanged;
            _runtime.ActiveDocumentChanged -= OnActiveDocumentChanged;
            _runtime.HostStatusChanged -= OnHostStatusChanged;
            _navigation.Started -= OnNavigationStarted;
            _navigation.Completed -= OnNavigationCompleted;
            DeleteCommand.RaiseCanExecuteChanged();
            CopyCommand.RaiseCanExecuteChanged();
            ShareCommand.RaiseCanExecuteChanged();
            ImportCommand.RaiseCanExecuteChanged();
        }
    }
}
