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
}
