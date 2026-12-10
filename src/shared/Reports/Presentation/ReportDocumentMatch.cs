#nullable disable
using System;
using Bimwright.Ipt.Shared.Reports.Model;

namespace Bimwright.Ipt.Shared.Reports.Presentation
{
    public sealed class ActiveDocumentIdentity
    {
        /// <summary>The document's identity (ipt-mcp: its title, which recorded writes name).</summary>
        public string Token { get; set; }
        /// <summary>Full file path; null for an unsaved document.</summary>
        public string Path { get; set; }
        public string Title { get; set; }
    }

    public static class ReportDocumentMatch
    {
        /// <summary>Same open document (ipt-mcp: the same title), or the same saved file reopened later.</summary>
        public static bool Matches(ReportDocument doc, ActiveDocumentIdentity active)
        {
            if (doc == null || active == null) return false;
            return (doc.Token != null && string.Equals(doc.Token, active.Token, StringComparison.Ordinal))
                || (!string.IsNullOrEmpty(doc.Path) && string.Equals(doc.Path, active.Path, StringComparison.OrdinalIgnoreCase));
        }
    }
}
