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
    }
}
