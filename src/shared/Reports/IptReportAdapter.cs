#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Reports.Model;

namespace Bimwright.Ipt.Shared.Reports
{
    /// <summary>
    /// Maps a report the ipt-mcp server saved (one JSON file, read by <see cref="ReportFiles"/>) onto the model the
    /// shared Reports window shows (dwg-mcp's <see cref="AgentReport"/>). Host-free. The report's documents are the
    /// ones its recorded writes ran on, so the window can filter by the active document (a report without one is
    /// always listed); the recorded writes are appended to the body as a section, because ipt-mcp records
    /// tool calls rather than entity changes.
    /// </summary>
    public static class IptReportAdapter
    {
        public static AgentReport ToAgentReport(ReportItem item, TimeZoneInfo zone = null)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            var titles = item.Calls.Select(call => call.DocumentTitle).Where(title => !string.IsNullOrWhiteSpace(title))
                .Distinct(StringComparer.Ordinal).ToList();
            return new AgentReport
            {
                ReportId = item.ReportId,
                TaskId = item.TaskId,
                Outcome = item.Outcome,
                Summary = item.Summary,
                Body = BodyWithRecordedWrites(item, zone ?? TimeZoneInfo.Local),
                RawBody = item.Body,
                HasRawBody = true,
                CreatedUtc = Utc(item.CreatedUtc),
                UpdatedUtc = Utc(item.UpdatedUtc ?? item.CreatedUtc),
                Source = new ReportSource { TargetId = item.TargetId },
                Documents = titles.Select((title, i) => new ReportDocument
                {
                    Ref = "d" + (i + 1).ToString(CultureInfo.InvariantCulture), Token = title, Title = title,
                    MatchName = ReportMatchName.ForDocument(title)
                }).ToList(),
            };
        }

        /// <summary>The agent's body, then "Recorded writes" when the report recorded any.</summary>
        public static string BodyWithRecordedWrites(ReportItem item, TimeZoneInfo zone)
        {
            var body = item.Body?.TrimEnd() ?? "";
            if (item.Calls.Count == 0 && !item.CallsTruncated) return body;
            var text = new StringBuilder(body);
            if (text.Length > 0) text.Append("\n\n---\n\n");
            text.Append("### ").Append(Escape(L.T("reports.calls", ("count", item.Calls.Count)))).Append("\n\n");
            foreach (var call in item.Calls)
            {
                text.Append("- `").Append(call.Tool.Replace("`", "")).Append('`');
                if (!string.IsNullOrWhiteSpace(call.DocumentTitle)) text.Append(" · ").Append(Escape(call.DocumentTitle));
                if (call.Utc.HasValue)
                    text.Append(" · ").Append(TimeZoneInfo.ConvertTime(call.Utc.Value, zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                if (call.UnconfirmedChange) text.Append(" · *").Append(Escape(L.T("reports.calls.unconfirmed"))).Append('*');
                text.Append('\n');
            }
            if (item.CallsTruncated) text.Append("\n*").Append(Escape(L.T("reports.calls.truncated"))).Append("*\n");
            return text.ToString().TrimEnd();
        }

        private static string Utc(DateTimeOffset? value) =>
            value?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);

        /// <summary>Text the window shows as written: Markdown punctuation is escaped.</summary>
        internal static string Escape(string text)
        {
            var result = new StringBuilder(text.Length);
            foreach (var c in text.Replace('\r', ' ').Replace('\n', ' '))
            {
                if ("\\`*_[]()#|<>!~".IndexOf(c) >= 0) result.Append('\\');
                result.Append(c);
            }
            return result.ToString();
        }
    }
}
