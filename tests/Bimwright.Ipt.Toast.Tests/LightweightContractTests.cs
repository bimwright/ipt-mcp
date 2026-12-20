using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Views.Toast;

/// <summary>
/// Acceptance checks for the lightweight activity card. Every check runs and reports on its own, so one
/// failure does not hide the others.
/// </summary>
internal static class LightweightContractTests
{
    private const string Identity = "ipt-mcp 2025 · Claude";

    internal static void Run()
    {
        var failures = new List<string>();
        Check(failures, "LW-01 no WPF Effect or OpacityMask on the card at rest, expanded or while results arrive", NoEffects);
        Check(failures, "LW-02 expand and collapse resize the window at most twice", HoverResizesTwice);
        Check(failures, "LW-03 a burst of 50 results repaints at most 4 times and keeps the final state", BurstIsCoalesced);
        Check(failures, "LW-04 a capture is read and decoded off the UI thread, with and without motion", ThumbnailIsAsync);
        Check(failures, "LW-05 motion is off inside a Remote Desktop session", RemoteSessionDisablesMotion);
        Check(failures, "LW-06 a new result appends to the timeline without rebuilding its rows", TimelineAppends);
        Check(failures, "LW-07 the card works on one UI thread after another", WorksOnSuccessiveThreads);
        if (failures.Count > 0)
            throw new Exception(failures.Count + " lightweight check(s) failed:\n" + string.Join("\n", failures));
        Console.WriteLine("PASS: lightweight card contract (LW-01..LW-07)");
    }

    private static void Check(List<string> failures, string name, Action body)
    {
        try
        {
            body();
            Console.WriteLine("PASS: " + name);
        }
        catch (Exception ex)
        {
            var reason = (ex as TargetInvocationException)?.InnerException ?? ex;
            failures.Add(name + " -> " + reason.Message);
            Console.WriteLine("FAIL: " + name + " -> " + reason.Message);
        }
    }

    private static void NoEffects()
    {
        using (var card = new Card())
        {
            card.Add("Query", true);
            AssertPlain(card.Window, "fresh card");
            card.Hover(true);
            AssertPlain(card.Window, "expanded card");
            card.Add("Failing tool", false);
            for (var i = 0; i < 12; i++)
            {
                AssertPlain(card.Window, "card while a failed result arrives");
                Pump(20);
            }
            card.Hover(false);
            card.Add("Next tool", true);
            for (var i = 0; i < 12; i++)
            {
                AssertPlain(card.Window, "resting card while a result arrives");
                Pump(20);
            }
        }
    }

    private static void HoverResizesTwice()
    {
        using (var card = new Card())
        {
            card.Add("Query", true);
            Pump(60);
            var sizes = 0;
            card.Window.SizeChanged += (_, __) => sizes++;
            card.Hover(true);
            card.Hover(false);
            if (sizes > 2)
                throw new Exception("expected at most 2 SizeChanged events, got " + sizes);
        }
    }

    private static void BurstIsCoalesced()
    {
        using (var card = new Card())
        {
            card.Add("Query", true);
            var title = Field<TextBlock>(card.Window, "_toolText");
            var repaints = 0;
            EventHandler onText = (_, __) => repaints++;
            var property = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            property.AddValueChanged(title, onText);
            try
            {
                for (var i = 1; i <= 50; i++) card.Add("Burst tool " + i, i % 10 != 0);
                WaitUntil(() => title.Text == "Burst tool 50", 1500, "the last result never reached the card");
                var ok = Field<TextBlock>(card.Window, "_miniSuccessText").Text;
                var failed = Field<TextBlock>(card.Window, "_miniFailText").Text;
                if (ok != "46" || failed != "5")
                    throw new Exception("final counters are " + ok + "/" + failed + ", expected 46/5");
                if (repaints > 4)
                    throw new Exception("expected at most 4 repaints, got " + repaints);
            }
            finally { property.RemoveValueChanged(title, onText); }
        }
    }

    private static void ThumbnailIsAsync()
    {
        var path = WritePng();
        try
        {
            foreach (var motion in new[] { true, false })
            {
                using (var card = new Card(motion))
                {
                    card.Add("Capture view", true, path);
                    var image = Field<Image>(card.Window, "_thumbnailImage");
                    // The dispatcher has not run since the card was created, so a bitmap here was decoded in line.
                    if (image.Source != null)
                        throw new Exception("the first capture was decoded on the UI thread (motion=" + motion + ")");
                    WaitUntil(() => image.Source != null, 5000, "the capture never appeared (motion=" + motion + ")");
                }
            }
        }
        finally { File.Delete(path); }
    }

    private static void RemoteSessionDisablesMotion()
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var detector = typeof(McpToastWindow).GetProperty("RemoteSessionDetectorForTests", any);
        var motion = typeof(McpToastWindow).GetMethod("DefaultMotionEnabled", any);
        if (detector == null || motion == null)
            throw new Exception("the card does not detect Remote Desktop");
        var previous = detector.GetValue(null, null);
        try
        {
            detector.SetValue(null, (Func<bool>)(() => true), null);
            if ((bool)motion.Invoke(null, null))
                throw new Exception("motion stays on in a Remote Desktop session");
        }
        finally { detector.SetValue(null, previous, null); }
    }

    private static void TimelineAppends()
    {
        using (var card = new Card())
        {
            card.Add("First", true);
            card.Add("Second", true);
            card.Hover(true);
            var list = Tree(Field<ToastActivityPanel>(card.Window, "_detailsPanel")).OfType<ListBox>().First();
            WaitUntil(() => list.Items.Count == 2 && list.ItemContainerGenerator.ContainerFromIndex(0) != null, 1500,
                "the timeline did not show the first two results");
            var source = list.ItemsSource;
            var firstRow = list.ItemContainerGenerator.ContainerFromIndex(0);
            card.Add("Third", true);
            WaitUntil(() => list.Items.Count == 3, 1500, "the third result never reached the timeline");
            if (!ReferenceEquals(source, list.ItemsSource))
                throw new Exception("ItemsSource was replaced for one new result");
            if (!ReferenceEquals(firstRow, list.ItemContainerGenerator.ContainerFromIndex(0)))
                throw new Exception("the existing rows were rebuilt for one new result");
        }
    }

    private static void WorksOnSuccessiveThreads()
    {
        for (var round = 1; round <= 2; round++)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using (var card = new Card())
                    {
                        card.Add("Query", true);
                        card.Hover(true);
                        card.Add("Next", false);
                        Pump(120);
                        card.Hover(false);
                    }
                }
                catch (Exception ex) { error = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(20000)) throw new Exception("UI thread " + round + " did not finish");
            if (error != null) throw new Exception("UI thread " + round + ": " + error.Message, error);
        }
    }

    /// <summary>One real manager and card, driven through the entry point the product uses for live results.</summary>
    private sealed class Card : IDisposable
    {
        private readonly ActivityAggregator _activity = new ActivityAggregator(() => 60);
        private readonly McpToastManager _manager;
        private readonly Action _render;
        private Point _cursor = new Point(-500, -500);

        internal Card(bool motion = true)
        {
            _manager = new McpToastManager(Dispatcher.CurrentDispatcher, _activity, showBranding: () => true,
                instanceIdentity: () => Identity, motionEnabled: () => motion, cursorPosition: () => _cursor);
            var render = typeof(McpToastManager).GetMethod("ScheduleRender") ?? typeof(McpToastManager).GetMethod("Render");
            _render = (Action)Delegate.CreateDelegate(typeof(Action), _manager, render);
        }

        internal McpToastWindow Window => Field<McpToastWindow>(_manager, "_window");

        internal void Add(string title, bool success, string image = null)
        {
            if (_activity.RecordResult(title, "Done", success, image, true)) _render();
        }

        internal void Hover(bool over)
        {
            var window = Window;
            _cursor = over ? new Point(28, 14) : new Point(-500, -500);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = over ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent
            });
            if (over)
            {
                // The first real movement, not the enter event alone, is the deliberate hover.
                _cursor = new Point(34, 16);
                window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
            }
            WaitUntil(() => window.HasExpandedRows == over, 2500, over ? "the card did not expand" : "the card did not collapse");
            var height = -1.0;
            var since = Environment.TickCount;
            WaitUntil(() =>
            {
                if (Math.Abs(height - window.ActualHeight) > 0.01) { height = window.ActualHeight; since = Environment.TickCount; }
                return Environment.TickCount - since > 260;
            }, 4000, "the card height did not settle");
        }

        public void Dispose()
        {
            _manager.DismissAllImmediate();
            _manager.Dispose();
        }
    }

    private static void AssertPlain(DependencyObject root, string state)
    {
        foreach (var element in Tree(root).OfType<UIElement>())
        {
            if (element.Effect != null)
                throw new Exception(state + ": " + element.Effect.GetType().Name + " on " + element.GetType().Name);
            if (element.OpacityMask != null)
                throw new Exception(state + ": OpacityMask on " + element.GetType().Name);
        }
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Tree(VisualTreeHelper.GetChild(root, i)))
                yield return child;
    }

    private static string WritePng()
    {
        const int width = 1600, height = 900;
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, new byte[width * height * 3], width * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        var path = Path.Combine(Path.GetTempPath(), "ipt-mcp-lightweight-" + Guid.NewGuid().ToString("N") + ".png");
        using (var stream = File.Create(path)) encoder.Save(stream);
        return path;
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);

    private static void WaitUntil(Func<bool> condition, int maxMilliseconds, string failure)
    {
        var until = Environment.TickCount + maxMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount - until > 0) throw new Exception(failure);
            Pump(10);
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
