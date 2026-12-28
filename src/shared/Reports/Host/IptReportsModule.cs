#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
#nullable disable
using System;
using System.Windows;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Reports.Views;
using Bimwright.Ipt.Shared.Views;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Shared.Reports.Host
{
    /// <summary>
    /// The Reports window (shared with dwg-mcp and rvt-mcp) in Inventor: one window on the history UI thread,
    /// opened from the ribbon or a toast report row. Closing hides it; Inventor shutdown closes it. Inventor's
    /// thread only pushes the active document title and the theme, and never waits on the window. The window takes
    /// the toast's Light/Dark preference (Q11-Toast: one toastTheme for both).
    /// </summary>
    internal sealed class IptReportsModule : IDisposable
    {
        private const string WindowKey = "reports";
        private readonly HistoryHost _host;
        private readonly string _directory;
        private readonly string _configPath;
        private readonly Func<IntPtr> _inventorWindow;
        private readonly Func<ReportHostStatus> _hostStatus;
        private volatile ActiveDocumentIdentity _active;
        private volatile string _theme;
        private volatile IptReportsRuntime _runtime;   // history thread creates it; any thread reads it
        private ReportsViewModel _viewModel;           // history thread only
        private ReportsWindow _window;                 // history thread only

        public IptReportsModule(HistoryHost host, string directory, string configPath,
            Func<IntPtr> inventorWindow, Func<ReportHostStatus> hostStatus)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _directory = directory ?? throw new ArgumentNullException(nameof(directory));
            _configPath = configPath;
            _inventorWindow = inventorWindow;
            _hostStatus = hostStatus ?? throw new ArgumentNullException(nameof(hostStatus));
            _theme = configPath == null ? PreferenceValues.DefaultToastTheme : ToastConfigStore.LoadTheme(configPath);
            L.Changed += OnLanguageChanged;
        }

        /// <summary>Stops following the UI language; the window itself closes with the history thread.</summary>
        public void Dispose() => L.Changed -= OnLanguageChanged;

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            if (_runtime == null) return;
            _host.Post(() => _window?.RefreshLocalization());
        }

        /// <summary>True once the window exists (shown or hidden); Inventor then keeps its document current.</summary>
        public bool IsOpen => _runtime != null;

        /// <summary>Any thread: show the window, at <paramref name="reportId"/> when given.</summary>
        public void ShowOrFocus(string reportId = null)
        {
            _host.ShowOrFocus(WindowKey, () => Create(reportId), window =>
            {
                (window as ReportsWindow)?.SetDarkTheme(IsDark);
                _runtime?.RefreshHostStatus();
                if (!string.IsNullOrEmpty(reportId)) _viewModel?.ShowReport(reportId);
            });
        }

        /// <summary>Any thread: the toastTheme preference ("light" | "dark"); an open window re-themes at once.</summary>
        public void SetTheme(string theme)
        {
            _theme = PreferenceValues.ToastTheme(theme);
            if (_runtime == null) return;
            _host.Post(() => _window?.SetDarkTheme(IsDark));
        }

        private bool IsDark => PreferenceValues.ResolveToastDark(_theme);

        /// <summary>Inventor's thread: the active document's title (what recorded writes name) and path.</summary>
        public void SetActiveDocument(string title, string path)
        {
            var next = string.IsNullOrEmpty(title) && string.IsNullOrEmpty(path)
                ? null : new ActiveDocumentIdentity
                {
                    Token = title,
                    Title = title,
                    Path = string.IsNullOrEmpty(path) ? null : path,
                    MatchName = ReportMatchName.ForDocument(title, path)
                };
            _active = next;
            _runtime?.SetActiveDocument(next);
        }

        private Window Create(string reportId)
        {
            var runtime = new IptReportsRuntime(_directory, Dispatcher.CurrentDispatcher, _hostStatus, _active, _configPath);
            var state = _configPath == null ? new ReportsWindowState() : ToastConfigStore.LoadReportsWindow(_configPath);
            var viewModel = new ReportsViewModel(runtime, new NoReportNavigation(),
                state.Mode == ReportsWindowMode.Compact ? DisplayMode.Compact : DisplayMode.Wide);
            var window = new ReportsWindow(viewModel, state, SaveState, new ReportsScreen(_inventorWindow), IsDark);
            window.Closed += (_, _) =>
            {
                _runtime = null;
                _viewModel = null;
                _window = null;
                viewModel.Dispose();
                runtime.Dispose();
            };
            _runtime = runtime;
            _viewModel = viewModel;
            _window = window;
            if (!string.IsNullOrEmpty(reportId)) viewModel.ShowReport(reportId);
            return window;
        }

        private void SaveState(ReportsWindowState state)
        {
            if (_configPath != null && !ToastConfigStore.SaveReportsWindow(_configPath, state))
                System.Diagnostics.Trace.WriteLine("[ipt-mcp] Reports: the window state could not be saved.");
        }
    }
}
#endif
