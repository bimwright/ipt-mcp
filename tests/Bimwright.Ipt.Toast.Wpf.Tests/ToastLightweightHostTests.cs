using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Views.Toast;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>
/// The lightweight card behind the real Inventor-side notifier, host and dedicated toast thread: which renders are
/// coalesced, what a display change may touch, and what is left behind when the thread ends.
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
            Assert.Equal("46", toast.Do(() => Field<TextBlock>(toast.Window!, "_miniSuccessText").Text));
            Assert.Equal("5", toast.Do(() => Field<TextBlock>(toast.Window!, "_miniFailText").Text));
            Assert.Equal(51, toast.Do(() => Field<ToastCardViewModel>(toast.Window!, "_card").RecentEntries.Count));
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

                IReadOnlyList<ToastBounds> stale = new[] { new ToastBounds(0, 0, 1, 1) };
                toast.Do(() => SetField(toast.Manager, "_cachedMonitorsPx", stale));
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
            Assert.True(Wait(() => ManagerSubscriptions() == before));

            // Startup runs past its 5 s limit and the thread finishes it later.
            var eventLock = typeof(SystemEvents).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
                .Single(f => f.Name.IndexOf("eventLockObject", StringComparison.OrdinalIgnoreCase) >= 0).GetValue(null)!;
            lock (eventLock)
                Assert.Throws<InvalidOperationException>(() =>
                    new ToastHost(InventorUiSnapshot.Empty, new ActivityAggregator(), "ipt-mcp 2027", _ => { }));
            Thread.Sleep(500); // the late thread subscribes, sees that it was given up on and ends
            Assert.Equal(before, ManagerSubscriptions());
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
        internal bool HasWindow => Do(() => Manager.HasWindow);
        internal bool HasPendingRender => Do(() => Manager.HasPendingRender);

        internal T Do<T>(Func<T> read) => Dispatcher.Invoke(read);
        internal void Do(Action action) => Dispatcher.Invoke(action);

        /// <summary>Returns once everything posted so far has run.</summary>
        internal void Drain() => Dispatcher.Invoke(() => { }, DispatcherPriority.Normal);

        /// <summary>The next live result falls inside a burst whose timer does not fire by itself.</summary>
        internal void HoldBursts() => Do(() =>
        {
            Field<DispatcherTimer>(Manager, "_burstTimer").Interval = TimeSpan.FromHours(1);
            SetField(Manager, "_lastRenderTimestamp", Stopwatch.GetTimestamp() + 3600 * Stopwatch.Frequency);
        });
    }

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

    private static InventorUiSnapshot Snapshot(Window frame) => new(true, new WindowInteropHelper(frame).Handle.ToInt64(), 0);

    private static ToastEvent Result(string command, bool ok) => new(command, ok,
        ok ? new JObject { ["ok"] = true } : null, ok ? null : "API_ERROR", ok ? null : "Failed", 10, false);

    /// <summary>Delegates subscribed to SystemEvents.DisplaySettingsChanged (and its sibling events) in this process.</summary>
    private static List<Delegate> DisplayHandlers()
    {
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic;
        var found = new List<Delegate>();
        var table = typeof(SystemEvents).GetFields(hidden).Single(f => typeof(IDictionary).IsAssignableFrom(f.FieldType));
        if (table.GetValue(null) is not IDictionary handlers) return found;
        foreach (IEnumerable list in handlers.Values)
            foreach (var entry in list)
                found.Add((Delegate)entry.GetType().GetFields(hidden).Single(f => typeof(Delegate).IsAssignableFrom(f.FieldType)).GetValue(entry)!);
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
