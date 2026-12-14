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
        /// <summary>Normalized model filename for matching imported reports in the Open document filter (RC-MAT-03).</summary>
        public string MatchName { get; set; }
    }

    public static class ReportDocumentMatch
    {
        /// <summary>
        /// Local report: same open document (same title) or same saved file reopened later.
        /// Imported report (no token and no path): normalized model filename match for the Open document filter (RC-MAT-03).
        /// </summary>
        public static bool Matches(ReportDocument doc, ActiveDocumentIdentity active)
        {
            if (doc == null || active == null) return false;
            if (doc.Token != null || !string.IsNullOrEmpty(doc.Path))
                return (doc.Token != null && string.Equals(doc.Token, active.Token, StringComparison.Ordinal))
                    || (!string.IsNullOrEmpty(doc.Path) && string.Equals(doc.Path, active.Path, StringComparison.OrdinalIgnoreCase));
            var docName = string.IsNullOrWhiteSpace(doc.MatchName) ? doc.Title : doc.MatchName;
            var activeName = string.IsNullOrWhiteSpace(active.MatchName) ? ReportMatchName.ForDocument(active.Title, active.Path) : active.MatchName;
            return ReportMatchName.Same(docName, activeName);
        }
    }
}
