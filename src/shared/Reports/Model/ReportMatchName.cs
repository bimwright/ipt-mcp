#nullable disable
using System;
using System.IO;

namespace Bimwright.Ipt.Shared.Reports.Model
{
    /// <summary>
    /// Host-free document filename normalization for matching imported reports across machines (BW-REPORT-001 RC-MAT-03).
    /// Strips whitespace and known Autodesk model/drawing extensions so matching stays case-insensitive regardless of
    /// OS extension visibility settings.
    /// </summary>
    public static class ReportMatchName
    {
        private static readonly string[] Extensions =
        {
            ".rvt", ".rfa", ".rte", ".dwg", ".nwd", ".nwf", ".nwc", ".ipt", ".iam", ".idw"
        };

        /// <summary>Derives a normalized match name from a document title and optional path.</summary>
        public static string ForDocument(string title, string path = null)
        {
            var fromPath = FileNameFromPath(path);
            if (!string.IsNullOrEmpty(fromPath)) return Normalize(fromPath);
            return Normalize(SafeTitle(title));
        }

        /// <summary>
        /// Strips local directory segments when <paramref name="title"/> is a full path,
        /// preventing local paths from leaking into exported <c>.bwreport</c> files (RC-SHR-03, RC-MAT-03).
        /// </summary>
        public static string SafeTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var trimmed = title.Trim();
            if (LooksLikePath(trimmed))
            {
                var file = FileNameFromPath(trimmed);
                return string.IsNullOrEmpty(file) ? null : file;
            }
            return trimmed;
        }

        private static bool LooksLikePath(string value) =>
            value.IndexOf('\\') >= 0 || value.IndexOf('/') >= 0
            || (value.Length >= 2 && value[1] == ':' && ((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')));

        /// <summary>Trims whitespace and strips a trailing Autodesk extension when present.</summary>
        public static string Normalize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var value = name.Trim();
            for (var i = 0; i < Extensions.Length; i++)
            {
                var ext = Extensions[i];
                if (value.Length > ext.Length && value.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    value = value.Substring(0, value.Length - ext.Length).TrimEnd();
                    break;
                }
            }
            return value.Length == 0 ? null : value;
        }

        /// <summary>Case-insensitive comparison of two normalized document names.</summary>
        public static bool Same(string left, string right)
        {
            var a = Normalize(left);
            var b = Normalize(right);
            return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string FileNameFromPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var trimmed = path.Trim();
            if (trimmed.IndexOf("://", StringComparison.Ordinal) >= 0) return null;
            var cleaned = trimmed.TrimEnd('\\', '/');
            if (cleaned.Length == 0) return null;
            if (cleaned.Length == 2 && cleaned[1] == ':') return null;
            if (cleaned.StartsWith(@"\\", StringComparison.Ordinal) && cleaned.IndexOf('\\', 2) < 0) return null;
            try
            {
                var file = Path.GetFileName(cleaned);
                return string.IsNullOrWhiteSpace(file) ? null : file;
            }
            catch (ArgumentException) { return null; }
        }
    }
}
