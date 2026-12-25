using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Plugin;
using Forms = System.Windows.Forms;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>
/// WPF objects only work on an STA thread with a Dispatcher. xUnit runs tests on a
/// thread-pool thread, so every test body hops through here. Pump() turns the
/// dispatcher so DispatcherTimers, render callbacks and animation clocks actually tick.
/// </summary>
internal static class Sta
{
    private static readonly Lazy<bool> UiLoaded = new(LoadUi);

    /// <summary>
    /// Loads WPF and Windows Forms once per process, before the time limit of any test starts. Their first use
    /// reads the UI assemblies and fonts from disk. On a cold CI runner, with the test hosts of three frameworks
    /// starting at once, that took up to 21 s and counted against whichever test came first.
    /// </summary>
    public static void EnsureUiLoaded() => _ = UiLoaded.Value;

    private static bool LoadUi()
    {
        Join(() =>
        {
            using (var form = new ToastPositionForm("Loading", null, null)
                { StartPosition = Forms.FormStartPosition.Manual, Left = -32000, Top = -32000, ShowInTaskbar = false })
            {
                form.Show();
                form.Close();
            }
            var window = new Window
            {
                Left = -32000, Top = -32000, Width = 200, Height = 100, WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false, ShowActivated = false, Content = new ListBox { ItemsSource = new[] { "Loading" } },
            };
            window.Show();
            window.UpdateLayout();
            window.Close();
        }, TimeSpan.FromMinutes(2), "WPF and Windows Forms did not load in 2 minutes.");
        return true;
    }

    public static void Run(Action body)
    {
        EnsureUiLoaded();
        Join(body, TimeSpan.FromSeconds(30), "WPF test STA did not finish.");
    }

    private static void Join(Action body, TimeSpan limit, string timeoutMessage)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(limit)) throw new TimeoutException(timeoutMessage);
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>Let the dispatcher run for a wall-clock slice.</summary>
    public static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }

    /// <summary>Pump until the condition holds or the budget is spent; returns whether it held.</summary>
    public static bool PumpUntil(Func<bool> condition, int budgetMs)
    {
        var left = budgetMs;
        while (left > 0 && !condition())
        {
            var slice = Math.Min(50, left);
            Pump(slice);
            left -= slice;
        }
        return condition();
    }
}
