#nullable disable
using System;
using System.Globalization;
using System.Linq;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Reports.Model;

namespace Bimwright.Ipt.Shared.Reports.Presentation
{
    internal static class ReportPresentationText
    {
        public static string Outcome(string outcome)
        {
            switch (outcome)
            {
                case "completed": return L.T("reports.outcome.completed");
                case "failed": return L.T("reports.outcome.failed");
                case "cancelled": return L.T("reports.outcome.cancelled");
                default: return outcome ?? "";
            }
        }
        public static string Time(string createdUtc, DateTime now)
        {
            if (!DateTimeOffset.TryParse(createdUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)) return "";
            var local = value.LocalDateTime;
            var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (local.Date == now.Date) return L.T("reports.time.today", ("time", time));
            if (local.Date == now.Date.AddDays(-1)) return L.T("reports.time.yesterday", ("time", time));
            return local.ToString(L.T("reports.format.date") + " HH:mm", CultureInfo.InvariantCulture);
        }
        /// <summary>
        /// The report is about the active document. ipt-mcp: a report that names no document (no write recorded one)
        /// is never another document's, so "Open document" always lists it.
        /// </summary>
        public static bool Matches(AgentReport report, ActiveDocumentIdentity active) =>
            report.Documents == null || report.Documents.Count == 0
                || report.Documents.Any(d => ReportDocumentMatch.Matches(d, active));
        public static string DrawingName(AgentReport report) => report.Documents?.FirstOrDefault()?.Title ?? "";
    }
}
