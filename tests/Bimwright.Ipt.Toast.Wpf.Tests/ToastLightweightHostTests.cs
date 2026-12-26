using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Views.Toast;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>
/// The lightweight card behind the real Inventor-side notifier, host and dedicated toast thread: which renders are
/// coalesced, how the card follows the Inventor window and its work area, what a display change may touch, and what
/// is left behind when the thread ends.
/// </summary>
public sealed class ToastLightweightHostTests
{
    [Fact]
    public void LW08_Fifty_results_through_the_notifier_are_coalesced_and_keep_the_final_state()
        => WithFrame(frame =>
        {
            using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { });
            notifier.UpdateSnapshot(Snapshot(frame));
            Assert.True(notifier.Notify(Result("first_tool", true)));
            var toast = new Toast(Field<ToastHost>(notifier, "_host"));
            Assert.True(Wait(() => toast.HasWindow));

            var repaints = 0;
            EventHandler onText = (_, _) => repaints++;
            var text = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            var title = toast.Do(() => Field<TextBlock>(toast.Window!, "_toolText"));
            toast.Do(() => text.AddValueChanged(title, onText));
            var clock = Stopwatch.StartNew();
            for (var i = 1; i <= 50; i++)
            {
                Assert.True(notifier.Notify(Result("burst_tool_" + i, i % 10 != 0)));
                toast.Drain(); // every posted render has run, so only the burst timer can merge two results
            }
            Assert.True(Wait(() => toast.Do(() => title.Text) == "Burst Tool 50"));
            var elapsed = clock.ElapsedMilliseconds;
            toast.Do(() => text.RemoveValueChanged(title, onText));

            Assert.InRange(repaints, 1, 2 + (int)(elapsed / 45));
            Assert.Equal(46, toast.Do(() => Field<RollingToastNumber>(toast.Window!, "_successCount").Value));
            Assert.Equal(5, toast.Do(() => Field<RollingToastNumber>(toast.Window!, "_failedCount").Value));
            Assert.Equal(51, toast.Do(() => Field<ToastCardViewModel>(toast.Window!, "_card").RecentEntries.Count));
        });

    [Fact]
    public void BW_TOAST_006_Compact_300_card_shows_only_app_and_tool_at_rest_and_named_counts_without_dots_when_open()
        => Sta.Run(() =>
        {
            const string identity = "Inventor 2027 \u00B7 Antigravity", tool = "Set Sheet Fabrication Thickness", closeGlyph = "\uE711";
            const double fullSize = 11.5;
            var snapshot = new ActivitySnapshot(1, false, 128, 12, 24, tool, "Done", true, true, reports: 13);
            var window = new McpToastWindow(snapshot, null, null, null, null, null, motionEnabled: () => false, instanceIdentity: identity);
            try
            {
                window.SetPosition(50, 50);
                window.Show();
                window.PlayEnterAnimation();
                window.UpdateLayout();

                var root = Field<Border>(window, "_root");
                Assert.InRange(root.ActualWidth, 299.9, 300.1);
                var shown = VisibleTexts(window);
                Assert.Equal(new[] { closeGlyph, identity, tool }.OrderBy(t => t, StringComparer.Ordinal), shown);
                AssertTextFits(Field<TextBlock>(window, "_titleText"), identity);
                AssertTextFits(Field<TextBlock>(window, "_toolText"), tool);

                Invoke(window, "BeginDetailsReveal");
                window.UpdateLayout();
                shown = VisibleTexts(window);
                foreach (var word in new[] { "success", "failed", "capture", "report" }.Select(k => L.T("toast.activity." + k)))
                    Assert.Contains(word, shown);
                foreach (var (field, expected) in new[] { ("_successCount", 128), ("_failedCount", 12), ("_captureCount", 24), ("_reportCount", 13) })
                {
                    var number = Field<RollingToastNumber>(window, field);
                    Assert.True(number.IsVisible);
                    Assert.Equal(expected, number.Value);
                }
                // CP-07: activity card tool name must have no tooltip over the open counters.
                Assert.Null(Field<TextBlock>(window, "_toolText").ToolTip);
                var dock = Field<Border>(window, "_counterDock");
                var size = fullSize * dock.TransformToAncestor(window).TransformBounds(new Rect(0, 0, 100, 10)).Width / 100;
                Assert.True(size >= 10, $"Counters shrank to {size:0.0} DIP; expected >= 10.");
                Assert.DoesNotContain(TreeChildren<Border>(dock), b => b.Width == 6 && b.Height == 6);
            }
            finally { window.CloseImmediate(); }

            // CP-06 & CP-07: ready status card fits at 300 DIP and keeps its tooltip.
            var ready = new McpToastWindow(
                new ActivitySnapshot(2, true, 0, 0, 0, L.T("toast.connected.summary"), "Inventor 2027", true, false),
                null, null, null, null, null, motionEnabled: () => false);
            try
            {
                ready.SetPosition(50, 50);
                ready.Show();
                ready.UpdateLayout();
                Assert.InRange(Field<Border>(ready, "_root").ActualWidth, 299.9, 300.1);
                AssertTextFits(Field<TextBlock>(ready, "_toolText"), L.T("toast.connected.summary"));
                AssertTextFits(Field<TextBlock>(ready, "_bodyText"), "Inventor 2027");
                Assert.NotNull(Field<TextBlock>(ready, "_toolText").ToolTip);
            }
            finally { ready.CloseImmediate(); }

            static IEnumerable<T> TreeChildren<T>(DependencyObject node) where T : DependencyObject
            {
                var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);
                for (var i = 0; i < count; i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(node, i);
                    if (child is T typed) yield return typed;
                    foreach (var nested in TreeChildren<T>(child)) yield return nested;
                }
            }
            static string PlainText(TextBlock tb) =>
                tb.Inlines.Count == 0 ? tb.Text : string.Concat(tb.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
            static List<string> VisibleTexts(McpToastWindow w) => TreeChildren<TextBlock>(w)
                .Where(t => t.IsVisible && t.ActualWidth > 0)
                .Select(PlainText).Where(t => !string.IsNullOrWhiteSpace(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();
            static void AssertTextFits(TextBlock line, string text)
            {
                var full = new TextBlock { FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight, Text = text };
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var room = ((FrameworkElement)line.Parent).ActualWidth - line.Margin.Left - line.Margin.Right;
                Assert.True(full.DesiredSize.Width <= room + 0.5,
                    $"Card cuts '{text}': needs {full.DesiredSize.Width:0.#} DIP, has {room:0.#} DIP.");
            }
        });

    /// <summary>
    /// BW-TOAST-005 §5.4 (OT-01, OT-02): while Inventor's host STA thread handles zero Win32 messages (natively
    /// blocked via WaitForSingleObject), the card still draws on its own unowned STA thread, answers WM_NULL, opens
    /// a new card after dismiss, and closes on time at the end of its idle interval.
    /// </summary>
    [Fact]
    public void OT01_OT02_Card_updates_opens_and_closes_on_time_while_host_thread_is_natively_blocked()
        => WithFrame(frame =>
        {
            var frameHandle = new WindowInteropHelper(frame).Handle;
            var hostThread = GetCurrentThreadId();
            using var notifier = new ToastNotifier(true, "Inventor 2027", _ => { });
            SetField(notifier, "_idleSeconds", 1);
            notifier.UpdateSnapshot(Snapshot(frame));

            BlockHostDuring(() =>
            {
                Assert.True(notifier.Notify(Result("extrude", true)));
                var toast = new Toast(Field<ToastHost>(notifier, "_host"));
                Assert.True(Wait(() => toast.HasWindow && toast.Do(() => Field<TextBlock>(toast.Window!, "_toolText").Text) == "Extrude"),
                    "The card did not open while the host STA thread was natively blocked.");

                var first = toast.Do(() => new WindowInteropHelper(toast.Window!).Handle);
                Assert.NotEqual(hostThread, GetWindowThreadProcessId(first, IntPtr.Zero));
                Assert.NotEqual(frameHandle, GetAncestor(first, RootOwner));

                Assert.True(notifier.Notify(Result("fillet", true)));
                Assert.True(Wait(() => toast.Do(() => Field<TextBlock>(toast.Window!, "_toolText").Text) == "Fillet"),
                    "The card did not update in place while the host STA thread was blocked.");
                Assert.Equal(first, toast.Do(() => new WindowInteropHelper(toast.Window!).Handle));
                Assert.NotEqual(IntPtr.Zero, SendMessageTimeout(first, 0, IntPtr.Zero, IntPtr.Zero, 2, 1000, out _));

                toast.Do(() => Field<McpToastManager>(Field<ToastHost>(notifier, "_host"), "_manager")!.DismissAllImmediate());
                Assert.True(notifier.Notify(Result("chamfer", true)));
                Assert.True(Wait(() => toast.HasWindow && toast.Do(() => Field<TextBlock>(toast.Window!, "_toolText").Text) == "Chamfer"),
                    "A new card did not open after dismiss while the host STA thread was blocked.");
                var second = toast.Do(() => new WindowInteropHelper(toast.Window!).Handle);
                Assert.NotEqual(first, second);
                Assert.True(IsWindowVisible(second));

                Assert.True(Wait(() => !toast.HasWindow),
                    "The card did not close on time at the end of its idle interval while the host STA thread was blocked.");
            });
        });

    [Fact]
    public void LW08_Reset_toggle_and_preview_draw_at_once_while_a_burst_waits()
        => WithFrame(frame =>
        {
            using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { });
            notifier.UpdateSnapshot(Snapshot(frame));
            Assert.True(notifier.Notify(Result("first_tool", true)));
            var toast = new Toast(Field<ToastHost>(notifier, "_host"));
            Assert.True(Wait(() => toast.HasWindow));

            toast.HoldBursts();
            Assert.True(notifier.Notify(Result("second_tool", true)));
            toast.Drain();
            Assert.True(toast.HasPendingRender);
            Assert.Equal("First Tool", toast.Do(() => Field<TextBlock>(toast.Window!, "_toolText").Text));

            // The waiting burst owns the aggregator's render claim; turning toasts off must not wait for it.
            notifier.Enabled = false;
            toast.Drain();
            Assert.False(toast.HasWindow);
            Assert.False(toast.HasPendingRender);

            toast.HoldBursts();
            notifier.NotifyToggle(persisted: true);
            toast.Drain();
            Assert.True(toast.HasWindow);
            Assert.True(toast.Do(() => Field<ToastCardViewModel>(toast.Window!, "_card").IsStatus));

            toast.HoldBursts();
            notifier.SetGlassOpacity(60, showPreview: true);
            toast.Drain();
            Assert.Equal("60%", toast.Do(() => Field<ToastCardViewModel>(toast.Window!, "_card").Body));
        });

    [Fact]
    public void LW08_Connection_and_toggle_cards_replace_an_open_status_card_at_once()
        => WithFrame(frame =>
        {
            using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { });
            notifier.UpdateSnapshot(Snapshot(frame));
            Assert.True(notifier.NotifyConnection("TCP:1111"));
            var toast = new Toast(Field<ToastHost>(notifier, "_host"));
            toast.Drain();
            Assert.EndsWith("TCP:1111", toast.Do(() => toast.Card.Body));

            // With no card open every render is immediate, so only an open one shows which way was taken.
            toast.HoldBursts();
            Assert.True(notifier.NotifyConnection("TCP:2222"));
            toast.Drain();
            Assert.EndsWith("TCP:2222", toast.Do(() => toast.Card.Body));

            toast.HoldBursts();
            notifier.NotifyToggle(persisted: true);
            toast.Drain();
            Assert.Equal(L.T("toast.status.enabled"), toast.Do(() => toast.Card.Title));
        });

    [Fact]
    public void LW08_Trailing_render_of_a_burst_respects_a_dialog_and_keeps_the_owner_tracker_running()
        => WithFrame(frame =>
        {
            var usable = true;
            var activity = new ActivityAggregator();
            var host = new ToastHost(Snapshot(frame), activity, "ipt-mcp 2027", _ => { },
                usable: _ => Volatile.Read(ref usable), motion: () => false);
            try
            {
                if (activity.RecordResult("First", "Done", true, null, true)) host.RequestResultRender();
                var toast = new Toast(host);
                Assert.True(Wait(() => toast.HasWindow));

                // A new card waits for the burst timer while the dismissed one finishes closing.
                toast.HoldBursts();
                var first = toast.Window!;
                Assert.True(activity.Dismiss(first.CardId));
                activity.RecordResult("Second", "Done", true, null, true);
                host.RequestResultRender();
                toast.Drain();
                Assert.True(toast.HasPendingRender);
                toast.Do(first.BeginClose);
                Assert.True(Wait(() => !toast.HasWindow));

                var track = Field<DispatcherTimer>(host, "_track");
                var ticks = 0;
                toast.Do(() => track.Tick += (_, _) => Interlocked.Increment(ref ticks));
                Assert.True(Wait(() => Volatile.Read(ref ticks) >= 2), "the owner tracker stopped while a burst was waiting");

                // Inventor opened a dialog meanwhile: the trailing render parks the card instead of covering it.
                Volatile.Write(ref usable, false);
                toast.Do(() =>
                {
                    Invoke(toast.Manager, "OnBurstTimerTick", null, EventArgs.Empty);
                    Assert.False(toast.Manager.HasWindow);
                });
                Assert.True(activity.HasUnrenderedResults);

                // Only the tracker can bring a parked card back; no further result arrives.
                Volatile.Write(ref usable, true);
                Assert.True(Wait(() => toast.HasWindow));
                Assert.Equal("Second", toast.Do(() => Field<TextBlock>(toast.Window!, "_toolText").Text));
            }
            finally { host.Shutdown(); }
        });

    [Fact]
    public void LW08_Nothing_is_drawn_after_shutdown_with_a_burst_waiting()
        => WithFrame(frame =>
        {
            var activity = new ActivityAggregator();
            var host = new ToastHost(Snapshot(frame), activity, "ipt-mcp 2027", _ => { }, usable: _ => true, motion: () => false);
            try
            {
                if (activity.RecordResult("First", "Done", true, null, true)) host.RequestResultRender();
                var toast = new Toast(host);
                Assert.True(Wait(() => toast.HasWindow));
                toast.HoldBursts();
                if (activity.RecordResult("Second", "Done", true, null, true)) host.RequestResultRender();
                toast.Drain();
                Assert.True(toast.HasPendingRender);

                host.Shutdown();

                Assert.False(Field<Thread>(host, "_thread").IsAlive);
                Assert.False(toast.Manager.HasWindow);
                Assert.False(toast.Manager.HasPendingRender);
                Assert.False(Field<DispatcherTimer>(toast.Manager, "_burstTimer").IsEnabled);
            }
            finally { host.Shutdown(); }
        });

    [Fact]
    public void LW10_Display_change_from_another_thread_refreshes_the_cache_on_the_toast_thread()
        => WithFrame(frame =>
        {
            var activity = new ActivityAggregator();
            var host = new ToastHost(Snapshot(frame), activity, "ipt-mcp 2027", _ => { }, usable: _ => true, motion: () => false);
            try
            {
                if (activity.RecordResult("First", "Done", true, null, true)) host.RequestResultRender();
                var toast = new Toast(host);
                Assert.True(Wait(() => toast.HasWindow));
                var handler = Assert.Single(DisplayHandlers(), h => ReferenceEquals(h.Target, toast.Manager));

                // What the manager remembers from before a second monitor was unplugged. The Inventor monitor itself
                // has not changed, so nothing but the event can tell that this is out of date.
                var home = toast.Settle();
                var stale = toast.Do(() => ((IReadOnlyList<ToastBounds>)FieldValue(toast.Manager, "_cachedMonitorsPx")!)
                    .Concat(new[] { new ToastBounds(-9000, 0, 1000, 1000) }).ToArray());
                toast.Do(() =>
                {
                    SetField(toast.Manager, "_cachedMonitorsPx", stale);
                    SetField(toast.Manager, "_lastTargetLeftPx", home.Left + 300);
                    toast.Manager.Reposition();
                });
                Assert.Equal(home.Left + 300, toast.Rect().Left); // the remembered position is in use
                using var entered = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                toast.Dispatcher.BeginInvoke(new Action(() => { entered.Set(); release.Wait(5000); }));
                Assert.True(entered.Wait(5000));
                try
                {
                    // xUnit's thread is not the toast thread, which is how SystemEvents calls in.
                    var raise = Task.Run(() => handler.DynamicInvoke(null, EventArgs.Empty));
                    Assert.True(raise.Wait(2000), "a display change must not wait for the toast thread");
                    Assert.Same(stale, FieldValue(toast.Manager, "_cachedMonitorsPx"));
                }
                finally { release.Set(); }
                toast.Drain();
                toast.Do(toast.Manager.Reposition);
                Assert.Equal(home, toast.Rect());
                Assert.NotSame(stale, toast.Do(() => FieldValue(toast.Manager, "_cachedMonitorsPx")));

                host.Shutdown();
                Assert.DoesNotContain(DisplayHandlers(), h => ReferenceEquals(h.Target, toast.Manager));
                handler.DynamicInvoke(null, EventArgs.Empty); // an event already on its way when the thread ended
            }
            finally { host.Shutdown(); }
        });

    [Fact]
    public void LW10_Toast_thread_that_ends_without_shutdown_leaves_no_display_subscription()
        => Sta.Run(() =>
        {
            var before = ManagerSubscriptions();

            // The dispatcher stops on its own.
            var host = new ToastHost(InventorUiSnapshot.Empty, new ActivityAggregator(), "ipt-mcp 2027", _ => { });
            Assert.Equal(before + 1, ManagerSubscriptions());
            Field<Dispatcher>(host, "_dispatcher").BeginInvokeShutdown(DispatcherPriority.Send);
            Assert.True(Field<Thread>(host, "_thread").Join(5000));
            Assert.Equal(before, ManagerSubscriptions());

            // Startup runs past its 5 s limit while the subscription is blocked, and the thread finishes it later.
            // The constructor runs on an instance made beforehand, because a plain "new" that throws hides the thread.
#if NETFRAMEWORK
            var late = (ToastHost)FormatterServices.GetUninitializedObject(typeof(ToastHost));
#else
            var late = (ToastHost)RuntimeHelpers.GetUninitializedObject(typeof(ToastHost));
#endif
            var constructor = typeof(ToastHost).GetConstructors().Single();
            var arguments = constructor.GetParameters().Select(_ => Type.Missing).ToArray();
            arguments[0] = InventorUiSnapshot.Empty;
            arguments[1] = new ActivityAggregator();
            arguments[2] = "ipt-mcp 2027";
            arguments[3] = (Action<string>)(_ => { });
            lock (SystemEventsLock)
            {
                var error = Assert.Throws<TargetInvocationException>(() => constructor.Invoke(late, arguments));
                Assert.IsType<InvalidOperationException>(error.InnerException);
            }
            Assert.True(Field<Thread>(late, "_thread").Join(5000), "the late toast thread did not end");
            Assert.Equal(before, ManagerSubscriptions());
        });

    [Fact]
    public void LW11_Card_keeps_its_offset_when_the_Inventor_window_moves_or_is_resized()
        => WithFrame(frame =>
        {
            // Small enough to stay on a 1024x768 screen after the move below; at the screen edge the card is held back.
            frame.Width = 700;
            frame.Height = 480;
            var activity = new ActivityAggregator();
            var host = new ToastHost(Snapshot(frame), activity, "ipt-mcp 2027", _ => { }, usable: _ => true, motion: () => false);
            try
            {
                if (activity.RecordResult("First", "Done", true, null, true)) host.RequestResultRender();
                var toast = new Toast(host);
                Assert.True(Wait(() => toast.HasWindow));

                // Top left: the card hangs on the window's position.
                var card = toast.Settle();
                var owner = WindowRect(frame);
                frame.Left += 160;
                frame.Top += 60;
                var moved = WindowRect(frame);
                Assert.True(moved.Left > owner.Left && moved.Top > owner.Top);
                Assert.True(Wait(() => toast.Rect() is var now && now.Left - moved.Left == card.Left - owner.Left
                    && now.Top - moved.Top == card.Top - owner.Top), "the card did not follow the moved window");

                // Bottom right: it hangs on the size too.
                host.SetPosition(new ToastPositionOptions(true, true));
                toast.Drain();
                card = toast.Settle();
                owner = WindowRect(frame);
                frame.Width -= 120;
                frame.Height -= 90;
                var resized = WindowRect(frame);
                Assert.True(resized.Right < owner.Right && resized.Bottom < owner.Bottom);
                Assert.True(Wait(() => toast.Rect() is var now && resized.Right - now.Right == owner.Right - card.Right
                    && resized.Bottom - now.Bottom == owner.Bottom - card.Bottom), "the card did not follow the resized window");
            }
            finally { host.Shutdown(); }
        });

    [Fact]
    public void LW11_Card_returns_to_its_corner_when_a_docked_bar_closes_without_a_display_change()
        => WithFrame(frame =>
        {
            var activity = new ActivityAggregator();
            var host = new ToastHost(Snapshot(frame), activity, "ipt-mcp 2027", _ => { }, usable: _ => true, motion: () => false);
            try
            {
                if (activity.RecordResult("First", "Done", true, null, true)) host.RequestResultRender();
                var toast = new Toast(host);
                Assert.True(Wait(() => toast.HasWindow));
                var home = toast.Settle();

                // What the manager remembers from while the bar was docked on the left: a work area that began 440 px
                // further right, and the card pushed to its edge. The real work area has no bar.
                var barred = new ToastBounds(home.Left + 440, 0, 1400, 1000);
                toast.Do(() =>
                {
                    Assert.NotNull(FieldValue(toast.Manager, "_lastPosWindow"));
                    SetField(toast.Manager, "_cachedMonitorsPx", new[] { barred });
                    SetField(toast.Manager, "_lastTargetLeftPx", home.Left + 440);
                    toast.Manager.Reposition(); // the owner tracker's call
                });
                Assert.Equal(home, toast.Rect());
            }
            finally { host.Shutdown(); }
        });

    // TF-03, TF-04: the owner tracker places the card ten times a second, also while it is open.
    [Fact]
    public void Card_that_opens_upward_stays_put_and_keeps_its_side_while_the_owner_tracker_runs()
        => WithFrame(frame =>
        {
            // At the bottom of the screen the full card fits only above the resting one.
            frame.Height = 300;
            frame.Top = SystemParameters.WorkArea.Bottom - frame.Height;
            var activity = new ActivityAggregator();
            var host = new ToastHost(Snapshot(frame), activity, "Inventor 2027", _ => { }, usable: _ => true, motion: () => false);
            try
            {
                host.SetPosition(new ToastPositionOptions(false, true));
                if (activity.RecordResult("First", "Done", true, null, true)) host.RequestResultRender();
                var toast = new Toast(host);
                Assert.True(Wait(() => toast.HasWindow));
                var window = toast.Window!;
                var home = toast.Settle();
                Assert.True(toast.Do(() => window.CardTop) > 0, "the card must open upward here");

                var changes = 0;
                var ticks = 0;
                var cursor = new Point(-500, -500);
                toast.Do(() =>
                {
                    window.SizeChanged += (_, _) => Interlocked.Increment(ref changes);
                    window.LocationChanged += (_, _) => Interlocked.Increment(ref changes);
                    Field<DispatcherTimer>(host, "_track").Tick += (_, _) => Interlocked.Increment(ref ticks);
                    SetField(window, "_usesNativeCursor", false);
                    SetField(window, "_cursorPosition", (Func<Point>)(() => cursor));
                    window.CapturePointerBaseline();
                    cursor = new Point(28, 14);
                    window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                    cursor = new Point(34, 16);
                    window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
                });
                Assert.True(Wait(() => toast.Do(() => window.HasExpandedRows)), "the card did not open");
                var open = Stopwatch.StartNew();
                Assert.True(Wait(() => open.ElapsedMilliseconds >= 1200 && Volatile.Read(ref ticks) >= 5), "the owner tracker did not run");
                Assert.Equal(0, Volatile.Read(ref changes));
                Assert.Equal(home, toast.Rect());

                // The window moves up until the full card would fit below. The open card follows and keeps its side.
                var before = WindowRect(frame);
                frame.Top -= 420;
                var moved = WindowRect(frame);
                Assert.True(Wait(() => toast.Rect().Bottom - moved.Bottom == home.Bottom - before.Bottom), "the open card did not follow the window");
                Assert.True(toast.Do(() => window.HasExpandedRows && window.CardTop > 0), "an open card must not change its side");

                // At rest the side is chosen again.
                toast.Do(() =>
                {
                    cursor = new Point(-500, -500);
                    window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseLeaveEvent });
                });
                Assert.True(Wait(() => toast.Do(() => !window.HasExpandedRows && window.CardTop == 0)), "a resting card with room below must open downward");
            }
            finally { host.Shutdown(); }
        });

    [Fact]
    public void Card_expands_on_each_toast_thread_when_the_host_is_stopped_and_started_again()
        => WithFrame(frame =>
        {
            for (var round = 1; round <= 2; round++)
            {
                using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { });
                notifier.UpdateSnapshot(Snapshot(frame));
                Assert.True(notifier.Notify(Result("first_tool", true)));
                var toast = new Toast(Field<ToastHost>(notifier, "_host"));
                Assert.True(Wait(() => toast.HasWindow));
                var window = toast.Window!;

                var cursor = new Point(-500, -500);
                toast.Do(() =>
                {
                    SetField(window, "_usesNativeCursor", false);
                    SetField(window, "_cursorPosition", (Func<Point>)(() => cursor));
                    window.CapturePointerBaseline();
                    cursor = new Point(28, 14);
                    window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
                    cursor = new Point(34, 16);
                    window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
                });
                Assert.True(Wait(() => toast.Do(() => window.HasExpandedRows)), "the card did not expand in round " + round);
                Assert.True(notifier.Notify(Result("second_tool", false)));
                Assert.True(Wait(() => toast.Do(() => Field<ToastActivityPanel>(window, "_detailsPanel").Entries.Count) == 2));

                var thread = Field<Thread>(Field<ToastHost>(notifier, "_host"), "_thread");
                notifier.Dispose();
                Assert.False(thread.IsAlive);
            }
        });

    // RD-02, RD-03, RD-05
    [Fact]
    public void Ready_card_shows_once_a_day_for_20_seconds_and_an_agent_connection_replaces_it()
        => WithReadyState(state => WithFrame(frame =>
        {
            using var notifier = Session(state);
            notifier.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true); // no usable Inventor window yet
            notifier.UpdateSnapshot(Snapshot(frame));
            notifier.ShowReadyOncePerDay("Inventor 2027", mcpRunning: false);
            Assert.Null(FieldValue(notifier, "_host"));
            Assert.False(File.Exists(state));

            notifier.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
            var toast = new Toast(Field<ToastHost>(notifier, "_host"));
            Assert.True(Wait(() => toast.HasWindow));
            Assert.Equal("ipt-mcp is ready", toast.Do(() => toast.Card.Title));
            Assert.Equal("Inventor 2027", toast.Do(() => toast.Card.Body));
            Assert.Equal(TimeSpan.FromSeconds(20), Field<TimeSpan>(Field<ActivityAggregator>(notifier, "_activity"), "_idleTime"));
            Assert.Equal("2026-12-24", File.ReadAllText(state));

            using (var second = Session(state))
            {
                second.UpdateSnapshot(Snapshot(frame));
                second.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
                Assert.Null(FieldValue(second, "_host"));
            }

            Assert.True(notifier.NotifyConnection("TCP:1234"));
            notifier.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
            toast.Drain();
            Assert.Equal(L.T("toast.connected.title"), toast.Do(() => toast.Card.Title));
        }));

    // RD-05
    [Fact]
    public void Ready_card_never_covers_activity_or_a_connection_card_that_waited_for_the_window()
        => WithReadyState(state => WithFrame(frame =>
        {
            using (var busy = Session(state))
            {
                busy.UpdateSnapshot(Snapshot(frame));
                Assert.True(busy.Notify(Result("first_tool", true)));
                var toast = new Toast(Field<ToastHost>(busy, "_host"));
                Assert.True(Wait(() => toast.HasWindow));
                var card = toast.Window!.CardId;
                busy.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
                toast.Drain();
                Assert.Equal(card, toast.Window!.CardId);
                Assert.False(toast.Do(() => toast.Card.IsStatus));
            }

            File.Delete(state); // the next session may show the card again
            using var connected = Session(state);
            Assert.False(connected.NotifyConnection("TCP:1234")); // kept until there is a window
            connected.UpdateSnapshot(Snapshot(frame));
            var open = new Toast(Field<ToastHost>(connected, "_host"));
            Assert.True(Wait(() => open.HasWindow));
            connected.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
            open.Drain();
            Assert.Equal(L.T("toast.connected.title"), open.Do(() => open.Card.Title));
        }));

    // RD-04: while toasts are off the add-in does not refresh the window snapshot. A notifier that waits for a usable
    // window would stay undecided and open the card late, when toasts are turned on again.
    [Fact]
    public void Ready_card_stays_away_when_toasts_are_off_at_start_and_turned_on_later()
        => WithReadyState(state => WithFrame(frame =>
        {
            using (var silent = Session(state, enabled: false))
            {
                silent.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
                silent.Enabled = true;
                silent.UpdateSnapshot(Snapshot(frame));
                silent.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
                Assert.Null(FieldValue(silent, "_host"));
                Assert.False(File.Exists(state), "a silent session must leave the day to a later one");
            }

            using var later = Session(state);
            later.UpdateSnapshot(Snapshot(frame));
            later.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
            Assert.True(Wait(() => FieldValue(later, "_host") is ToastHost host && new Toast(host).HasWindow));
        }));

    // RD-04
    [Fact]
    public void Ready_card_stays_away_when_toasts_are_paused_at_start_and_resumed_later()
        => WithReadyState(state => WithFrame(frame =>
        {
            var config = Path.Combine(Path.GetDirectoryName(state)!, "iptmcp.config.json");
            ToastConfigStore.SaveEnableToast(config, true);
            Assert.True(ToastSnooze.PauseForToday(config));
            using var notifier = Session(state, configPath: config);
            notifier.UpdateSnapshot(Snapshot(frame));
            notifier.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
            Assert.Null(FieldValue(notifier, "_host"));

            Assert.True(notifier.ResumeFromPause());
            var toast = new Toast(Field<ToastHost>(notifier, "_host"));
            Assert.True(Wait(() => toast.HasWindow));
            notifier.ShowReadyOncePerDay("Inventor 2027", mcpRunning: true);
            toast.Drain();
            Assert.Equal(L.T("toast.status.enabled"), toast.Do(() => toast.Card.Title));
            Assert.False(File.Exists(state), "a silent session must leave the day to a later one");
        }));

#if NETFRAMEWORK
    /// <summary>
    /// .NET Framework puts the SystemEvents window on the first subscribing STA thread. Were that the toast thread,
    /// display events would stop for the whole Inventor process when it ends. A fresh AppDomain has no earlier subscriber.
    /// </summary>
    [Fact]
    public void LW10_Toast_thread_never_owns_the_process_wide_SystemEvents_window()
    {
        var domain = AppDomain.CreateDomain("toast", null, AppDomain.CurrentDomain.SetupInformation);
        try
        {
            var probe = (SystemEventsProbe)domain.CreateInstanceAndUnwrap(
                typeof(SystemEventsProbe).Assembly.FullName, typeof(SystemEventsProbe).FullName!);
            Assert.Equal(0, probe.BroadcastWindowsOnToastThread());
        }
        finally { AppDomain.Unload(domain); }
    }

    public sealed class SystemEventsProbe : MarshalByRefObject
    {
        public int BroadcastWindowsOnToastThread()
        {
            var host = new ToastHost(InventorUiSnapshot.Empty, new ActivityAggregator(), "ipt-mcp 2024", _ => { });
            try
            {
                var count = 0;
                var toastThread = Field<Dispatcher>(host, "_dispatcher").Invoke(() => GetCurrentThreadId());
                EnumThreadWindows(toastThread, (hwnd, _) =>
                {
                    var name = new System.Text.StringBuilder(256);
                    GetClassName(hwnd, name, name.Capacity);
                    if (name.ToString().StartsWith(".NET-BroadcastEventWindow", StringComparison.Ordinal)) count++;
                    return true;
                }, IntPtr.Zero);
                return count;
            }
            finally { host.Shutdown(); }
        }
    }

    private delegate bool EnumWindowProc(IntPtr hwnd, IntPtr param);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowProc callback, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);
#endif

    /// <summary>One running host, read and driven only on its own toast thread.</summary>
    private sealed class Toast
    {
        internal Toast(ToastHost host)
        {
            Dispatcher = Field<Dispatcher>(host, "_dispatcher");
            Manager = Field<McpToastManager>(host, "_manager");
        }

        internal Dispatcher Dispatcher { get; }
        internal McpToastManager Manager { get; }
        internal McpToastWindow? Window => Do(() => (McpToastWindow?)FieldValue(Manager, "_window"));
        internal ToastCardViewModel Card => Field<ToastCardViewModel>(Window!, "_card");
        internal bool HasWindow => Do(() => Manager.HasWindow);
        internal bool HasPendingRender => Do(() => Manager.HasPendingRender);

        internal T Do<T>(Func<T> read) => Dispatcher.Invoke(read);
        internal void Do(Action action) => Dispatcher.Invoke(action);

        /// <summary>Returns once everything posted so far has run.</summary>
        internal void Drain() => Dispatcher.Invoke(() => { }, DispatcherPriority.Normal);

        internal NativeRect Rect() => Do(() => WindowRect(Window!));

        /// <summary>Places the card once more, so its final size counts, and returns where it rests.</summary>
        internal NativeRect Settle() => Do(() =>
        {
            Window!.UpdateLayout();
            Manager.Reposition();
            return WindowRect(Window!);
        });

        /// <summary>The next live result falls inside a burst whose timer does not fire by itself.</summary>
        internal void HoldBursts() => Do(() =>
        {
            Field<DispatcherTimer>(Manager, "_burstTimer").Interval = TimeSpan.FromHours(1);
            SetField(Manager, "_lastRenderTimestamp", Stopwatch.GetTimestamp() + 3600 * Stopwatch.Frequency);
        });
    }

    /// <summary>RD-07: a state file of its own for each test, never the one in %LOCALAPPDATA%.</summary>
    private static void WithReadyState(Action<string> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ipt-ready-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { body(Path.Combine(dir, "ready-shown.txt")); }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>One Inventor session on 24 December 2026.</summary>
    private static ToastNotifier Session(string readyState, bool enabled = true, string? configPath = null) =>
        new(enabled, "Inventor 2027", _ => { }, configPath: configPath,
            ready: new DailyReadyNotice(readyState, () => new DateTime(2026, 12, 24, 9, 0, 0)));

    private static void WithFrame(Action<Window> body) => Sta.Run(() =>
    {
        var frame = new Window { Title = "Inventor test frame", Left = 80, Top = 80, Width = 900, Height = 600 };
        try
        {
            frame.Show();
            body(frame);
        }
        finally { frame.Close(); }
    });

    /// <summary>Physical pixels, as the manager positions the card.</summary>
    private static NativeRect WindowRect(Window window)
    {
        Assert.True(GetWindowRect(new WindowInteropHelper(window).Handle, out var rect));
        return rect;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    private const uint RootOwner = 3;
#if !NETFRAMEWORK
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
#endif
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, IntPtr l, uint flags, uint milliseconds, out IntPtr result);

    private static void BlockHostDuring(Action check)
    {
        Exception? error = null;
        using var done = new ManualResetEvent(false);
        var worker = new Thread(() =>
        {
            try { check(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        }) { IsBackground = true };
        worker.Start();
        Assert.Equal(0u, WaitForSingleObject(done.SafeWaitHandle.DangerousGetHandle(), 30000));
        worker.Join();
        if (error != null)
            throw new Exception("While the host's UI thread is blocked: " + error.Message, error);
    }

    private static InventorUiSnapshot Snapshot(Window frame) => new(true, new WindowInteropHelper(frame).Handle.ToInt64(), 0);

    private static ToastEvent Result(string command, bool ok) => new(command, ok,
        ok ? new JObject { ["ok"] = true } : null, ok ? null : "API_ERROR", ok ? null : "Failed", 10, false);

    /// <summary>Guards the subscriber lists of SystemEvents; other threads of this process change them too.</summary>
    private static object SystemEventsLock => typeof(SystemEvents).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
        .Single(f => f.Name.IndexOf("eventLockObject", StringComparison.OrdinalIgnoreCase) >= 0).GetValue(null)!;

    /// <summary>Delegates subscribed to SystemEvents.DisplaySettingsChanged (and its sibling events) in this process.</summary>
    private static List<Delegate> DisplayHandlers()
    {
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic;
        var found = new List<Delegate>();
        var table = typeof(SystemEvents).GetFields(hidden).Single(f => typeof(IDictionary).IsAssignableFrom(f.FieldType));
        lock (SystemEventsLock)
        {
            if (table.GetValue(null) is not IDictionary handlers) return found;
            foreach (IEnumerable list in handlers.Values)
                foreach (var entry in list)
                    found.Add((Delegate)entry.GetType().GetFields(hidden).Single(f => typeof(Delegate).IsAssignableFrom(f.FieldType)).GetValue(entry)!);
        }
        return found;
    }

    private static int ManagerSubscriptions() => DisplayHandlers().Count(h => h.Target is McpToastManager);

    private static object? FieldValue(object target, string name) => target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private static T Field<T>(object target, string name) => (T)FieldValue(target, name)!;

    private static void SetField(object target, string name, object value) => target.GetType()
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private static void Invoke(object target, string name, params object?[] args) => target.GetType()
        .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);

    private static bool Wait(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 4000) Thread.Sleep(20);
        return condition();
    }
}
