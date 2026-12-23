using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>
/// The Inventor-specific toast host around rvt-mcp's card: real dedicated dispatcher and unowned HWNDs;
/// no Inventor SDK/application required. The card itself is covered by tests/Bimwright.Ipt.Toast.Tests.
/// </summary>
public sealed class ToastHostTests
{
    [Fact]
    public void Notifier_uses_configured_idle_on_the_next_deadline_without_resetting_the_current_card()
    {
        using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { }, 10);
        var activity = Field<ActivityAggregator>(notifier, "_activity");
        var now = Field<Func<TimeSpan>>(activity, "_now");
        activity.Record(Result(1), true);
        var card = activity.TakeRender().Card!;
        var firstDeadline = Field<TimeSpan>(activity, "_deadline");
        Assert.InRange((firstDeadline - now()).TotalSeconds, 9, 10);

        notifier.SetIdleSeconds(60);
        Assert.Equal(firstDeadline, Field<TimeSpan>(activity, "_deadline"));
        activity.PointerEntered(card.CardId);
        activity.PointerLeft(card.CardId);
        Assert.InRange((Field<TimeSpan>(activity, "_deadline") - now()).TotalSeconds, 59, 60);
        Assert.Equal(card.CardId, activity.TakeRender().Card!.CardId);

        notifier.SetIdleSeconds(30);
        activity.Record(Result(2), true);
        Assert.InRange((Field<TimeSpan>(activity, "_deadline") - now()).TotalSeconds, 29, 30);
        Assert.Equal(2, activity.TakeRender().Card!.Succeeded);
        notifier.SetIdleSeconds(15);
        activity.Record(Result(3), true);
        Assert.InRange((Field<TimeSpan>(activity, "_deadline") - now()).TotalSeconds, 19, 20);
    }

    private static T Field<T>(object target, string name) => (T)target.GetType()
        .GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(target)!;

    private static ToastModel Result(int n) => new("extrude", "Extrude " + n, "Feature", "Created", "",
        null, ToolActivityKind.Write, true, 0);

    private static InventorUiSnapshot Frame(Window frame)
        => new(true, new WindowInteropHelper(frame).Handle.ToInt64(), 0);

    [Fact]
    public void Pending_without_hwnd_restores_on_toast_thread_and_survives_busy_host_sta()
        => Sta.Run(() =>
        {
            var frame = new Window { Title = "Inventor test frame", Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastHost? host = null;
            try
            {
                frame.Show();
                var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
                var usable = false;
                host = new ToastHost(Frame(frame), activity, "ipt-mcp 2022", _ => { },
                    usable: _ => Volatile.Read(ref usable));
                if (activity.Record(Result(1), false)) host.RequestRender();
                Thread.Sleep(300); // main STA deliberately not pumped
                Assert.Empty(ToastWindows());
                Volatile.Write(ref usable, true);
                Assert.True(Wait(() => ToastWindows().Count == 1)); // pending flush needs no main STA callback
                var first = Assert.Single(ToastWindows());
                for (var i = 2; i <= 100; i++)
                    if (activity.Record(Result(i), true)) host.RequestRender();
                Thread.Sleep(300);
                Assert.Equal(first, Assert.Single(ToastWindows())); // updated in place, no playback queue
                Volatile.Write(ref usable, false);
                Assert.True(Wait(() => ToastWindows().Count == 0));
                Volatile.Write(ref usable, true);
                Assert.True(Wait(() => ToastWindows().Count == 1));
                var clock = Stopwatch.StartNew();
                host.Shutdown();
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
                Assert.Empty(ToastWindows());
            }
            finally { host?.Shutdown(); frame.Close(); }
        });

    [Fact]
    public void A_dismissed_card_fades_out_and_is_not_resurrected_by_a_later_render()
        => Sta.Run(() =>
        {
            var frame = new Window { Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastHost? host = null;
            try
            {
                frame.Show();
                var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
                var usable = true;
                host = new ToastHost(Frame(frame), activity, "ipt-mcp 2027", _ => { },
                    usable: _ => Volatile.Read(ref usable), motion: () => true);
                activity.Record(Result(1), true);
                host.RequestRender();
                Assert.True(Wait(() => ToastWindows().Count == 1));
                var id = activity.TakeRender().Card!.CardId;
                Assert.True(activity.Dismiss(id));
                host.RequestRender();
                Volatile.Write(ref usable, false);
                Assert.True(Wait(() => !activity.HasUnrenderedResults && ToastWindows().Count == 0));
                Volatile.Write(ref usable, true);
                host.RequestRender();
                Thread.Sleep(300);
                Assert.False(activity.HasUnrenderedResults);
                Assert.Empty(ToastWindows());
            }
            finally { host?.Shutdown(); frame.Close(); }
        });

    [Fact]
    public void Card_uses_the_RVT_owner_corner_in_physical_pixels()
        => Sta.Run(() =>
        {
            // Keep the fixture inside the current work area so app bars do not trigger clamping.
            var work = SystemParameters.WorkArea;
            var frame = new Window { Left = work.Left + 80, Top = work.Top + 80, Width = 900, Height = 600 };
            ToastHost? host = null;
            try
            {
                frame.Show();
                var ui = Frame(frame);
                var main = new IntPtr(ui.MainHwnd);
                var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
                host = new ToastHost(ui, activity, "ipt-mcp 2027", _ => { }, usable: _ => true);
                activity.Record(Result(1), true);
                host.RequestRender();
                Assert.True(Wait(() => ToastWindows().Count == 1));
                var toast = Assert.Single(ToastWindows());
                var frameRect = ToastNative.Rect(main)!.Value;
                var dpi = ToastNative.Dpi(main);
                GetWindowRect(toast, out var rect);
                // RVT parity: top corners add clearance below the title bar and ribbon tabs.
                Assert.InRange(rect.Left, frameRect.Left + ToastLayout.Px(ToastLayout.EdgeDip, dpi) - 2,
                    frameRect.Left + ToastLayout.Px(ToastLayout.EdgeDip, dpi) + 2);
                var topInset = ToastPlacement.Margin + ToastPlacement.RibbonClearance;
                Assert.InRange(rect.Top, frameRect.Top + ToastLayout.Px(topInset, dpi) - 2,
                    frameRect.Top + ToastLayout.Px(topInset, dpi) + 2);
            }
            finally { host?.Shutdown(); frame.Close(); }
        });

    [Fact]
    public void Toggle_before_first_result_does_not_strand_render_and_reports_respect_disable()
        => Sta.Run(() =>
        {
            var frame = new Window { Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastNotifier? notifier = null;
            try
            {
                frame.Show();
                notifier = new ToastNotifier(false, "ipt-mcp 2027", _ => { });
                notifier.Enabled = true; // Reset claims render before any ToastHost exists
                notifier.UpdateSnapshot(Frame(frame));
                var report = new ToastEvent("report_task_result", true,
                    JObject.FromObject(new { task_id = "job-1", outcome = "completed", summary = "Verified" }), null, null, 0, true);
                Assert.True(notifier.Notify(report));
                Assert.True(Wait(() => ToastWindows().Count == 1));
                notifier.Enabled = false;
                Assert.False(notifier.Notify(report));
                Assert.True(Wait(() => ToastWindows().Count == 0));
                notifier.NotifyToggle(persisted: false);
                Assert.True(Wait(() => ToastWindows().Count == 1));
                notifier.Dispose();
                Assert.Empty(ToastWindows());
                Assert.False(notifier.Notify(report));
            }
            finally { notifier?.Dispose(); frame.Close(); }
        });

    [Fact]
    public void Connection_before_visible_snapshot_is_retried_when_sta_supplies_ready_frame()
        => Sta.Run(() =>
        {
            var frame = new Window { Left = 80, Top = 80, Width = 900, Height = 600 };
            using var notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { });
            try
            {
                Assert.False(notifier.NotifyConnection("TCP:1234"));
                for (var i = 0; i < 25; i++) notifier.UpdateSnapshot(InventorUiSnapshot.Empty);
                Assert.Empty(ToastWindows());
                frame.Show();
                notifier.UpdateSnapshot(Frame(frame));
                Assert.True(Wait(() => ToastWindows().Count == 1));
            }
            finally { notifier.Dispose(); frame.Close(); }
        });

    // FC-TST-04
    [Fact]
    public void Paused_notifier_silences_notifications_and_connection_closes_open_card_and_resumes_on_ribbon_resume()
        => Sta.Run(() =>
        {
            var savedNow = ToastSnooze.Now;
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ipt-host-pause-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            var configPath = System.IO.Path.Combine(dir, "iptmcp.config.json");
            var frame = new Window { Title = "Inventor test frame", Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastNotifier? notifier = null;
            try
            {
                ToastSnooze.Now = () => new DateTime(2026, 11, 21, 10, 0, 0, DateTimeKind.Local);
                ToastConfigStore.SaveEnableToast(configPath, true);
                frame.Show();
                notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { }, configPath: configPath);
                notifier.UpdateSnapshot(Frame(frame));

                Assert.True(notifier.Notify(new ToastEvent("extrude", true, new JObject { ["ok"] = true }, null, null, 10, false)));
                Assert.True(Wait(() => ToastWindows().Count == 1));

                Assert.True(notifier.PauseForToday());
                Assert.True(notifier.IsPaused);
                Assert.True(Wait(() => ToastWindows().Count == 0));

                Assert.False(notifier.Notify(new ToastEvent("extrude", true, new JObject { ["ok"] = true }, null, null, 10, false)));
                Assert.False(notifier.Notify(new ToastEvent("extrude", false, null, "API_ERROR", "Failed", 10, false)));
                Assert.False(notifier.Notify(new ToastEvent("report_task_result", true,
                    new JObject { ["task_id"] = "t1", ["outcome"] = "completed", ["summary"] = "Done" },
                    null, null, 5, true)));
                Assert.False(notifier.NotifyConnection("TCP:1234"));
                notifier.UpdateSnapshot(Frame(frame));
                Thread.Sleep(80);
                Assert.Empty(ToastWindows());

                Assert.True(notifier.ResumeFromPause());
                Assert.False(notifier.IsPaused);
                Assert.True(Wait(() => ToastWindows().Count == 1));
                Assert.True(notifier.Notify(new ToastEvent("extrude", true, new JObject { ["ok"] = true }, null, null, 10, false)));
            }
            finally
            {
                notifier?.Dispose();
                frame.Close();
                ToastSnooze.Now = savedNow;
                if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            }
        });

    // FC-TST-03
    [Fact]
    public void SetAgent_updates_open_and_future_card_titles_with_mapped_agent_name()
        => Sta.Run(() =>
        {
            var frame = new Window { Title = "Inventor test frame", Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastNotifier? notifier = null;
            try
            {
                frame.Show();
                notifier = new ToastNotifier(true, "ipt-mcp 2027", _ => { });
                notifier.UpdateSnapshot(Frame(frame));
                notifier.SetAgent("claude-code");

                Assert.True(notifier.Notify(new ToastEvent("extrude", true, new JObject { ["ok"] = true }, null, null, 10, false)));
                Assert.True(Wait(() => ReadCardIdentity(notifier) == "ipt-mcp 2027 · Claude"));

                notifier.SetAgent("codex-mcp-client");
                Assert.True(Wait(() => ReadCardIdentity(notifier) == "ipt-mcp 2027 · Codex"));

                notifier.SetAgent(null);
                Assert.True(Wait(() => ReadCardIdentity(notifier) == "ipt-mcp 2027"));
            }
            finally
            {
                notifier?.Dispose();
                frame.Close();
            }
        });

    // TF-01
    [Fact]
    public void Card_names_the_app_when_the_host_gives_no_instance_name()
        => Sta.Run(() =>
        {
            var frame = new Window { Title = "Inventor test frame", Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastNotifier? notifier = null;
            try
            {
                frame.Show();
                notifier = new ToastNotifier(true, "", _ => { });
                notifier.UpdateSnapshot(Frame(frame));
                notifier.SetAgent("claude-code");
                Assert.True(notifier.Notify(new ToastEvent("extrude", true, new JObject { ["ok"] = true }, null, null, 10, false)));
                Assert.True(Wait(() => ReadCardIdentity(notifier) == "Inventor · Claude"));

                notifier.SetAgent(null);
                Assert.True(Wait(() => ReadCardIdentity(notifier) == "Inventor"));
            }
            finally
            {
                notifier?.Dispose();
                frame.Close();
            }
        });

    private static string? ReadCardIdentity(ToastNotifier notifier)
    {
        var host = typeof(ToastNotifier)
            .GetField("_host", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(notifier);
        if (host == null) return null;
        var dispatcher = Field<System.Windows.Threading.Dispatcher>(host, "_dispatcher");
        return dispatcher.Invoke(() =>
        {
            var manager = typeof(ToastHost)
                .GetField("_manager", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(host);
            var window = manager?.GetType()
                .GetField("_window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(manager);
            if (window == null) return null;
            return Field<System.Windows.Documents.Run>(window, "_titleIdentityRun").Text;
        });
    }

    private static bool Wait(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 4000) Thread.Sleep(20);
        return condition();
    }

    /// <summary>
    /// Toast cards are the only windows of this process that are visible and never activated
    /// (WS_EX_NOACTIVATE), which is how they are told apart from the test's stand-in Inventor frame.
    /// </summary>
    private static List<IntPtr> ToastWindows()
    {
        const long NoActivate = 0x08000000L;
        var windows = new List<IntPtr>();
        var pid = (uint)Process.GetCurrentProcess().Id;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var ownerPid);
            if (ownerPid == pid && IsWindowVisible(hwnd)
                && (GetWindowLongPtr(hwnd, -20).ToInt64() & NoActivate) != 0)
            {
                var cls = new System.Text.StringBuilder(256);
                GetClassName(hwnd, cls, cls.Capacity);
                if (cls.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal))
                    windows.Add(hwnd);
            }
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumWindowProc(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    // rvt-mcp #129 parity: changing the glass previews on a short status card, even while toasts are off,
    // and an open activity card is kept rather than covered.
    [Fact]
    public void Glass_changes_preview_on_a_status_card_and_never_cover_open_activity()
        => Sta.Run(() =>
        {
            var frame = new Window { Left = 80, Top = 80, Width = 900, Height = 600 };
            ToastNotifier? notifier = null;
            try
            {
                frame.Show();
                notifier = new ToastNotifier(false, "ipt-mcp 2027", _ => { });
                notifier.UpdateSnapshot(Frame(frame));
                notifier.SetGlassOpacity(87, showPreview: true);
                Assert.Equal(88, notifier.GlassOpacity);
                Assert.True(Wait(() => ToastWindows().Count == 1));
                notifier.SetToastTheme("DARK", showPreview: true);
                Assert.Equal("dark", notifier.ToastTheme);
                Assert.Single(ToastWindows());

                notifier.Enabled = true;
                Assert.True(Wait(() => ToastWindows().Count == 0));
                Assert.True(notifier.Notify(new ToastEvent("extrude", true, new JObject { ["ok"] = true }, null, null, 10, false)));
                Assert.True(Wait(() => ToastWindows().Count == 1));
                var card = ToastWindows().Single();
                notifier.SetGlassOpacity(70, showPreview: true);
                Thread.Sleep(80);
                Assert.Equal(card, ToastWindows().Single());   // same window: the preview did not replace the card
                Assert.Equal(70, notifier.GlassOpacity);
            }
            finally { notifier?.Dispose(); frame.Close(); }
        });

    [Fact]
    public async Task SetPosition_invalidates_queued_drag_save_and_serializes_with_in_flight_drag()
    {
        using var notifier = new ToastNotifier(false, "ipt-mcp 2027", _ => { });
        using var firstEntered = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        var saved = new System.Collections.Generic.List<ToastPositionOptions>();
        var activeSaves = 0;
        var concurrentOverlap = false;

        notifier.SavePosition = options =>
        {
            if (Interlocked.Increment(ref activeSaves) > 1) concurrentOverlap = true;
            try
            {
                if (!firstEntered.IsSet)
                {
                    firstEntered.Set();
                    releaseFirst.Wait(TimeSpan.FromSeconds(5));
                }
                lock (saved) saved.Add(options);
                return true;
            }
            finally { Interlocked.Decrement(ref activeSaves); }
        };

        var drag1 = new ToastPositionOptions(true, true, true, 10, 20);
        var staleDrag2 = new ToastPositionOptions(true, true, true, 30, 40);
        var authoritativeReset = new ToastPositionOptions(false, false, true, null, null);

        notifier.SetPositionFromCard(drag1);
        Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(5)));

        // Queued drag save waits behind drag1, then Status resets the corner before drag1 releases the gate.
        notifier.SetPositionFromCard(staleDrag2);
        var genField = typeof(ToastNotifier).GetField("_positionSaveGeneration",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var resetTask = Task.Run(() => notifier.SetPosition(authoritativeReset));
        Assert.True(Wait(() => (int)genField.GetValue(notifier)! >= 3));
        releaseFirst.Set();

        Assert.True(await resetTask);
        Assert.False(concurrentOverlap);
        // Wait briefly so any stale task that could have slipped through would have run.
        Thread.Sleep(50);
        lock (saved)
        {
            Assert.Equal(2, saved.Count);
            Assert.Equal(drag1, saved[0]);
            Assert.Equal(authoritativeReset, saved[1]);
        }
    }
}
