#nullable disable
using System;
using System.Collections.Generic;
using Bimwright.Ipt.Shared.Reports.Model;

namespace Bimwright.Ipt.Shared.Reports.Presentation
{
    public interface IReportsRuntime
    {
        IReadOnlyList<AgentReport> LoadReports();
        void DeleteReport(string reportId);
        event EventHandler ReportsChanged;
        ActiveDocumentIdentity ActiveDocument { get; }
        bool IsDocumentOpen(ReportDocument document);
        event EventHandler ActiveDocumentChanged;
        /// <summary>Queues <paramref name="action"/> on the UI thread; false when it was not queued (the dispatcher is shutting down).</summary>
        bool Post(Action action);
        bool CopyText(string text);
        DateTime Now { get; }
        TimeZoneInfo LocalTimeZone { get; }
        ReportHostStatus HostStatus { get; }
        event EventHandler HostStatusChanged;
        /// <summary>Reads, validates and stores one .bwreport file under reports\imported\ (called off the UI thread).</summary>
        ReportImportOutcome ImportReport(string path);
        /// <summary>Cleans, validates and writes one report as a .bwreport file (called off the UI thread).</summary>
        ReportShareError ExportReport(AgentReport report, string sharedBy, string note, string path);
        /// <summary>Suggested .bwreport file name for <paramref name="report"/> (RC-SHR-02).</summary>
        string ShareFileName(AgentReport report);
        /// <summary>Remembered "From" name for the Share dialog; blank by default (RC-UI-01).</summary>
        string SharedBy { get; }
        /// <summary>Saves the "From" name after a successful export (blank clears it).</summary>
        void RememberSharedBy(string name);
    }
}
