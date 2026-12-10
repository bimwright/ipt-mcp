using System.IO;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Documents;
using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Views;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>The Reports window a toast report row and the ribbon open: read-only view of the saved reports.</summary>
public sealed class ReportsWindowTests
{
    private const string Older = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Newer = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static void Save(string dir, string stamp, string id, string task, string outcome, int calls)
    {
        var report = new JObject
        {
            ["schema"] = 1, ["report_id"] = id, ["task_id"] = task, ["outcome"] = outcome, ["summary"] = "Summary " + task,
            ["body"] = "## Changed\n- **Flange** 8 mm\n\n| Part | Mass |\n|---|---|\n| Bracket | 1.2 kg |",
            ["agent_reported"] = true, ["source"] = new JObject { ["target_id"] = "inventor-2027-1" },
            ["calls"] = new JArray(Enumerable.Range(0, calls).Select(i => new JObject { ["tool"] = "inventor_extrude", ["document_title"] = "Bracket.ipt" })),
            ["calls_truncated"] = false, ["created_utc"] = "2026-12-10T08:00:00.0000000Z", ["updated_utc"] = "2026-12-10T08:00:00.0000000Z",
        };
        File.WriteAllText(Path.Combine(dir, stamp + "-" + id + ".json"), report.ToString());
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static string Text(FlowDocument? doc) =>
        doc == null ? "" : new TextRange(doc.ContentStart, doc.ContentEnd).Text;

    private static string? SelectedId(ListBox list) => ((list.SelectedItem as ListBoxItem)?.Tag as ReportItem)?.ReportId;

    [Fact]
    public void Opens_at_the_requested_report_shows_its_body_and_calls_and_follows_new_saves()
        => Sta.Run(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "ipt-reports-window-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            ReportsWindow? window = null;
            try
            {
                Save(dir, "20261210T080000000Z", Older, "older", "failed", 2);
                Save(dir, "20261210T090000000Z", Newer, "newer", "completed", 0);
                window = new ReportsWindow(dir, dark: false, reportId: Older);
                window.Show();
                var list = Field<ListBox>(window, "_list");
                var detail = Field<FlowDocumentScrollViewer>(window, "_detail");
                Assert.True(Sta.PumpUntil(() => list.Items.Count == 2 && SelectedId(list) == Older, 5000));
                var text = Text(detail.Document);
                Assert.Contains("Summary older", text);
                Assert.Contains("Failed", text);
                Assert.Contains("Agent-reported", text);
                Assert.Contains("Flange", text);
                Assert.Contains("Bracket", text);
                Assert.Contains("Recorded writes (2)", text);
                Assert.Contains("inventor_extrude", text);
                Assert.DoesNotContain("**", text);                     // Markdown rendered, not shown raw

                window.Select("ffffffffffffffffffffffffffffffff");     // a report that is not saved
                Assert.True(Sta.PumpUntil(() => list.SelectedIndex == -1, 5000));
                Assert.Contains("no longer saved", Text(detail.Document));

                window.Select(Newer);
                Assert.True(Sta.PumpUntil(() => SelectedId(list) == Newer, 5000));
                Assert.Contains("Recorded writes (0)", Text(detail.Document));

                Save(dir, "20261210T100000000Z", "cccccccccccccccccccccccccccccccc", "newest", "cancelled", 1);
                Assert.True(Sta.PumpUntil(() => list.Items.Count == 3, 5000));   // saved while open, no click
                Assert.Equal(Newer, SelectedId(list));                           // the reader's selection is kept
            }
            finally
            {
                window?.Close();
                try { Directory.Delete(dir, true); } catch { }
            }
        });

    [Fact]
    public void A_missing_reports_folder_shows_the_empty_state()
        => Sta.Run(() =>
        {
            var window = new ReportsWindow(Path.Combine(Path.GetTempPath(), "ipt-no-reports-" + Guid.NewGuid().ToString("N")), dark: true);
            try
            {
                window.Show();
                var detail = Field<FlowDocumentScrollViewer>(window, "_detail");
                Assert.True(Sta.PumpUntil(() => Text(detail.Document).Length > 0, 5000));
                Assert.Equal(0, Field<ListBox>(window, "_list").Items.Count);
            }
            finally { window.Close(); }
        });
}
