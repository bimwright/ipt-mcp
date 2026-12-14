#nullable disable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Views.Toast;
using Bimwright.Ipt.Shared.Reports.Model;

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
        private bool _windowVisible = true, _activeDirty;
        private volatile bool _disposed;
        private long _generation;
        private Task _refreshTask;
        private string _pendingReportId;
        private ReportFilter _filter = ReportFilter.ActiveDrawing;
        private DisplayMode _mode;
        private ReportListItemViewModel _selectedReport;
        private ReportDetailViewModel _selectedDetail;
        private bool _deleteConfirmation, _navigationPending;
        private string _statusText = "";
        private ReportStatusTone _statusTone;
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
                            _all.Clear();
                            foreach (var report in loaded ?? new AgentReport[0])
                            {
                                if (report == null) continue;
                                if (report.ReportId != null && previous.TryGetValue(report.ReportId, out var kept)
                                    && string.Equals(kept.Report.UpdatedUtc, report.UpdatedUtc, StringComparison.Ordinal))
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
            SetSelection(selected);
            if (retainedSelection) OnPropertyChanged(nameof(SelectedReport));
            OnPropertyChanged(nameof(EmptyText));
            return reveal;
        }

        private void SetSelection(ReportListItemViewModel selected)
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
                SetStatus("", ReportStatusTone.Neutral);
            }
            DeleteCommand.RaiseCanExecuteChanged();
            CopyCommand.RaiseCanExecuteChanged();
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
            SetProperty(ref _statusText, text, nameof(StatusText));
            SetProperty(ref _statusTone, tone, nameof(StatusTone));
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
        }
    }
}
