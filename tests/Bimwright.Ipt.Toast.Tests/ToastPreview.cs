using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Views.Toast;

/// <summary>
/// Interactive production-window preview with simulated results, never Inventor tool calls: the optical glass
/// card, Light/Dark theme, 50-100 % glass opacity, drag (on by default, across monitors), report rows, Pause for
/// today and the footer Settings gear.
/// </summary>
internal sealed class ToastPreview : Window
{
    private readonly ActivityAggregator _activity = new ActivityAggregator(() => 60);
    private readonly McpToastManager _manager;
    private readonly DispatcherTimer _sequence = new DispatcherTimer();
    private readonly DispatcherTimer _start = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
    private readonly TextBlock _state = new TextBlock { Margin = new Thickness(0, 10, 0, 10), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _log = new ListBox { Height = 220 };
    private ToastPositionOptions _position = new ToastPositionOptions();
    private string _toastTheme = PreferenceValues.DefaultToastTheme;
    private int _glassOpacity = PreferenceValues.DefaultToastOpacityPercent;
    private bool _paused;
    private int _reportSeq;
    private int _index;
    private int _captureIndex;
    private int _identityIndex;
    // Several hosts, to check that their cards are told apart at a glance; null is a card without an instance.
    private readonly string[] _identities =
    {
        "Inventor 2027 · Claude",
        "AutoCAD 2024 · Codex",
        "Navisworks 2025 · Claude",
        "Revit 2026 · Antigravity",
        null
    };
    private readonly (string Name, bool Capture)[] _commands =
    {
        ("Get Document Info", false), ("List Features", false), ("List Bodies", false),
        ("Get Parameter", false), ("Capture View", true), ("Set Parameter", false),
        ("Extrude", false), ("Fillet", false), ("Capture View", true), ("List Parameters", false)
    };

    internal static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new ToastPreview());
    }

    private ToastPreview()
    {
        _manager = new McpToastManager(Dispatcher, _activity,
            onOpenReport: id => Log("Report row click → open report " + id + " (preview only)."),
            instanceIdentity: () => _identities[_identityIndex],
            motionEnabled: () => true,
            positionOptions: () => _position,
            positionChanged: saved =>
            {
                _position = saved;
                Log(saved.HasOffset ? $"Drag saved → offset ({saved.OffsetX:0.#}, {saved.OffsetY:0.#}) DIP" : "Position offset cleared.");
            },
            isPaused: () => _paused,
            setPaused: next => { _paused = next; Log("Pause for today → " + (_paused ? "paused" : "active")); return _paused; },
            glassOpacity: () => _glassOpacity,
            darkTheme: () => PreferenceValues.ResolveToastDark(_toastTheme),
            onOpenSettings: () => { Activate(); Log("Footer Settings gear → would open Status (preview only)."); });
        Title = "IPT-MCP — production toast preview (simulated results)";
        Width = 640; Height = 600; Left = 450; Top = 130;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = McpToastTheme.UiFont;
        FontSize = 13;
        Background = McpToastTheme.Background;
        var panel = new StackPanel { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = "Production toast · rolling counters", FontSize = 21, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Real window + manager + aggregator, simulated results. No Inventor/API calls.\nMotion is forced on here, whatever Windows' animation setting says. Title: instance identity. Hover expands the card; leaving collapses it. Drag the title row (on by default), also across monitors and while a burst runs. ×: dismiss only.",
            TextWrapping = TextWrapping.Wrap, Foreground = McpToastTheme.TextSecondary, Margin = new Thickness(0, 8, 0, 12)
        });
        var actions = new WrapPanel();
        AddButton(actions, "Replay 10", () => StartSequence(1100));
        AddButton(actions, "Burst 10", () => StartSequence(90));
        AddButton(actions, "+1 error", () => { StopSequence(); Deliver("Set Parameter", false, false); });
        AddButton(actions, "Status card", () =>
        {
            Reset();
            _activity.ShowStatus("Agent connected", "ipt-mcp is ready (simulated)", 60);
            _manager.Render();
        });
        AddButton(actions, "Instance", () =>
        {
            _identityIndex = (_identityIndex + 1) % _identities.Length;
            var label = _identities[_identityIndex] ?? "(none)";
            Log("Instance identity → " + label);
            _activity.ShowStatus("Identity preview", label, 60);
            _manager.Render();
        });
        AddButton(actions, "+1 report", () =>
        {
            StopSequence();
            var id = "preview-report-" + (++_reportSeq);
            _activity.RecordResult("Task completed", "Simulated agent report " + _reportSeq, true, null, true, reportId: id);
            _manager.Render();
            Log("MOCK report → " + id);
        });
        AddButton(actions, "Reset", Reset);
        panel.Children.Add(actions);

        var appearance = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        appearance.Children.Add(new TextBlock { Text = "Theme:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 8) });
        var theme = new ComboBox { Width = 90, Margin = new Thickness(0, 0, 16, 8) };
        theme.Items.Add("Light");
        theme.Items.Add("Dark");
        theme.SelectedIndex = 0;
        theme.SelectionChanged += (_, __) =>
        {
            _toastTheme = theme.SelectedIndex == 1 ? PreferenceValues.ToastThemeDark : PreferenceValues.ToastThemeLight;
            _manager.ApplyDarkTheme();
            Log("Theme → " + _toastTheme);
        };
        appearance.Children.Add(theme);
        appearance.Children.Add(new TextBlock { Text = "Glass opacity:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 8) });
        var opacityValue = new TextBlock { Text = _glassOpacity + "%", Width = 40, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 8) };
        var opacity = new Slider
        {
            Minimum = PreferenceValues.MinToastOpacityPercent, Maximum = PreferenceValues.MaxToastOpacityPercent,
            TickFrequency = PreferenceValues.ToastOpacityStepPercent, IsSnapToTickEnabled = true, Width = 140,
            Value = _glassOpacity, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8)
        };
        opacity.ValueChanged += (_, __) =>
        {
            _glassOpacity = PreferenceValues.ToastOpacityPercent((int)Math.Round(opacity.Value));
            opacityValue.Text = _glassOpacity + "%";
            _manager.ApplyGlassOpacity();
        };
        appearance.Children.Add(opacity);
        appearance.Children.Add(opacityValue);
        panel.Children.Add(appearance);
        panel.Children.Add(_state);
        panel.Children.Add(_log);
        panel.Children.Add(new TextBlock
        {
            Text = "10 Success · 0 Failed · 2 Capture after replay (captures also count as success). The two captures differ in shape (wide, then tall) to show centring and the cross-fade.\nIdle timeout: 60 s; hover pauses it. Closing this preview closes the toast too.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = McpToastTheme.TextSecondary, Margin = new Thickness(0, 12, 0, 0)
        });
        Content = panel;
        _sequence.Tick += (_, __) =>
        {
            var command = _commands[_index++];
            Deliver(command.Name, true, command.Capture);
            if (_index == _commands.Length) _sequence.Stop();
        };
        _start.Tick += (_, __) => { _start.Stop(); StartSequence(1100); };
        Loaded += (_, __) =>
        {
            _activity.ShowStatus("Toast preview", "10 simulated results start in 3 seconds.", 60);
            _manager.Render(); _start.Start();
        };
        Closed += (_, __) => { StopSequence(); _manager.DismissAllImmediate(); };
    }

    private static void AddButton(Panel panel, string title, Action action)
    {
        var button = new Button { Content = title, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 8, 8) };
        button.Click += (_, __) => action();
        panel.Children.Add(button);
    }

    private void StartSequence(int interval)
    {
        Reset();
        _sequence.Interval = TimeSpan.FromMilliseconds(interval);
        _sequence.Start();
    }

    private void StopSequence() { _sequence.Stop(); _start.Stop(); }

    private void Reset()
    {
        StopSequence();
        _manager.DismissAllImmediate();
        _activity.Reset();
        _index = 0;
        _captureIndex = 0;
        _log.Items.Clear();
        _state.Text = "Ready";
    }

    private void Deliver(string name, bool success, bool capture)
    {
        _activity.RecordResult(name, success ? "Simulated success" : "Parameter is read-only (simulated)",
            success, capture ? PreviewPng(_captureIndex++ % 2) : null, true);
        _manager.Render();
        Log($"MOCK {name} → {(success ? "SUCCESS" : "ERROR")}{(capture ? " + CAPTURE" : "")}");
        _state.Text = $"Latest: {name} · replay {_index}/10";
    }

    /// <summary>A real PNG under %TEMP% so the capture rows in the replay exercise the
    /// thumbnail row end to end (the path allowlist covers temp and captures dirs).</summary>
    private static string PreviewPng(int variant)
    {
        var wide = variant == 0;
        var path = Path.Combine(Path.GetTempPath(), wide ? "iptmcp-toast-preview-wide.png" : "iptmcp-toast-preview-tall.png");
        if (File.Exists(path))
            return path;

        var width = wide ? 500 : 260;
        var height = wide ? 240 : 380;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(wide ? Color.FromRgb(0x20, 0x4A, 0x87) : Color.FromRgb(0x87, 0x4A, 0x20)),
                null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50)), null, new Rect(30, height - 100, 200, 70));
            dc.DrawText(new FormattedText(wide ? "captured view (wide)" : "captured view (tall)", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 22, System.Windows.Media.Brushes.White, 1.25),
                new Point(30, 40));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
            encoder.Save(stream);
        return path;
    }

    private void Log(string message)
    {
        var line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
        _log.Items.Add(line);
        _log.ScrollIntoView(line);
        Console.WriteLine(line);
    }
}
