using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Presentation;

namespace Bimwright.Ipt.Tests;

/// <summary>A report file the server saved, as the shared Reports window shows it.</summary>
public sealed class IptReportAdapterTests
{
    private static readonly TimeZoneInfo Plus7 = TimeZoneInfo.CreateCustomTimeZone("synthetic+7", TimeSpan.FromHours(7), "synthetic+7", "synthetic+7");

    private static ReportItem Item(string? body, params ReportCall[] calls) => new(
        "0123456789abcdef0123456789abcdef", "task-1", "failed", "Flange check", body,
        new DateTimeOffset(2026, 12, 10, 8, 2, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 10, 8, 3, 0, TimeSpan.Zero),
        "inventor-2027-1", calls, CallsTruncated: false);

    [Fact]
    public void Fields_map_and_the_documents_are_the_ones_the_recorded_writes_ran_on()
    {
        var report = IptReportAdapter.ToAgentReport(Item("## Done",
            new ReportCall("inventor_extrude", "Bracket.ipt", new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero), false),
            new ReportCall("inventor_fillet", "Bracket.ipt", null, false),
            new ReportCall("inventor_place_occurrence", "Frame.iam", null, false),
            new ReportCall("inventor_send_code", null, null, true)), Plus7);

        Assert.Equal("0123456789abcdef0123456789abcdef", report.ReportId);
        Assert.Equal("task-1", report.TaskId);
        Assert.Equal("failed", report.Outcome);
        Assert.Equal("Flange check", report.Summary);
        Assert.Equal("2026-12-10T08:02:00.0000000Z", report.CreatedUtc);
        Assert.Equal("2026-12-10T08:03:00.0000000Z", report.UpdatedUtc);
        Assert.Equal("inventor-2027-1", report.Source.TargetId);
        Assert.Equal(new[] { "Bracket.ipt", "Frame.iam" }, report.Documents.Select(d => d.Title));
        Assert.Equal(new[] { "d1", "d2" }, report.Documents.Select(d => d.Ref));
        Assert.Empty(report.Links);   // ipt-mcp saves no links

        // "Open document" lists the report while either document is active (the add-in pushes the title).
        Assert.True(ReportPresentationText.Matches(report, new ActiveDocumentIdentity { Token = "Frame.iam", Title = "Frame.iam" }));
        Assert.False(ReportPresentationText.Matches(report, new ActiveDocumentIdentity { Token = "Part1", Title = "Part1" }));
    }

    [Fact]
    public void Recorded_writes_follow_the_body_as_a_section_in_local_time()
    {
        var report = IptReportAdapter.ToAgentReport(Item("## Done\n- **Flange** 8 mm\n",
            new ReportCall("inventor_extrude", "Bracket_[v2].ipt", new DateTimeOffset(2026, 12, 10, 8, 0, 5, TimeSpan.Zero), false),
            new ReportCall("inventor_send_code", null, null, true)), Plus7);

        Assert.StartsWith("## Done\n- **Flange** 8 mm\n\n---\n\n### Recorded writes \\(2\\)\n\n", report.Body);
        Assert.Contains("- `inventor_extrude` · Bracket\\_\\[v2\\].ipt · 15:00:05\n", report.Body);
        Assert.EndsWith("- `inventor_send_code` · *script; may not have changed the model*", report.Body);

        var text = MarkdownLiteParser.Parse(report.Body, ReportParseMode.Stored).ToPlainText();
        Assert.Single(MarkdownLiteParser.Parse(report.Body, ReportParseMode.Stored).Blocks, b => b.Kind == MarkdownBlockKind.Heading && b.Level == 3);
        Assert.Contains("Recorded writes (2)", text);
        Assert.Contains("inventor_extrude · Bracket_[v2].ipt · 15:00:05", text);   // escapes render as the title
        Assert.DoesNotContain("**", text);
    }

    [Fact]
    public void A_report_without_recorded_writes_keeps_its_body_and_names_no_document()
    {
        var report = IptReportAdapter.ToAgentReport(Item("Checked the model.  \n"), Plus7);
        Assert.Equal("Checked the model.", report.Body);
        Assert.Empty(report.Documents);
        // Tied to no document: never shown as another document's, so "Open document" always lists it.
        Assert.True(ReportPresentationText.Matches(report, new ActiveDocumentIdentity { Token = "Part1" }));
        Assert.True(ReportPresentationText.Matches(report, null!));
        Assert.Equal("", IptReportAdapter.ToAgentReport(Item(null), Plus7).Body);

        var truncated = Item(null) with { CallsTruncated = true };
        var body = IptReportAdapter.ToAgentReport(truncated, Plus7).Body;
        Assert.Equal("### Recorded writes \\(0\\)\n\n\n*More writes ran than were recorded.*", body);
    }
}
