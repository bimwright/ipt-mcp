using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Update;
using Bimwright.Ipt.Shared.Views;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>The "update available" card. No network, and the skipped version goes to a state file of the test's own.</summary>
public sealed class UpdateNoticeWindowTests : IDisposable
{
    private const string ReleaseUrl = "https://github.com/bimwright/ipt-mcp/releases/tag/v2.6.2";
    private const string PromptLabel = "Preview agent update prompt";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-update-card-" + Guid.NewGuid().ToString("N"));
    private string State => Path.Combine(_dir, "update-check.json");
    public void Dispose()
    {
        L.SetPreference(L.English);
        try { Directory.Delete(_dir, true); } catch { }
    }

    // UP-01, UP-03, UP-04
    [Fact]
    public void Folded_card_is_small_and_links_to_what_is_new()
        => WithCard(window =>
        {
            Assert.True(window.ActualWidth <= 400 && window.ActualHeight <= 240,
                $"the folded card is {window.ActualWidth:0} x {window.ActualHeight:0} DIP");
            Assert.Equal("ipt-mcp update available", window.Title);
            Assert.Equal(new[] { "What's new \u2197", "\u25B8 " + PromptLabel, "Skip this version", "Copy prompt", "Close" },
                Find<Button>(window).Select(b => (string)b.Content));
            Assert.False(Find<TextBox>(window).Single().IsVisible, "the prompt starts folded");
        });

    // UP-02, UP-03, UP-05
    [Fact]
    public void Prompt_has_four_lines_and_opens_without_moving_the_corner_of_the_card()
        => WithCard(window =>
        {
            var folded = window.ActualHeight;
            var right = window.Left + window.ActualWidth;
            var bottom = window.Top + folded;
            var prompt = Find<TextBox>(window).Single();

            TogglePrompt(window);
            Assert.True(prompt.IsVisible && window.ActualHeight > folded, "the toggle opens the prompt");
            Assert.Equal(new[]
            {
                "Please help me update ipt-mcp (the Inventor MCP server and add-in by bimwright).",
                "Installed version: v2.6.1",
                "Latest version: v2.6.2",
                "Release page: " + ReleaseUrl
            }, prompt.Text.Replace("\r\n", "\n").Split('\n'));
            Assert.True(prompt.ExtentHeight <= prompt.ViewportHeight + .5, "the open prompt needs no scrolling");
            Near(right, window.Left + window.ActualWidth, "right edge of the open card");
            Near(bottom, window.Top + window.ActualHeight, "bottom edge of the open card");

            TogglePrompt(window);
            Assert.False(prompt.IsVisible, "the toggle folds the prompt again");
            Near(folded, window.ActualHeight, "height of the folded card");
            Near(right, window.Left + window.ActualWidth, "right edge of the folded card");
            Near(bottom, window.Top + window.ActualHeight, "bottom edge of the folded card");
        });

    public static IEnumerable<object[]> Languages => L.Languages.Select(language => new object[] { language.Code });

    // UP-04
    [Theory]
    [MemberData(nameof(Languages))]
    public void Buttons_show_their_text_in_full_and_do_not_overlap(string language)
    {
        L.SetPreference(language);
        WithCard(window =>
        {
            Assert.True(window.ActualWidth <= 400 && window.ActualHeight <= 240,
                $"the folded card is {window.ActualWidth:0} x {window.ActualHeight:0} DIP");
            var root = (FrameworkElement)window.Content;
            var area = SystemParameters.WorkArea;
            Assert.True(window.Left >= area.Left && window.Left + window.ActualWidth <= area.Right, "the card stays on the screen");
            var buttons = Find<Button>(window).Select(b => (Text: (string)b.Content,
                Box: b.TransformToAncestor(root).TransformBounds(new Rect(b.RenderSize)), Width: b.ActualWidth, Wanted: TextWidth(b))).ToList();
            foreach (var button in buttons)
            {
                Assert.True(button.Box.Left >= -.5 && button.Box.Right <= root.ActualWidth + .5 && button.Width >= button.Wanted - .5,
                    $"'{button.Text}' is cut off ({button.Width:0} of {button.Wanted:0} DIP)");
                foreach (var other in buttons.Where(o => o.Text != button.Text))
                {
                    var overlap = Rect.Intersect(button.Box, other.Box);
                    Assert.True(overlap.IsEmpty || overlap.Width < .5 || overlap.Height < .5, $"'{button.Text}' and '{other.Text}' overlap");
                }
            }
        });
    }

    // UP-06
    [Fact]
    public void Skip_remembers_this_version_and_closes_the_card()
        => WithCard(window =>
        {
            Click(window, "Skip this version");
            Assert.False(window.IsVisible);
            Assert.Equal("v2.6.2", UpdateCheckState.Load(State).SkippedVersion);
        });

    // UP-06: "Close" snoozes nothing
    [Fact]
    public void Close_only_closes_the_card()
        => WithCard(window =>
        {
            Click(window, "Close");
            Assert.False(window.IsVisible);
            Assert.False(File.Exists(State));
        });

    private void WithCard(Action<UpdateNoticeWindow> body) => Sta.Run(() =>
    {
        var window = new UpdateNoticeWindow(
            new UpdateInfo { CurrentVersion = "v2.6.1", LatestVersion = "v2.6.2", ReleaseUrl = ReleaseUrl }, State);
        try
        {
            window.Show();
            Settle();
            body(window);
        }
        finally { window.Close(); }
    });

    private static void TogglePrompt(Window window)
    {
        Click(Find<Button>(window).Single(b => ((string)b.Content).EndsWith(PromptLabel, StringComparison.Ordinal)));
        Settle();
    }

    private static void Click(Window window, string text) => Click(Find<Button>(window).Single(b => (string)b.Content == text));

    private static void Click(Button button) =>
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(actual - expected) <= 1, $"{what}: {actual:0.0}, not {expected:0.0}");

    private static double TextWidth(Button button)
    {
        var label = new TextBlock { Text = (string)button.Content, FontFamily = button.FontFamily, FontSize = button.FontSize, FontWeight = button.FontWeight };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return label.DesiredSize.Width;
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var below in Find<T>(child)) yield return below;
        }
    }
}
