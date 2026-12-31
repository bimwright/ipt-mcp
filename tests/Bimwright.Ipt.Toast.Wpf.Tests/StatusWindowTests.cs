using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Bimwright.Ipt.Shared.Views;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

public sealed class StatusWindowTests
{
    internal static T Field<T>(StatusWindow window, string name) =>
        (T)typeof(StatusWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    internal static StatusWindow Show(FakeStatusRuntime runtime)
    {
        var window = new StatusWindow(runtime)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false,
        };
        window.Show();
        return window;
    }

    /// <summary>The visible error of a setting's row; empty when there is none.</summary>
    internal static string Error(StatusWindow window, string field)
    {
        var error = (TextBlock)Field<FrameworkElement>(window, field).Tag;
        return error.Visibility == Visibility.Visible ? error.Text : "";
    }

    internal static string Text(StatusWindow window, string field)
    {
        var text = Field<TextBlock>(window, field);
        return text.Inlines.Count > 1 ? string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text)) : text.Text;
    }

    private static void Test(FakeStatusRuntime runtime, Action<StatusWindow> body) => Sta.Run(() =>
    {
        var window = Show(runtime);
        try { body(window); }
        finally { window.Close(); }
    });

    [Fact]
    public void General_shows_the_endpoint_the_gates_and_the_config_file()
    {
        var runtime = new FakeStatusRuntime();
        Test(runtime, window =>
        {
            Assert.Equal("Ready", Text(window, "_stateText"));
            Assert.Equal("None since Inventor started", Text(window, "_lastCall"));
            Assert.Equal("Target: inventor-2026-4242", Text(window, "_target"));
            Assert.Equal("Transport: Named Pipe   |   Pipe: BimwrightInventor-4242", Text(window, "_transport"));
            Assert.Equal(("On", "Off"), (Text(window, "_sendCode"), Text(window, "_readOnly")));
            Assert.Equal(runtime.State.ConfigPath, Text(window, "_configPath"));

            runtime.State = runtime.State with { ReadOnly = true };   // the lock refuses send_code as well
            window.Refresh();
            Assert.Equal(("Off", "On"), (Text(window, "_sendCode"), Text(window, "_readOnly")));
        });
    }

    [Fact]
    public void Changes_made_elsewhere_show_while_the_window_is_open()
    {
        var runtime = new FakeStatusRuntime();
        Test(runtime, window =>
        {
            runtime.State = runtime.State with
            {
                ListenerRunning = false, Transport = "tcp", Port = 50123, ToastsOn = false, ShowBranding = true, IdleSeconds = 60,
            };
            Assert.True(Sta.PumpUntil(() => Text(window, "_stateText") == "Listener stopped", 5000));
            Assert.Equal("Transport: TCP   |   Port: 50123", Text(window, "_transport"));
            Assert.False(Field<CheckBox>(window, "_toastsOn").IsChecked);
            Assert.True(Field<CheckBox>(window, "_branding").IsChecked);
            Assert.Equal(60, Field<ComboBox>(window, "_duration").SelectedItem);
        });
    }

    [Fact]
    public void Toast_and_branding_switches_apply_at_once_and_say_when_they_are_not_saved()
    {
        var runtime = new FakeStatusRuntime();
        Test(runtime, window =>
        {
            var on = Field<CheckBox>(window, "_toastsOn");
            var branding = Field<CheckBox>(window, "_branding");
            var pause = Field<CheckBox>(window, "_paused");
            branding.IsChecked = true;
            Assert.True(runtime.State.ShowBranding);

            on.IsChecked = false;
            Assert.False(runtime.State.ToastsOn);
            Assert.Equal("", Error(window, "_toastsOn"));
            Assert.False(pause.IsEnabled || branding.IsEnabled);   // nothing to pause or brand; the theme also serves Reports
            Assert.True(Field<ComboBox>(window, "_theme").IsEnabled);

            runtime.CanSave = false;
            on.IsChecked = true;
            Assert.True(runtime.State.ToastsOn);
            Assert.True(on.IsChecked);
            Assert.StartsWith("Preference could not be saved", Error(window, "_toastsOn"));
        });
    }

    [Fact]
    public void A_toast_switch_set_by_the_environment_is_explained()
    {
        var runtime = new FakeStatusRuntime();
        Test(runtime, window =>
        {
            var note = Field<TextBlock>(window, "_toastEnvironment");
            Assert.Equal(Visibility.Collapsed, note.Visibility);
            runtime.State = runtime.State with { ToastsSetByEnvironment = true };
            window.Refresh();
            Assert.Equal(Visibility.Visible, note.Visibility);
            Assert.StartsWith(ToastConfigStore.EnableEnv + " is set", note.Text);
        });
    }

    [Fact]
    public void Duration_offers_the_family_choices_reverts_a_failed_save_and_survives_reopening() => Sta.Run(() =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "ipt-status-idle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            Assert.True(ToastConfigStore.SaveIdleSeconds(path, 30));
            using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { }, ToastConfigStore.LoadIdleSeconds(path));
            var runtime = new FakeStatusRuntime
            {
                ReadIdleSeconds = () => notifier.IdleSeconds,
                OnIdleSeconds = seconds =>
                {
                    if (!ToastConfigStore.SaveIdleSeconds(path, seconds)) return false;
                    notifier.SetIdleSeconds(seconds);
                    return true;
                },
            };
            var window = Show(runtime);
            var duration = Field<ComboBox>(window, "_duration");
            Assert.Equal(new[] { 10, 20, 30, 60 }, duration.Items.Cast<int>());
            Assert.Equal(30, duration.SelectedItem);

            File.WriteAllText(path, "{ invalid JSON");
            duration.SelectedItem = 60;
            Assert.Equal(30, notifier.IdleSeconds);
            Assert.Equal(30, duration.SelectedItem);
            Assert.Equal("This could not be saved. The previous setting is still in use.", Error(window, "_duration"));
            Assert.Equal("{ invalid JSON", File.ReadAllText(path));

            File.WriteAllText(path, "{}");
            duration.SelectedItem = 60;
            Assert.Equal((60, 60), (notifier.IdleSeconds, ToastConfigStore.LoadIdleSeconds(path)));
            Assert.Equal("", Error(window, "_duration"));
            window.Close();

            var reopened = Show(runtime);
            Assert.Equal(60, Field<ComboBox>(reopened, "_duration").SelectedItem);
            reopened.Close();
        }
        finally { Directory.Delete(directory, true); }
    });

    [Fact]
    public void Corner_drag_and_reset_apply_from_the_position_of_the_moment_and_show_a_save_failure()
    {
        var runtime = new FakeStatusRuntime();
        runtime.State = runtime.State with { Position = new ToastPositionOptions(false, false, false, 25, 40) };
        Test(runtime, window =>
        {
            var reset = Field<Button>(window, "_resetPosition");
            Assert.True(reset.IsEnabled);
            Click(reset);
            Assert.False(runtime.State.Position.HasOffset);
            Assert.False(reset.IsEnabled);

            Field<ComboBox>(window, "_horizontal").SelectedIndex = 1;
            Field<ComboBox>(window, "_vertical").SelectedIndex = 1;
            Assert.True(runtime.State.Position.Right && runtime.State.Position.Bottom);

            // The card is dragged while the window is open: turning dragging on keeps that place.
            runtime.State = runtime.State with { Position = runtime.State.Position.WithOffset(7, 9) };
            Field<CheckBox>(window, "_drag").IsChecked = true;
            Assert.True(runtime.State.Position.DragEnabled);
            Assert.Equal((7d, 9d), (runtime.State.Position.OffsetX, runtime.State.Position.OffsetY));

            runtime.CanSave = false;
            Assert.True(reset.IsEnabled);
            Click(reset);
            Assert.False(runtime.State.Position.HasOffset);
            Assert.StartsWith("Preference could not be saved", Error(window, "_resetPosition"));
            Field<ComboBox>(window, "_horizontal").SelectedIndex = 0;
            Assert.StartsWith("Preference could not be saved", Error(window, "_horizontal"));

            // The four rows save one value, so a later success on any of them settles every error.
            runtime.CanSave = true;
            Field<ComboBox>(window, "_vertical").SelectedIndex = 0;
            foreach (var row in new[] { "_horizontal", "_vertical", "_drag", "_resetPosition" }) Assert.Equal("", Error(window, row));
        });
    }

    // FC-TST-04
    [Fact]
    public void Pause_persists_follows_a_change_from_another_thread_and_reverts_when_it_is_not_saved() => Sta.Run(() =>
    {
        var savedNow = ToastSnooze.Now;
        var directory = Path.Combine(Path.GetTempPath(), "ipt-status-pause-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "iptmcp.config.json");
        try
        {
            ToastSnooze.Now = () => new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Local);
            var runtime = new FakeStatusRuntime
            {
                ReadPaused = () => ToastSnooze.IsActive(path),
                OnPaused = paused => paused ? ToastSnooze.PauseForToday(path) : ToastSnooze.Resume(path),
            };
            var window = Show(runtime);
            var pause = Field<CheckBox>(window, "_paused");
            Assert.True(pause.IsEnabled);
            Assert.False(pause.IsChecked);
            pause.IsChecked = true;
            Assert.True(ToastSnooze.IsActive(path));
            Assert.Equal("", Error(window, "_paused"));

            pause.IsChecked = false;
            Assert.False(ToastSnooze.IsActive(path));
            pause.IsChecked = true;

            // The toast card resumes on its own thread; the window follows at once, not with its next refresh.
            Field<System.Windows.Threading.DispatcherTimer>(window, "_refresh").Stop();
            var resume = new Thread(() => ToastSnooze.Resume(path));
            resume.Start();
            Assert.True(resume.Join(5000));
            Assert.True(Sta.PumpUntil(() => pause.IsChecked == false, 5000));
            Assert.False(ToastSnooze.IsActive(path));

            File.WriteAllText(path, "not json");
            pause.IsChecked = true;
            Assert.False(pause.IsChecked);
            Assert.StartsWith("This could not be saved", Error(window, "_paused"));
            window.Close();
        }
        finally
        {
            ToastSnooze.Now = savedNow;
            Directory.Delete(directory, true);
        }
    });

    // rvt-mcp #129 parity: the theme saves on change; the opacity previews while it moves and saves once released.
    // Q11-Toast: the theme list is Light (default) and Dark only; a legacy "auto" shows as Light.
    [Fact]
    public void Appearance_saves_the_theme_on_change_and_the_opacity_once_released()
    {
        var runtime = new FakeStatusRuntime();
        runtime.State = runtime.State with { Theme = "auto" };
        Test(runtime, window =>
        {
            var theme = Field<ComboBox>(window, "_theme");
            var slider = Field<Slider>(window, "_opacity");
            Assert.Equal(new object[] { "Light", "Dark" }, theme.Items.Cast<ComboBoxItem>().Select(item => item.Content));
            Assert.Equal(0, theme.SelectedIndex);
            Assert.Equal((50d, 100d, 80d), (slider.Minimum, slider.Maximum, slider.Value));

            theme.SelectedIndex = 1;
            Assert.Equal("dark", runtime.State.Theme);
            theme.SelectedIndex = 0;
            Assert.Equal("light", runtime.State.Theme);

            slider.Value = 86;
            slider.Value = 92;
            runtime.State = runtime.State with { Opacity = 70 };
            window.Refresh();                                 // the timer must not move the slider during a drag
            Assert.Equal(92, slider.Value);
            Assert.Equal(new[] { 86, 92 }, runtime.Previews);
            Assert.Empty(runtime.SavedOpacity);
            Assert.Equal("92%", Text(window, "_opacityValue"));
            window.Close();                                   // closing commits the last value once
            Assert.Equal(new[] { 92 }, runtime.SavedOpacity);
        });
    }

    [Fact]
    public void A_change_made_elsewhere_is_shown_and_never_written_back()
    {
        var runtime = new FakeStatusRuntime();
        Test(runtime, window =>
        {
            runtime.State = runtime.State with
            {
                Language = "es", ToastsOn = false, Paused = true, ShowBranding = true, Theme = "dark", Opacity = 60, IdleSeconds = 60,
                Position = new ToastPositionOptions(true, true, false, 3, 4),
            };
            window.Refresh();
            Assert.Equal((2, 1, 1, 1), (Field<ComboBox>(window, "_language").SelectedIndex, Field<ComboBox>(window, "_theme").SelectedIndex,
                Field<ComboBox>(window, "_horizontal").SelectedIndex, Field<ComboBox>(window, "_vertical").SelectedIndex));
            Assert.Equal(60, Field<Slider>(window, "_opacity").Value);
        });
        Assert.Empty(runtime.Calls);
    }

    [Fact]
    public void Escape_closes_an_open_drop_down_first_and_then_the_window()
    {
        Test(new FakeStatusRuntime(), window =>
        {
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.ShowToastTab();
            window.UpdateLayout();
            var theme = Field<ComboBox>(window, "_theme");
            void Escape() => theme.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.Escape)
                { RoutedEvent = UIElement.KeyDownEvent });
            Assert.True(Sta.PumpUntil(() => theme.IsLoaded, 5000));   // WPF opens no drop-down before that
            theme.IsDropDownOpen = true;
            Assert.True(theme.IsDropDownOpen);
            Escape();
            Assert.False(theme.IsDropDownOpen);
            Assert.False(closed);
            Escape();
            Assert.True(closed);
        });
    }

    [Fact]
    public void Scrolling_the_page_over_a_closed_drop_down_does_not_change_it()
    {
        var runtime = new FakeStatusRuntime();
        Test(runtime, window =>
        {
            window.ShowToastTab();
            window.UpdateLayout();
            var duration = Field<ComboBox>(window, "_duration");
            var bubbled = 0;
            window.MouseWheel += (_, _) => bubbled++;
            window.AddHandler(UIElement.MouseWheelEvent, new MouseWheelEventHandler((_, _) => bubbled++), handledEventsToo: true);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            duration.RaiseEvent(wheel);
            Assert.True(wheel.Handled);
            Assert.True(bubbled > 0);
            Assert.Equal(20, runtime.State.IdleSeconds);
        });
    }

    [Fact]
    public void The_host_keeps_one_window_opens_it_on_the_toast_tab_when_asked_and_closes_it_on_shutdown()
    {
        Sta.EnsureUiLoaded();
        var host = new HistoryHost();
        var runtime = new FakeStatusRuntime();
        var windows = new List<StatusWindow>();
        var closed = new ManualResetEventSlim();
        Window Create()
        {
            var window = new StatusWindow(runtime)
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            window.Closed += (_, _) => closed.Set();
            windows.Add(window);
            return window;
        }
        try
        {
            using var done = new ManualResetEventSlim();
            host.ShowOrFocus("status", Create, null);
            host.ShowOrFocus("status", Create, window => ((StatusWindow)window).ShowToastTab());
            var toastTab = false;
            host.Post(() => { toastTab = Field<TabItem>(windows[0], "_toast").IsSelected; done.Set(); });
            Assert.True(done.Wait(10000));
            Assert.Single(windows);
            Assert.True(toastTab);
        }
        finally { host.Shutdown(); }
        Assert.True(closed.IsSet);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
}
