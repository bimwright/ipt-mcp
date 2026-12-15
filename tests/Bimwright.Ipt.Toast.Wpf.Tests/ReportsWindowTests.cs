using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Reports.Host;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Reports.Views;
using Bimwright.Ipt.Shared.Views;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>
/// The Reports window (ported from dwg-mcp) over the report files the ipt-mcp server saves: the ribbon and a toast
/// report row open it, it follows new saves, deletes after a confirmation and keeps its state in iptmcp.config.json.
/// </summary>
public sealed class ReportsWindowTests : IDisposable
{
    private const string Older = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Newer = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Newest = "cccccccccccccccccccccccccccccccc";
    private const string Frame = "dddddddddddddddddddddddddddddddd";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-reports-window-" + Guid.NewGuid().ToString("N"));

    public ReportsWindowTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string Save(string stamp, string id, string task, string outcome, int calls, string document = "Bracket.ipt")
    {
        var report = new JObject
        {
            ["schema"] = 1, ["report_id"] = id, ["task_id"] = task, ["outcome"] = outcome, ["summary"] = "Summary " + task,
            ["body"] = "## Changed\n- **Flange** 8 mm\n\n| Part | Mass |\n|---|---|\n| Bracket | 1.2 kg |",
            ["agent_reported"] = true, ["source"] = new JObject { ["target_id"] = "inventor-2027-1" },
            ["calls"] = new JArray(Enumerable.Range(0, calls).Select(i => new JObject
                { ["tool"] = "inventor_extrude", ["document_title"] = document, ["utc"] = "2026-12-10T08:00:00.0000000Z" })),
            ["calls_truncated"] = false, ["created_utc"] = "2026-12-10T08:00:00.0000000Z", ["updated_utc"] = "2026-12-10T08:00:00.0000000Z",
        };
        var path = Path.Combine(_dir, stamp + "-" + id + ".json");
        File.WriteAllText(path, report.ToString());
        return path;
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    /// <summary>Every text the window shows: text blocks and the report body document.</summary>
    private static string Text(DependencyObject root)
    {
        var text = new System.Text.StringBuilder();
        void Walk(DependencyObject node)
        {
            if (node is TextBlock block) text.AppendLine(block.Text);
            if (node is RichTextBox rich) text.AppendLine(new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return text.ToString();
    }

    private static ReportHostStatus Status() => new(4242, true, "Pipe:BimwrightInventor-4242");

    [Fact]
    public void Opens_at_a_report_filters_by_the_open_document_follows_new_saves_and_deletes_after_confirming()
        => Sta.Run(() =>
        {
            Save("20261210T080000000Z", Older, "older", "failed", 2);
            Save("20261210T090000000Z", Newer, "newer", "completed", 0);
            Save("20261210T093000000Z", Frame, "frame", "completed", 1, "Frame.iam");
            var runtime = new IptReportsRuntime(_dir, Dispatcher.CurrentDispatcher, Status,
                new ActiveDocumentIdentity { Token = "Bracket.ipt", Title = "Bracket.ipt" });
            var vm = new ReportsViewModel(runtime, new NoReportNavigation(), DisplayMode.Wide);
            ReportsWindowState? saved = null;
            var window = new ReportsWindow(vm, new ReportsWindowState(), state => saved = state, new ReportsScreen(() => IntPtr.Zero));
            try
            {
                window.Show();
                vm.ShowReport(Older);
                Assert.True(Sta.PumpUntil(() => vm.SelectedReport?.ReportId == Older, 5000));
                Assert.Equal(ReportFilter.ActiveDrawing, vm.Filter);
                // Its own document's report and the one that recorded no document; not Frame.iam's.
                Assert.Equal(new[] { Newer, Older }, vm.Reports.Select(r => r.ReportId));
                Sta.Pump(200);
                var shown = Text(window);
                Assert.Contains("Summary older", shown);
                Assert.Contains("Failed", shown);
                Assert.Contains("Self-reported by the agent", shown);
                Assert.Contains("Flange", shown);
                Assert.Contains("Recorded writes (2)", shown);
                Assert.Contains("inventor_extrude", shown);
                Assert.Contains("Open document", shown);
                Assert.DoesNotContain("**", shown);                           // Markdown rendered, not shown raw

                vm.ShowReport(Frame);                                         // a toast row for another document's report
                Assert.True(Sta.PumpUntil(() => vm.SelectedReport?.ReportId == Frame, 5000));
                Assert.Equal(ReportFilter.All, vm.Filter);
                Assert.Equal(3, vm.Reports.Count);

                var newest = Save("20261210T100000000Z", Newest, "newest", "cancelled", 1);
                Assert.True(Sta.PumpUntil(() => vm.Reports.Count == 4, 5000));   // saved while open, no click
                Assert.Equal(Frame, vm.SelectedReport?.ReportId);               // the reader's selection is kept

                vm.SelectedReport = vm.Reports.Single(r => r.ReportId == Newest);
                vm.DeleteCommand.Execute(null);
                Assert.True(File.Exists(newest));                               // the first click only asks
                Assert.Equal("Confirm?", vm.DeleteLabel);
                vm.DeleteCommand.Execute(null);
                Assert.False(File.Exists(newest));
                Assert.Equal("Report deleted.", vm.StatusText);
                Assert.True(Sta.PumpUntil(() => vm.Reports.Count == 3, 5000));

                window.Close();                                                 // closing hides and saves the state
                Assert.False(window.IsVisible);
                Assert.NotNull(saved);
            }
            finally
            {
                window.CloseForShutdown();
                vm.Dispose();
                runtime.Dispose();
            }
        });

    [Fact]
    public void The_module_keeps_one_window_on_the_history_thread_and_shutdown_saves_its_state()
    {
        Save("20261210T080000000Z", Older, "older", "completed", 1);
        Save("20261210T090000000Z", Newer, "newer", "completed", 0);
        var config = Path.Combine(_dir, ToastConfigStore.FileName);
        var host = new HistoryHost();
        try
        {
            var module = new IptReportsModule(host, _dir, config, () => IntPtr.Zero, Status);
            module.SetActiveDocument("Bracket.ipt", null);
            var dispatcher = Field<Dispatcher>(host, "_dispatcher");
            var windows = Field<Dictionary<string, Window>>(host, "_windows");
            string? Selected() => dispatcher.Invoke(() =>
                windows.TryGetValue("reports", out var w) ? Field<ReportsViewModel>(w, "_vm").SelectedReport?.ReportId : null);
            bool Eventually(Func<bool> condition)
            {
                for (var i = 0; i < 100 && !condition(); i++) Thread.Sleep(50);
                return condition();
            }

            module.ShowOrFocus(Older);
            Assert.True(Eventually(() => Selected() == Older));
            var first = dispatcher.Invoke(() => windows["reports"]);
            Assert.True(dispatcher.Invoke(() => first.IsVisible));

            dispatcher.Invoke(() => first.Close());                          // the close button only hides it
            module.ShowOrFocus(Newer);
            Assert.True(Eventually(() => Selected() == Newer));
            Assert.Same(first, dispatcher.Invoke(() => windows["reports"]));
            Assert.True(dispatcher.Invoke(() => first.IsVisible));
            Assert.Equal("Pipe: BimwrightInventor-4242", dispatcher.Invoke(() => Field<ReportsViewModel>(first, "_vm").HostStatus.Transport + ": " + Field<ReportsViewModel>(first, "_vm").HostStatus.Endpoint));

            host.Shutdown();
            var box = JObject.Parse(File.ReadAllText(config))["reportsWindow"] as JObject;
            Assert.NotNull(box);
            Assert.Equal("wide", (string?)box!["mode"]);
            Assert.Equal(100, (int)box["textScale"]!);
        }
        finally { host.Shutdown(); }   // a second call is a no-op
    }

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    // Q11-Toast: one toastTheme preference themes the Reports window too, live, without losing the reader's place.
    [Fact]
    public void Theme_switches_live_between_light_and_dark_and_keeps_the_selection()
        => Sta.Run(() =>
        {
            Save("20261210T080000000Z", Older, "older", "failed", 2);
            Save("20261210T090000000Z", Newer, "newer", "completed", 0);
            var runtime = new IptReportsRuntime(_dir, Dispatcher.CurrentDispatcher, Status,
                new ActiveDocumentIdentity { Token = "Bracket.ipt", Title = "Bracket.ipt" });
            var vm = new ReportsViewModel(runtime, new NoReportNavigation(), DisplayMode.Wide);
            var window = new ReportsWindow(vm, new ReportsWindowState(), _ => { }, new ReportsScreen(() => IntPtr.Zero));
            try
            {
                window.Show();
                vm.ShowReport(Older);
                Assert.True(Sta.PumpUntil(() => vm.SelectedReport?.ReportId == Older, 5000));
                Assert.False(window.IsDarkTheme);                                  // Light is the default
                Assert.Equal(Colors.White, ColorOf(window.Background));
                Assert.Same(ReportsStyles.DictionaryFor(ReportsPalette.Light), window.Resources.MergedDictionaries.Single());

                window.SetDarkTheme(true);
                Sta.Pump(100);
                Assert.True(window.IsDarkTheme);
                Assert.Equal(ReportsPalette.Dark.Surface.Color, ColorOf(window.Background));
                Assert.Same(ReportsStyles.DictionaryFor(ReportsPalette.Dark), window.Resources.MergedDictionaries.Single());
                var wide = Assert.IsType<ReportsWideView>(window.View);
                Assert.Equal(ReportsPalette.Dark.Text.Color, ColorOf(wide.Body.Foreground));
                Assert.Equal(ReportsPalette.Dark.Text.Color, ColorOf(wide.SummaryText.Foreground));
                var brand = window.TitleText.Inlines.OfType<Run>().Take(2).Select(r => ColorOf(r.Foreground)).ToArray();
                Assert.Equal(new[] { ReportsPalette.Dark.BrandBim.Color, ReportsPalette.Dark.BrandWright.Color }, brand);
                Assert.Equal(ReportsPalette.Dark.Status(ReportStatusTone.Neutral).Background.Color, ColorOf(window.StatusBar.Background));
                Assert.Equal(Older, vm.SelectedReport?.ReportId);                  // the reader's selection is kept

                window.SetDarkTheme(true);                                         // the same theme again changes nothing
                Assert.Same(wide, window.View);

                vm.Mode = DisplayMode.Compact;                                     // a mode switch keeps the theme
                Assert.True(Sta.PumpUntil(() => window.View is ReportsCompactView, 5000));
                var compact = (ReportsCompactView)window.View;
                Assert.Equal(ReportsPalette.Dark.Feed.Color, ColorOf(compact.Feed.Background));

                window.SetDarkTheme(false);
                Sta.Pump(100);
                Assert.False(window.IsDarkTheme);
                Assert.Equal(Colors.White, ColorOf(window.Background));
                Assert.Equal(ReportsPalette.Light.Feed.Color, ColorOf(((ReportsCompactView)window.View).Feed.Background));
                Assert.Equal(Older, vm.SelectedReport?.ReportId);
            }
            finally
            {
                window.CloseForShutdown();
                vm.Dispose();
                runtime.Dispose();
            }
        });

    // Q11-Toast: the module opens the window in the saved theme and applies a later change from the Status dialog live;
    // a legacy "auto" reads as Light.
    [Fact]
    public void The_module_opens_in_the_saved_theme_and_rethemes_an_open_window_live()
    {
        Save("20261210T080000000Z", Older, "older", "completed", 1);
        var config = Path.Combine(_dir, ToastConfigStore.FileName);
        Assert.True(ToastConfigStore.SaveTheme(config, "dark"));
        var host = new HistoryHost();
        try
        {
            var module = new IptReportsModule(host, _dir, config, () => IntPtr.Zero, Status);
            var dispatcher = Field<Dispatcher>(host, "_dispatcher");
            var windows = Field<Dictionary<string, Window>>(host, "_windows");
            bool? Dark() => dispatcher.Invoke(() => windows.TryGetValue("reports", out var w) ? ((ReportsWindow)w).IsDarkTheme : (bool?)null);
            bool Eventually(Func<bool> condition)
            {
                for (var i = 0; i < 100 && !condition(); i++) Thread.Sleep(50);
                return condition();
            }

            module.SetTheme("light");                                          // no window yet: only remembered
            module.SetTheme("dark");
            module.ShowOrFocus(Older);
            Assert.True(Eventually(() => Dark() == true));

            module.SetTheme("light");
            Assert.True(Eventually(() => Dark() == false));
            module.SetTheme("dark");
            Assert.True(Eventually(() => Dark() == true));
            module.SetTheme("auto");                                           // legacy value: Light
            Assert.True(Eventually(() => Dark() == false));
        }
        finally { host.Shutdown(); }
    }

    // BW-REPORT-001 RC-UI-01..04: Share/Copy/Delete bar, Import button, drag-drop over body, Shared/From chips, NoteBox and Dark dialog.
    [Fact]
    public void Shares_imports_drags_over_body_and_themes_dark_share_dialog()
        => Sta.Run(() =>
        {
            Save("20261210T090000000Z", Newer, "newer", "completed", 1, "Bracket.ipt");
            var config = Path.Combine(_dir, ToastConfigStore.FileName);
            var runtime = new IptReportsRuntime(_dir, Dispatcher.CurrentDispatcher, Status,
                new ActiveDocumentIdentity { Token = "Bracket.ipt", Title = "Bracket.ipt", MatchName = "Bracket" }, config);
            var vm = new ReportsViewModel(runtime, new NoReportNavigation(), DisplayMode.Wide);
            var window = new ReportsWindow(vm, new ReportsWindowState(), null, new ReportsScreen(() => IntPtr.Zero));
            try
            {
                window.Show();
                Assert.True(Sta.PumpUntil(() => vm.Reports.Count == 1, 5000));
                Assert.True(window.AllowDrop);
                var wide = (ReportsWideView)window.View;
                var actions = (Panel)wide.ShareButton.Parent;
                Assert.Equal(0, actions.Children.IndexOf(wide.ShareButton));
                Assert.Equal(1, actions.Children.IndexOf(wide.CopyButton));
                Assert.Equal(2, actions.Children.IndexOf(wide.DeleteButton));
                Assert.False(wide.Body.AllowDrop);
                Assert.NotNull(window.ImportButton);
                Assert.True(window.ImportButton.IsEnabled);

                // Dark theme Share dialog: blank default From, Dark Smoked Glass TextBoxes, export omits Recorded writes.
                window.SetDarkTheme(true);
                Sta.Pump(50);
                var exportedPath = Path.Combine(_dir, "shared.bwreport");
                var dialog = window.CreateShareDialog();
                Assert.Equal("", dialog.FromBox.Text);
                Assert.Same(ReportsPalette.Dark.CardBackground, dialog.FromBox.Background);
                Assert.Same(ReportsPalette.Dark.Text, dialog.FromBox.Foreground);
                Assert.Same(ReportsPalette.Dark.CardBackground, dialog.NoteBox.Background);
                Assert.Same(ReportsPalette.Dark.Text, dialog.NoteBox.Foreground);
                dialog.FromBox.Text = "Lead Designer";
                dialog.NoteBox.Text = "Please review flange fillets.";
                var exportTask = dialog.Export(exportedPath);
                dialog.Close();
                Assert.True(Sta.PumpUntil(() => exportTask.IsCompleted, 5000));
                exportTask.GetAwaiter().GetResult();
                Assert.True(File.Exists(exportedPath));
                var exportedText = File.ReadAllText(exportedPath);
                Assert.DoesNotContain("Recorded writes", exportedText);
                Assert.DoesNotContain("inventor_extrude", exportedText);
                Assert.Equal("Lead Designer", ToastConfigStore.LoadReportsShareFrom(config));

                // Drag & drop directly over ReportBodyView imports and selects the imported report.
                wide = (ReportsWideView)window.View;
                var over = NewDragEventArgs(DragDrop.PreviewDragOverEvent, wide.Body, new[] { exportedPath });
                wide.Body.RaiseEvent(over);
                Assert.True(over.Handled);
                Assert.Equal(DragDropEffects.Copy, over.Effects);
                var textPreview = NewDataDragEventArgs(DragDrop.PreviewDragOverEvent, wide.Body, new DataObject(DataFormats.UnicodeText, "note"));
                wide.Body.RaiseEvent(textPreview);
                Assert.False(textPreview.Handled);
                var textBubble = NewDataDragEventArgs(DragDrop.DragOverEvent, wide.Body, new DataObject(DataFormats.UnicodeText, "note"));
                wide.Body.RaiseEvent(textBubble);
                Assert.True(textBubble.Handled);
                Assert.Equal(DragDropEffects.None, textBubble.Effects);
                var drop = NewDragEventArgs(DragDrop.PreviewDropEvent, wide.Body, new[] { exportedPath });
                wide.Body.RaiseEvent(drop);
                Assert.True(drop.Handled);
                Assert.True(Sta.PumpUntil(() => vm.SelectedDetail != null && vm.SelectedDetail.IsImported, 5000));
                Sta.Pump(150);
                var shown = Text(window);
                Assert.Contains("Shared", shown);
                Assert.Contains("From Lead Designer", shown);
                Assert.Contains("Please review flange fillets.", shown);
                Assert.Equal(ReportFilter.ActiveDrawing, vm.Filter);

                // Compact mode exposes Import, [Share] [Copy] [Delete], Shared chip and sender note.
                vm.Mode = DisplayMode.Compact;
                Sta.Pump(150);
                var compact = (ReportsCompactView)window.View;
                Assert.NotNull(window.ImportButton);
                Assert.True(window.ImportButton.IsEnabled);
                Assert.NotNull(compact.OpenBody?.ShareButton);
                Assert.NotNull(compact.OpenBody?.CopyButton);
                Assert.NotNull(compact.OpenBody?.DeleteButton);
                var compactActions = (Panel)compact.OpenBody!.ShareButton.Parent;
                Assert.Equal(0, compactActions.Children.IndexOf(compact.OpenBody.ShareButton));
                Assert.Equal(1, compactActions.Children.IndexOf(compact.OpenBody.CopyButton));
                Assert.Equal(2, compactActions.Children.IndexOf(compact.OpenBody.DeleteButton));
                var compactShown = Text(compact.OpenBody);
                Assert.Contains("Shared", compactShown);
                Assert.Contains("Please review flange fillets.", compactShown);
            }
            finally
            {
                window.CloseForShutdown();
                vm.Dispose();
                runtime.Dispose();
            }

            // Empty list: Import button stays visible and enabled; Share dialog disables Export (RC-UI-02).
            var emptyDir = Path.Combine(_dir, "empty");
            Directory.CreateDirectory(emptyDir);
            var emptyRuntime = new IptReportsRuntime(emptyDir, Dispatcher.CurrentDispatcher, Status, null);
            var emptyVm = new ReportsViewModel(emptyRuntime, new NoReportNavigation(), DisplayMode.Wide);
            var emptyWindow = new ReportsWindow(emptyVm, new ReportsWindowState(), null, new ReportsScreen(() => IntPtr.Zero));
            try
            {
                emptyWindow.Show();
                Sta.Pump(100);
                Assert.NotNull(emptyWindow.ImportButton);
                Assert.True(emptyWindow.ImportButton!.IsVisible);
                Assert.True(emptyWindow.ImportButton.IsEnabled);
                var emptyDialog = emptyWindow.CreateShareDialog();
                Assert.False(emptyDialog.ExportButton.IsEnabled);
                emptyDialog.Close();
            }
            finally
            {
                emptyWindow.CloseForShutdown();
                emptyVm.Dispose();
                emptyRuntime.Dispose();
            }
        });

    private static DragEventArgs NewDragEventArgs(RoutedEvent routedEvent, DependencyObject target, string[] files) =>
        NewDataDragEventArgs(routedEvent, target, new DataObject(DataFormats.FileDrop, files));

    private static DragEventArgs NewDataDragEventArgs(RoutedEvent routedEvent, DependencyObject target, IDataObject data)
    {
        var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 5);
        var args = (DragEventArgs)ctor.Invoke(new object[]
        {
            data, DragDropKeyStates.None, DragDropEffects.Copy, target, new Point(10, 10)
        });
        args.RoutedEvent = routedEvent;
        args.Source = target;
        return args;
    }
}
