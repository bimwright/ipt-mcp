#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
#nullable disable
using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Infrastructure.UI;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Presentation;
using Bimwright.Ipt.Shared.Presentation.History;

namespace Bimwright.Ipt.Shared.Views
{
    /// <summary>
    /// "BIMwright · MCP Command History" — slim host around <see cref="ActivityHistoryView"/>.
    /// Lives on the dedicated history UI thread (<see cref="HistoryHost"/>), never on Inventor's STA.
    /// </summary>
    public sealed class HistoryWindow : Window, IDisposable
    {
        private readonly ActivityHistoryViewModel _vm;
        private readonly ActivityHistoryView _activitiesView;
        private readonly TextBlock _shellStatus;
        private readonly Button _closeButton;
        private bool _shutdown, _disposed;

        public HistoryWindow(McpSessionLog sessionLog, CommandDispatcher dispatcher,
                             Func<string, string, Task<InventorCommandResult>> rerunAsync)
            : this(new HistoryRuntime(sessionLog, dispatcher, rerunAsync))
        {
        }

        public HistoryWindow(IHistoryRuntime runtime, IHistoryDialogs dialogs = null)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            _vm = new ActivityHistoryViewModel(runtime, dialogs ?? new HistoryDialogs(this));
            DataContext = _vm;

            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(720, area.Width);
            MinHeight = Math.Min(480, area.Height);
            MaxWidth = Math.Max(MinWidth, area.Width);
            MaxHeight = Math.Max(MinHeight, area.Height);
            Width = Math.Min(Math.Max(960, MinWidth), MaxWidth);
            Height = Math.Min(Math.Max(660, MinHeight), MaxHeight);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            Resources.MergedDictionaries.Add(BimwrightStyles.Dictionary);
            ScrollBarFadeBehavior.SetIsEnabled(this, true);

            _activitiesView = new ActivityHistoryView(_vm);

            _shellStatus = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 12, 0)
            };
            _shellStatus.SetBinding(TextBlock.TextProperty, new Binding(nameof(ActivityHistoryViewModel.StatusText)) { Source = _vm });
            _shellStatus.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(ActivityHistoryViewModel.StatusTone))
            {
                Source = _vm,
                Converter = new ToneConverter()
            });

            _closeButton = new Button { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            _closeButton.Click += (s, e) => Close();

            var closePanel = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_closeButton, Dock.Right);
            closePanel.Children.Add(_closeButton);
            closePanel.Children.Add(_shellStatus);

            var closeBar = new Border
            {
                Background = FrozenBrush(0xF7, 0xF8, 0xFA),
                BorderBrush = FrozenBrush(0xE0, 0xE0, 0xE0),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 8),
                Child = closePanel
            };

            var shell = new Grid();
            shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            shell.Children.Add(_activitiesView);
            Grid.SetRow(closeBar, 1);
            shell.Children.Add(closeBar);

            Content = shell;
            _vm.PropertyChanged += OnViewModelChanged;
            IsVisibleChanged += OnVisibleChanged;
            Closed += (s, e) => Dispose();
            ApplyLocalization();
        }

        private void OnViewModelChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.PropertyName == nameof(ActivityHistoryViewModel.StatusText))
            {
                if (string.IsNullOrEmpty(_vm.StatusText)) _shellStatus.ToolTip = null;
                else HistoryChrome.Guide(_shellStatus, _vm.StatusText);
            }
            else if (e.PropertyName == nameof(ActivityHistoryViewModel.LanguageVersion))
            {
                ApplyLocalization();
            }
        }

        private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (IsVisible) { _vm.Activate(); ApplyLocalization(); }
            else _vm.Deactivate();
        }

        private void ApplyLocalization()
        {
            Title = L.T("history.window.title", ("brand", BrandAssets.Wordmark));
            _closeButton.Content = L.T("update.close");
        }

        public void CloseForShutdown()
        {
            _shutdown = true;
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_shutdown)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnClosing(e);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            IsVisibleChanged -= OnVisibleChanged;
            _vm.PropertyChanged -= OnViewModelChanged;
            _activitiesView.Dispose();
            BindingOperations.ClearAllBindings(_shellStatus);
            DataContext = null;
            _vm.Dispose();
        }

        private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private sealed class ToneConverter : IValueConverter
        {
            public object Convert(object value, Type type, object parameter, CultureInfo culture)
                => Equals(value, UiTone.Error) ? Brushes.Firebrick
                    : Equals(value, UiTone.Review) ? FrozenBrush(0x9A, 0x34, 0x12)
                    : Brushes.DimGray;
            public object ConvertBack(object value, Type type, object parameter, CultureInfo culture)
                => Binding.DoNothing;
        }

        private sealed class HistoryDialogs : IHistoryDialogs
        {
            private readonly Window _owner;
            public HistoryDialogs(Window owner) { _owner = owner; }

            public bool ConfirmNewSession() => MessageBox.Show(
                _owner,
                L.T("history.newSession.confirm"),
                L.T("history.newSession.title"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question) == MessageBoxResult.OK;

            public bool ConfirmRerun(bool redacted) => MessageBox.Show(
                _owner,
                L.T(redacted ? "security.send_code.rerunConfirmRedacted" : "security.send_code.rerunConfirm"),
                L.T("security.send_code.rerunConfirmTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }
    }
}
#endif
