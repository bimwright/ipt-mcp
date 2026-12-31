#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Presentation.Status;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Shared.Views;

/// <summary>
/// The ribbon's Status window: connection, language and safety switches, toast settings and version, laid out like
/// rvt-mcp's Settings window. It is modeless and lives on the History UI thread (<see cref="HistoryHost"/>), so it
/// never disables Inventor. Every choice applies and saves at once; the opacity previews while the slider moves and
/// is saved on release. A one-second timer shows what the ribbon, the toast or a client changes meanwhile.
/// </summary>
internal sealed class StatusWindow : Window
{
    private const string Repository = "https://github.com/bimwright/ipt-mcp";
    private const string SaveFailed = "toast.status.saveFailed";
    private const string NotSaved = "settings.notSaved";

    private readonly IStatusRuntime _runtime;
    private readonly DispatcherTimer _refresh;
    // Re-run on every language change, so all text follows the choice while the window is open.
    private readonly List<Action> _localize = new();
    // The catalog key of each row's visible error, so the error follows a language change too.
    private readonly Dictionary<TextBlock, string?> _errors = new();
    private readonly List<DispatcherTimer> _copied = new();
    private readonly List<string> _languageCodes = new() { L.Auto };

    // While true the controls are being filled from a snapshot: their events are not the user's.
    private bool _reading;
    private bool _opacityMoved;
    private StatusSnapshot _state;

    private readonly TabItem _general = new();
    private readonly TabItem _toast = new();
    private readonly TabItem _about = new();
    private readonly Border _statePill = new() { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 4) };
    private readonly Ellipse _stateDot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _stateText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _target = LabelText();
    private readonly TextBlock _transport = LabelText();
    private readonly TextBlock _lastCall = ValueText();
    private readonly TextBlock _sendCode = ValueText();
    private readonly TextBlock _readOnly = ValueText();
    private readonly TextBlock _configPath = CaptionText();
    private readonly TextBlock _toastEnvironment = CaptionText();
    private readonly TextBlock _opacityValue = new()
    {
        Width = 38, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0), FontSize = 12, Foreground = StatusStyles.Secondary,
    };
    private readonly ComboBox _language = new() { Width = 220 };
    private readonly CheckBox _toastsOn = new();
    private readonly CheckBox _paused = new();
    private readonly CheckBox _branding = new();
    private readonly ComboBox _theme = new() { Width = 140 };
    private readonly Slider _opacity = new()
    {
        Minimum = PreferenceValues.MinToastOpacityPercent, Maximum = PreferenceValues.MaxToastOpacityPercent,
        TickFrequency = PreferenceValues.ToastOpacityStepPercent, SmallChange = PreferenceValues.ToastOpacityStepPercent,
        LargeChange = 10, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true, Width = 140,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly ComboBox _horizontal = new() { Width = 120 };
    private readonly ComboBox _vertical = new() { Width = 120 };
    private readonly CheckBox _drag = new();
    private readonly Button _resetPosition = new() { MinWidth = 88 };
    private readonly ComboBox _duration = new() { Width = 120, ItemStringFormat = "{0} s" };

    public StatusWindow(IStatusRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _state = runtime.Read();

        var area = SystemParameters.WorkArea;
        Width = Math.Min(660, area.Width);
        Height = Math.Min(640, area.Height);
        MinWidth = Math.Min(594, Width);
        MinHeight = Math.Min(480, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Foreground = StatusStyles.Text;
        Background = StatusStyles.Background;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Resources.MergedDictionaries.Add(StatusStyles.Create());
        ScrollBarFadeBehavior.SetIsEnabled(this, true);

        var tabs = new TabControl { Margin = new Thickness(20, 6, 20, 0) };
        AddTab(tabs, _general, "settings.tab.general", BuildGeneral());
        AddTab(tabs, _toast, "settings.tab.toast", BuildToast());
        AddTab(tabs, _about, "settings.tab.about", BuildAbout());
        var root = new DockPanel();
        var header = BuildHeader();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(tabs);
        Content = root;
        _localize.Add(() => Title = "ipt-mcp · " + L.T("ribbon.settings.text"));

        ApplyLanguage();
        Connect();

        _refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _refresh.Tick += (_, _) => Refresh();
        Loaded += (_, _) => _refresh.Start();
        L.Changed += OnLanguageChanged;
        ToastSnooze.Changed += OnPauseChanged;
        // Not the preview event: Escape first closes an open drop-down.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Closing += (_, _) => CommitOpacity();
        Closed += (_, _) =>
        {
            _refresh.Stop();
            foreach (var timer in _copied) timer.Stop();
            L.Changed -= OnLanguageChanged;
            ToastSnooze.Changed -= OnPauseChanged;
        };
    }

    /// <summary>Opens on the toast settings, as the gear of the toast card asks.</summary>
    public void ShowToastTab() => _toast.IsSelected = true;

    // ── State ─────────────────────────────────────────────────────────

    private void OnLanguageChanged(object? sender, EventArgs e) => OnWindowThread(ApplyLanguage);

    private void OnPauseChanged() => OnWindowThread(Refresh);

    /// <summary>Both events are raised on the thread that made the change.</summary>
    private void OnWindowThread(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    private void ApplyLanguage()
    {
        _reading = true;   // renaming a selected item is not a new choice
        try { foreach (var apply in _localize) apply(); }
        finally { _reading = false; }
        foreach (var error in new List<TextBlock>(_errors.Keys)) ShowError(error, _errors[error]);
        Refresh();
    }

    internal void Refresh()
    {
        try { _state = _runtime.Read(); } catch { return; }
        _reading = true;
        try
        {
            var (fill, dot, text) = _state.ListenerRunning
                ? (StatusStyles.SuccessFill, StatusStyles.SuccessDot, StatusStyles.SuccessText)
                : (StatusStyles.WarningFill, StatusStyles.WarningDot, StatusStyles.WarningText);
            _statePill.Background = fill;
            _stateDot.Fill = dot;
            _stateText.Foreground = text;
            _stateText.Text = StatusText.State(_state);
            _lastCall.Text = StatusText.LastCall(_state, DateTime.Now);
            Facts(_target, (L.T("status.target"), _state.TargetId));
            Facts(_transport, (L.T("status.transport"), StatusText.TransportKind(_state)),
                (StatusText.EndpointLabel(_state), StatusText.Endpoint(_state)));
            _sendCode.Text = StatusText.OnOff(_state.SendCodeEnabled && !_state.ReadOnly);   // the read-only lock refuses it too
            _readOnly.Text = StatusText.OnOff(_state.ReadOnly);
            _configPath.Text = _state.ConfigPath;
            _language.SelectedIndex = Math.Max(0, _languageCodes.IndexOf(L.NormalizePreference(_state.Language)));

            _toastsOn.IsChecked = _state.ToastsOn;
            _toastEnvironment.Visibility = _state.ToastsSetByEnvironment ? Visibility.Visible : Visibility.Collapsed;
            _paused.IsChecked = _state.Paused;
            _branding.IsChecked = _state.ShowBranding;
            _paused.IsEnabled = _branding.IsEnabled = _state.ToastsOn;
            _theme.SelectedIndex = PreferenceValues.ResolveToastDark(_state.Theme) ? 1 : 0;
            if (!_opacityMoved) _opacity.Value = _state.Opacity;
            _opacityValue.Text = (int)_opacity.Value + "%";
            _horizontal.SelectedIndex = _state.Position.Right ? 1 : 0;
            _vertical.SelectedIndex = _state.Position.Bottom ? 1 : 0;
            _drag.IsChecked = _state.Position.DragEnabled;
            _resetPosition.IsEnabled = _state.Position.HasOffset;
            _duration.SelectedItem = ToastConfigStore.NormalizeIdleSeconds(_state.IdleSeconds);
        }
        finally { _reading = false; }
    }

    // ── Choices ───────────────────────────────────────────────────────

    private void Connect()
    {
        OnSwitch(_toastsOn, SaveFailed, _runtime.SetToastsOn);
        OnSwitch(_paused, NotSaved, _runtime.SetPaused);
        OnSwitch(_branding, SaveFailed, _runtime.SetBranding);
        OnSwitch(_drag, SaveFailed, on => SavePosition(Position().WithDrag(on)));
        OnChoice(_language, SaveFailed, () => _runtime.SetLanguage(_languageCodes[_language.SelectedIndex]));
        OnChoice(_theme, SaveFailed, () => _runtime.SetTheme(
            _theme.SelectedIndex == 1 ? PreferenceValues.ToastThemeDark : PreferenceValues.ToastThemeLight));
        OnChoice(_horizontal, SaveFailed, SaveCorner);
        OnChoice(_vertical, SaveFailed, SaveCorner);
        OnChoice(_duration, NotSaved, () => _runtime.SetIdleSeconds((int)_duration.SelectedItem));
        _resetPosition.Click += (_, _) => Apply(_resetPosition, SaveFailed, () => SavePosition(Position().WithOffset(null, null)));

        _opacity.ValueChanged += (_, _) =>
        {
            if (_reading) return;
            _opacityMoved = true;
            _opacityValue.Text = (int)_opacity.Value + "%";
            try { _runtime.PreviewOpacity((int)_opacity.Value); } catch { }
        };
        _opacity.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => CommitOpacity()));
        _opacity.PreviewMouseLeftButtonUp += (_, _) => CommitOpacity();
        _opacity.KeyUp += (_, _) => CommitOpacity();
        _opacity.LostKeyboardFocus += (_, _) => CommitOpacity();
    }

    /// <summary>The card can be dragged while the window is open, so a change starts from the position of this moment.</summary>
    private ToastPositionOptions Position() => _runtime.Read().Position;

    private bool SaveCorner() =>
        SavePosition(Position().WithCorner(_horizontal.SelectedIndex == 1, _vertical.SelectedIndex == 1));

    /// <summary>The position is saved as a whole, so one success also settles an earlier failure on another row.</summary>
    private bool SavePosition(ToastPositionOptions position)
    {
        if (!_runtime.SetPosition(position)) return false;
        foreach (var control in new FrameworkElement[] { _horizontal, _vertical, _drag, _resetPosition }) ShowError((TextBlock)control.Tag, null);
        return true;
    }

    private void CommitOpacity()
    {
        if (!_opacityMoved) return;
        _opacityMoved = false;
        Apply(_opacity, SaveFailed, () => _runtime.SaveOpacity((int)_opacity.Value));
    }

    private void OnSwitch(CheckBox control, string failed, Func<bool, bool> save)
    {
        RoutedEventHandler changed = (_, _) => Apply(control, failed, () => save(control.IsChecked == true));
        control.Checked += changed;
        control.Unchecked += changed;
    }

    private void OnChoice(ComboBox control, string failed, Func<bool> save)
    {
        control.SelectionChanged += (_, _) => { if (control.SelectedIndex >= 0) Apply(control, failed, save); };
        // A closed drop-down that has the focus takes the wheel as a new choice. Here that would save a setting while
        // the user only scrolls the page, so the page gets the wheel instead.
        control.PreviewMouseWheel += (_, e) =>
        {
            if (control.IsDropDownOpen) return;
            e.Handled = true;
            (control.Parent as UIElement)?.RaiseEvent(
                new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = control });
        };
    }

    private void Apply(FrameworkElement control, string failed, Func<bool> save)
    {
        if (_reading) return;
        bool saved;
        try { saved = save(); } catch { saved = false; }
        if (control.Tag is TextBlock error) ShowError(error, saved ? null : failed);
        Refresh();   // a choice that did not take effect goes back to the value in use
    }

    private void ShowError(TextBlock error, string? key)
    {
        _errors[error] = key;
        error.Text = key == null ? "" : L.T(key);
        error.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── Pages ─────────────────────────────────────────────────────────

    private UIElement BuildHeader()
    {
        var subtitle = new Run { FontWeight = FontWeights.Normal, Foreground = StatusStyles.Secondary };
        _localize.Add(() => subtitle.Text = " " + L.T("ribbon.settings.text"));
        var header = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(20, 14, 20, 0) };
        header.Inlines.Add(new Run(BrandAssets.WordmarkLeft) { Foreground = StatusStyles.BrandBim });
        header.Inlines.Add(new Run(BrandAssets.WordmarkRight) { Foreground = StatusStyles.BrandWright });
        header.Inlines.Add(new Run("  |  ") { FontWeight = FontWeights.Normal, Foreground = StatusStyles.NeutralDot });
        header.Inlines.Add(new Run("IPT-MCP"));
        header.Inlines.Add(subtitle);
        return header;
    }

    private UIElement BuildGeneral()
    {
        var pill = new StackPanel { Orientation = Orientation.Horizontal };
        pill.Children.Add(_stateDot);
        pill.Children.Add(_stateText);
        _statePill.Child = pill;

        var automatic = new ComboBoxItem();
        _localize.Add(() => automatic.Content = L.T("settings.language.auto"));
        _language.Items.Add(automatic);
        // Each language is named in itself, so the choice can be found from any language.
        foreach (var (code, name) in L.Languages)
        {
            _languageCodes.Add(code);
            _language.Items.Add(new ComboBoxItem { Content = name });
        }

        return Page(
            Heading("status.connection"),
            Card(
                Row(Label("status.state"), null, _statePill),
                Row(Label("status.lastCall"), null, _lastCall),
                Row(_target, null, CopyButton(() => _state.TargetId, "status.target")),
                Row(_transport, null, null)),
            Heading("settings.language"),
            Card(Setting("settings.language.label", Caption("settings.language.restart"), _language)),
            Heading("status.safety"),
            Card(
                Row(Label("status.sendCode"), Caption("status.sendCode.help"), _sendCode),
                Row(Label("status.readOnly"), Caption("status.readOnly.help"), _readOnly)),
            Heading("status.privacy"),
            Card(
                Row(Label("settings.toast.heading"), Caption("status.privacy.toasts"), null),
                Row(Label("status.callLog"), Caption("status.callLog.help"), null),
                Row(Label("status.configFile"), _configPath, CopyButton(() => _state.ConfigPath, "status.configFile"))));
    }

    private UIElement BuildToast()
    {
        _localize.Add(() => _toastEnvironment.Text = L.T("status.envOverride", ("name", ToastConfigStore.EnableEnv)));
        AddItems(_theme, "settings.toast.theme.light", "settings.toast.theme.dark");
        AddItems(_horizontal, "settings.position.left", "settings.position.right");
        AddItems(_vertical, "settings.position.top", "settings.position.bottom");
        foreach (var seconds in ToastConfigStore.IdleChoices) _duration.Items.Add(seconds);
        _localize.Add(() => _resetPosition.Content = L.T("settings.position.reset.button"));
        Typography.SetNumeralAlignment(_opacityValue, FontNumeralAlignment.Tabular);
        var opacity = new StackPanel { Orientation = Orientation.Horizontal };
        opacity.Children.Add(_opacity);
        opacity.Children.Add(_opacityValue);

        return Page(
            Heading("settings.toast.heading"),
            Card(
                Setting("settings.toast.enabled", _toastEnvironment, _toastsOn),
                Setting("settings.toast.snooze", Caption("settings.toast.snooze.help"), _paused),
                Setting("settings.toast.brand", Caption("settings.toast.brand.help"), _branding),
                Setting("settings.toast.theme", Caption("settings.toast.theme.help"), _theme),
                Setting("settings.toast.opacity", Caption("settings.toast.opacity.help"), _opacity, opacity),
                Setting("settings.position.horizontal", Caption("settings.position.help"), _horizontal),
                Setting("settings.position.vertical", null, _vertical),
                Setting("settings.position.drag", null, _drag),
                Setting("settings.position.reset", Caption("settings.position.reset.help"), _resetPosition),
                Setting("settings.duration", Caption("settings.duration.help"), _duration)));
    }

    private UIElement BuildAbout()
    {
        var assembly = typeof(StatusWindow).Assembly;
        var version = StatusText.Version(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "");
        var versionLine = CaptionText();
        versionLine.FontSize = 13;
        _localize.Add(() => versionLine.Text = L.T("settings.about.version") + " " + version);
        var description = Caption("settings.about.description");
        description.FontSize = 13;
        description.Margin = new Thickness(0, 6, 0, 12);

        var license = new StackPanel { Orientation = Orientation.Horizontal };
        license.Children.Add(ValueText("Apache-2.0"));
        license.Children.Add(Link("settings.about.viewLicense", Repository + "/blob/master/LICENSE"));
        var links = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        links.Children.Add(Link("settings.about.github", Repository));
        links.Children.Add(Link("settings.about.issues", Repository + "/issues"));

        return Page(
            new TextBlock { Text = "ipt-mcp", FontSize = 20, FontWeight = FontWeights.SemiBold },
            versionLine,
            description,
            Card(
                Row(Label("settings.about.author"), null, ValueText("Khoa Le")),
                Row(Label("settings.about.license"), null, license),
                Row(Label("settings.about.copyright"), null, ValueText("Copyright 2026 Khoa Le"))),
            links);
    }

    // ── Layout ────────────────────────────────────────────────────────

    private void AddTab(TabControl tabs, TabItem tab, string key, UIElement page)
    {
        _localize.Add(() => tab.Header = L.T(key));
        // The page borrows the right gutter so the scrollbar never touches the cards.
        tab.Content = new ScrollViewer
        {
            Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 0, -16, 0),
        };
        tabs.Items.Add(tab);
    }

    private static StackPanel Page(params UIElement[] parts)
    {
        var page = new StackPanel { Margin = new Thickness(0, 0, 16, 4) };
        foreach (var part in parts) page.Children.Add(part);
        return page;
    }

    private static TextBlock LabelText() => new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };

    private static TextBlock CaptionText() => new()
        { FontSize = 12, Foreground = StatusStyles.Secondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };

    private static TextBlock ValueText(string text = "") => new() { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

    private TextBlock Heading(string key) =>
        Localized(new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) }, key);

    private TextBlock Label(string key) => Localized(LabelText(), key);

    private TextBlock Caption(string key) => Localized(CaptionText(), key);

    private TextBlock Localized(TextBlock text, string key)
    {
        _localize.Add(() => text.Text = L.T(key));
        return text;
    }

    /// <summary>"Name: value   |   Name: value" with the values in bold.</summary>
    private static void Facts(TextBlock text, params (string Name, string Value)[] facts)
    {
        text.Inlines.Clear();
        foreach (var (name, value) in facts)
        {
            if (text.Inlines.Count > 0) text.Inlines.Add(new Run("   |   ") { Foreground = StatusStyles.NeutralDot });
            text.Inlines.Add(new Run(name + ": "));
            text.Inlines.Add(new Run(value) { FontWeight = FontWeights.SemiBold });
        }
    }

    /// <summary>Label and caption on the left, control on the right.</summary>
    private static Grid Row(TextBlock label, TextBlock? caption, FrameworkElement? control, TextBlock? error = null)
    {
        var row = new Grid { Margin = new Thickness(14, 7, 14, 7), MinHeight = 28 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        text.Children.Add(label);
        if (caption != null) text.Children.Add(caption);
        if (error != null) text.Children.Add(error);
        row.Children.Add(text);
        if (control == null) return row;
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    /// <summary>
    /// A row the user can change: its error shows below the caption, and the input takes the label as its accessible
    /// name. <paramref name="holder"/> is the element to place when the input sits inside another one.
    /// </summary>
    private Grid Setting(string labelKey, TextBlock? caption, FrameworkElement input, FrameworkElement? holder = null)
    {
        var error = new TextBlock
        {
            FontSize = 12, Foreground = StatusStyles.Error, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed,
        };
        input.Tag = error;
        _localize.Add(() => AutomationProperties.SetName(input, L.T(labelKey)));
        return Row(Label(labelKey), caption, holder ?? input, error);
    }

    private static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0)
                stack.Children.Add(new Border { Height = 1, Background = StatusStyles.Line, Margin = new Thickness(14, 0, 14, 0) });
            stack.Children.Add(row);
        }
        return new Border
        {
            Background = StatusStyles.Surface, BorderBrush = StatusStyles.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 16), Child = stack,
        };
    }

    private void AddItems(ComboBox choice, params string[] keys)
    {
        foreach (var key in keys)
        {
            var item = new ComboBoxItem();
            _localize.Add(() => item.Content = L.T(key));
            choice.Items.Add(item);
        }
    }

    private Button CopyButton(Func<string> value, string nameKey)
    {
        var button = new Button { MinWidth = 72 };
        void Caption() => button.Content = L.T("failure.copy");
        _localize.Add(() =>
        {
            Caption();
            AutomationProperties.SetName(button, L.T("failure.copy") + ": " + L.T(nameKey));
        });
        var back = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        back.Tick += (_, _) => { back.Stop(); Caption(); };
        _copied.Add(back);
        button.Click += (_, _) =>
        {
            try { Clipboard.SetText(value()); } catch { return; }   // another program can hold the clipboard
            button.Content = L.T("settings.footer.copied");
            back.Stop();
            back.Start();
        };
        return button;
    }

    private Button Link(string key, string url)
    {
        var link = new Button { Style = (Style)FindResource("Link"), Margin = new Thickness(12, 0, 0, 0) };
        _localize.Add(() => link.Content = L.T(key) + " ↗");
        link.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } };
        return link;
    }
}
#endif
