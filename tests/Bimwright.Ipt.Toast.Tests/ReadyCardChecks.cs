using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Views.Toast;

/// <summary>The "ipt-mcp is ready" status card shows its text in full. ipt-mcp ships English only, so that is the one language to check.</summary>
internal static class ReadyCardChecks
{
    internal static void Run()
    {
        const string host = "Inventor 2027";
        var activity = new ActivityAggregator(() => 30);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            cursorPosition: () => new Point(-1000, -1000),
            geometry: () => Tuple.Create(new ToastBounds(100, 100, 1000, 600), new ToastBounds(0, 0, 1200, 800)));
        try
        {
            activity.ShowStatus(L.T("toast.connected.summary"), host, DailyReadyNotice.Seconds);
            manager.Render();
            var window = Field<McpToastWindow>(manager, "_window");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            foreach (var (block, expected) in new[] { (Field<TextBlock>(window, "_toolText"), "ipt-mcp is ready"), (Field<TextBlock>(window, "_bodyText"), host) })
            {
                if (block.Text != expected)
                    throw new Exception($"The ready card shows '{block.Text}', not '{expected}'.");
                var full = new TextBlock { Text = block.Text, FontFamily = block.FontFamily, FontSize = block.FontSize, FontWeight = block.FontWeight };
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (!block.IsVisible || block.ActualWidth + .5 < full.DesiredSize.Width)
                    throw new Exception($"'{block.Text}' is cut off ({block.ActualWidth:0} of {full.DesiredSize.Width:0} DIP).");
            }
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: the ready card names the gateway and the Inventor year in full");
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
}
