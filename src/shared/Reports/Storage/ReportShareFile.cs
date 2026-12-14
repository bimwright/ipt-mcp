#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Reports.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Reports.Storage
{
    public sealed class ReportExportResult
    {
        public byte[] Bytes { get; set; }
        public string SuggestedFileName { get; set; }
        public ReportShareError Error { get; set; }
        public string Detail { get; set; }
    }

    public sealed class ReportImportResult
    {
        public AgentReport Report { get; set; }
        public ReportShareError Error { get; set; }
        public string SourceHost { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Portable <c>.bwreport</c> packages for Autodesk Inventor (BW-REPORT-001 RC-SHR-01..05, RC-SEC-01..03).
    /// Export keeps only the agent-written body (no adapter-appended Recorded writes section), document names
    /// derived from recorded calls (without local tokens/paths), empty links, null source and null changes.
    /// </summary>
    public static class ReportShareFile
    {
        public const string Format = "bimwright-report";
        public const int FormatVersion = 1;
        public const int SchemaVersion = 1;
        public const string Product = "ipt-mcp";
        public const string Extension = ".bwreport";
        public const long MaxBytes = 2L * 1024 * 1024;
        public const int MaxDepth = 32;
        public const int SharedByLength = 80;
        public const int SharedNoteLength = 500;
        public const int MaxDocuments = 32;
        public const int MaxDocumentNameLength = 260;

        private static readonly Dictionary<string, string> Hosts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["rvt-mcp"] = "Revit",
            ["dwg-mcp"] = "AutoCAD",
            ["nwd-mcp"] = "Navisworks",
            ["ipt-mcp"] = "Inventor"
        };

        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        // Structured secret masking for report prose (matches rvt-mcp / dwg-mcp): avoids LongSecret corrupting
        // legitimate PascalCase CAD identifiers, file paths, or formulas and avoids shrinking over-limit inputs.
        private static readonly Regex BearerSecret = new Regex(
            @"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]{8,}",
            RegexOptions.Compiled);
        private static readonly Regex PrefixedTokenSecret = new Regex(
            @"(?:\bsk-[A-Za-z0-9_\-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b|-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex KeyValueSecret = new Regex(
            @"(?i)\b(auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|secret|client[_-]?secret|authorization|token)\b['""]?\s*[:=]\s*['""]?[^'""\s,;}]+['""]?",
            RegexOptions.Compiled);

        /// <summary>Cleans, masks, validates and packs one Inventor report into a .bwreport file (RC-SHR-01..03).</summary>
        public static ReportExportResult Export(AgentReport report, string sharedBy, string sharedNote, DateTime utcNow)
        {
            if (report == null) return new ReportExportResult { Error = ReportShareError.Invalid, Detail = "report is missing." };
            var maskedBy = Clean(sharedBy == null ? null : MaskSecretText(sharedBy));
            var maskedNote = Clean(sharedNote == null ? null : MaskSecretText(sharedNote));
            var sourceReportId = !string.IsNullOrWhiteSpace(report.Share?.SourceReportId)
                ? report.Share.SourceReportId
                : report.ReportId;
            var rawBody = report.HasRawBody ? report.RawBody : report.Body;
            var copy = new AgentReport
            {
                SchemaVersion = SchemaVersion,
                ReportId = sourceReportId,
                TaskId = report.TaskId,
                Outcome = report.Outcome,
                Summary = MaskSecretText(report.Summary ?? ""),
                Body = MaskBody(rawBody),
                CreatedUtc = report.CreatedUtc,
                UpdatedUtc = report.UpdatedUtc,
                Source = null,
                Documents = (report.Documents ?? new List<ReportDocument>()).Where(d => d != null).Select(d => new ReportDocument
                {
                    Ref = d.Ref,
                    Title = ReportMatchName.SafeTitle(d.Title),
                    MatchName = string.IsNullOrWhiteSpace(d.MatchName)
                        ? ReportMatchName.ForDocument(d.Title, d.Path)
                        : ReportMatchName.ForDocument(d.MatchName)
                }).ToList(),
                Links = new List<ReportLink>(),
                Changes = null,
                Share = null
            };

            var invalid = Validate(copy, maskedBy, maskedNote);
            if (invalid != null) return new ReportExportResult { Error = ReportShareError.Invalid, Detail = invalid };

            var docs = new JArray();
            foreach (var doc in copy.Documents)
            {
                var docObj = new JObject { ["ref"] = doc.Ref };
                if (doc.Title != null) docObj["title"] = doc.Title;
                if (doc.MatchName != null) docObj["match_name"] = doc.MatchName;
                docs.Add(docObj);
            }

            var reportJson = new JObject
            {
                ["schema_version"] = SchemaVersion,
                ["report_id"] = copy.ReportId,
                ["task_id"] = copy.TaskId,
                ["outcome"] = copy.Outcome,
                ["summary"] = copy.Summary,
                ["body"] = copy.Body == null ? (JToken)JValue.CreateNull() : copy.Body,
                ["created_utc"] = copy.CreatedUtc,
                ["updated_utc"] = copy.UpdatedUtc == null ? (JToken)JValue.CreateNull() : copy.UpdatedUtc,
                ["source"] = JValue.CreateNull(),
                ["documents"] = docs,
                ["links"] = new JArray(),
                ["changes"] = JValue.CreateNull()
            };

            var envelope = new JObject
            {
                ["format"] = Format,
                ["format_version"] = FormatVersion,
                ["product"] = Product,
                ["exported_utc"] = FormatUtc(utcNow),
                ["shared_by"] = maskedBy == null ? (JToken)JValue.CreateNull() : maskedBy,
                ["shared_note"] = maskedNote == null ? (JToken)JValue.CreateNull() : maskedNote,
                ["report"] = reportJson
            };

            var bytes = new UTF8Encoding(false).GetBytes(envelope.ToString(Formatting.Indented, Array.Empty<JsonConverter>()));
            if (bytes.LongLength > MaxBytes)
                return new ReportExportResult { Error = ReportShareError.TooLarge, Detail = "shared report exceeds 2 MiB." };

            return new ReportExportResult
            {
                Bytes = bytes,
                SuggestedFileName = FileName(copy.Summary, utcNow.ToLocalTime()),
                Error = ReportShareError.None
            };
        }

        /// <summary>Checks file size before reading (RC-SEC-01), then parses and validates the package.</summary>
        public static ReportImportResult Read(string path, DateTime utcNow)
        {
            if (string.IsNullOrWhiteSpace(path)) return Fail(ReportShareError.ReadFailed);
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.CanSeek && stream.Length > MaxBytes) return Fail(ReportShareError.TooLarge);
                    using (var buffer = new MemoryStream())
                    {
                        var chunk = new byte[16384];
                        long total = 0;
                        int read;
                        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            total += read;
                            if (total > MaxBytes) return Fail(ReportShareError.TooLarge);
                            buffer.Write(chunk, 0, read);
                        }
                        return Parse(buffer.ToArray(), utcNow);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException
                || ex is ArgumentException || ex is NotSupportedException)
            {
                return Fail(ReportShareError.ReadFailed, ex.Message);
            }
        }

        /// <summary>Checks a file's bytes and returns the report to store (RC-SEC-01..03, RC-SHR-05).</summary>
        public static ReportImportResult Parse(byte[] bytes, DateTime utcNow)
        {
            if (bytes == null) return Fail(ReportShareError.InvalidFormat);
            if (bytes.LongLength > MaxBytes) return Fail(ReportShareError.TooLarge);
            JObject root;
            try
            {
                var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                var text = new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
                using (var reader = new JsonTextReader(new StringReader(text))
                    { DateParseHandling = DateParseHandling.None, MaxDepth = MaxDepth })
                {
                    if (!(JToken.ReadFrom(reader) is JObject obj)) return Fail(ReportShareError.InvalidFormat);
                    while (reader.Read())
                        if (reader.TokenType != JsonToken.Comment) return Fail(ReportShareError.InvalidFormat);
                    root = obj;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is DecoderFallbackException || ex is ArgumentException)
            {
                return Fail(ReportShareError.InvalidFormat);
            }

            if (Str(root, "format") != Format) return Fail(ReportShareError.InvalidFormat);
            var version = Version(root["format_version"]);
            if (version == null || version < 1) return Fail(ReportShareError.InvalidFormat);
            if (version > FormatVersion) return Fail(ReportShareError.NewerVersion);
            var product = Str(root, "product");
            if (product == null || !Hosts.TryGetValue(product, out var host)) return Fail(ReportShareError.InvalidFormat);
            if (product != Product) return new ReportImportResult { Error = ReportShareError.WrongProduct, SourceHost = host };
            if (!(root["report"] is JObject reportJson)) return Fail(ReportShareError.InvalidFormat);
            var schema = Version(reportJson["schema_version"]);
            if (schema == null || schema < 1) return Fail(ReportShareError.InvalidFormat);
            if (schema > SchemaVersion) return Fail(ReportShareError.NewerVersion);
            if (!IsOptionalString(root["shared_by"]) || !IsOptionalString(root["shared_note"]) || !IsOptionalString(root["exported_utc"]))
                return Fail(ReportShareError.InvalidFormat);

            if (!TryReadReport(reportJson, out var report))
                return Fail(ReportShareError.InvalidFormat);

            var sharedBy = Str(root, "shared_by");
            var sharedNote = Str(root, "shared_note");
            var invalid = Validate(report, sharedBy, sharedNote);
            if (invalid != null) return Fail(ReportShareError.Invalid, invalid);

            // Strip any local tokens/paths/links/changes/source regardless of what the untrusted file carried.
            foreach (var document in report.Documents)
            {
                document.Token = null;
                document.Path = null;
                document.MatchName = string.IsNullOrWhiteSpace(document.MatchName)
                    ? ReportMatchName.Normalize(document.Title)
                    : document.MatchName.Trim();
            }
            report.Links = new List<ReportLink>();
            report.Changes = null;
            report.Source = null;
            report.HasRawBody = true;
            report.RawBody = report.Body;
            report.Share = new ReportShare
            {
                SourceProduct = product,
                SourceReportId = report.ReportId,
                SharedBy = Clean(sharedBy),
                SharedNote = Clean(sharedNote),
                ExportedUtc = Str(root, "exported_utc"),
                ImportedUtc = FormatUtc(utcNow)
            };
            return new ReportImportResult { Report = report };
        }

        /// <summary>
        /// Strict typed read of the inner report object (RC-SEC-02: rejects type coercion such as numbers/bools in string fields).
        /// </summary>
        internal static bool TryReadReport(JObject obj, out AgentReport report)
        {
            report = null;
            if (obj == null) return false;
            if (!IsOptionalString(obj["report_id"]) || !IsOptionalString(obj["task_id"])
                || !IsOptionalString(obj["outcome"]) || !IsOptionalString(obj["summary"])
                || !IsOptionalString(obj["body"]) || !IsOptionalString(obj["created_utc"])
                || !IsOptionalString(obj["updated_utc"]))
                return false;

            var documents = new List<ReportDocument>();
            var docsToken = obj["documents"];
            if (docsToken != null && docsToken.Type != JTokenType.Null)
            {
                if (!(docsToken is JArray docArray)) return false;
                foreach (var entry in docArray)
                {
                    if (!(entry is JObject d)) return false;
                    if (!IsOptionalString(d["ref"]) || !IsOptionalString(d["title"]) || !IsOptionalString(d["match_name"]))
                        return false;
                    documents.Add(new ReportDocument
                    {
                        Ref = Str(d, "ref"),
                        Title = Str(d, "title"),
                        MatchName = Str(d, "match_name")
                    });
                }
            }

            var links = new List<ReportLink>();
            var linksToken = obj["links"];
            if (linksToken != null && linksToken.Type != JTokenType.Null)
            {
                if (!(linksToken is JArray linkArray)) return false;
                foreach (var entry in linkArray)
                {
                    if (!(entry is JObject l)) return false;
                    if (!IsOptionalString(l["label"]) || !IsOptionalString(l["doc"])) return false;
                    links.Add(new ReportLink { Label = Str(l, "label"), Doc = Str(l, "doc") });
                }
            }

            report = new AgentReport
            {
                SchemaVersion = SchemaVersion,
                ReportId = Str(obj, "report_id"),
                TaskId = Str(obj, "task_id"),
                Outcome = Str(obj, "outcome"),
                Summary = Str(obj, "summary"),
                Body = Str(obj, "body"),
                CreatedUtc = Str(obj, "created_utc"),
                UpdatedUtc = Str(obj, "updated_utc"),
                Documents = documents,
                Links = links
            };
            return true;
        }

        /// <summary>
        /// The limits both export and import check (RC-SEC-03). Null when the report passes.
        /// </summary>
        public static string Validate(AgentReport report, string sharedBy, string sharedNote)
        {
            if (report == null) return "report is missing.";
            if (report.ReportId == null || report.ReportId.Length != 32 || !report.ReportId.All(IsAsciiHex))
                return "report_id must be 32 hexadecimal characters.";
            var basic = ReportLimits.Validate(
                report.TaskId == null ? null : new JValue(report.TaskId),
                report.Outcome == null ? null : new JValue(report.Outcome),
                report.Summary == null ? null : new JValue(report.Summary),
                report.Body);
            if (basic != null) return basic;
            if (string.IsNullOrWhiteSpace(report.CreatedUtc)) return "created_utc is required.";
            if (sharedBy != null && (sharedBy.Length > SharedByLength || !IsSingleLine(sharedBy)))
                return "shared_by must be one line of at most 80 characters.";
            if (sharedNote != null && sharedNote.Length > SharedNoteLength) return "shared_note must not exceed 500 characters.";

            var documents = report.Documents ?? new List<ReportDocument>();
            if (documents.Count > MaxDocuments) return "a report must not name more than 32 documents.";
            var refs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var document in documents)
            {
                if (document == null || string.IsNullOrEmpty(document.Ref) || !refs.Add(document.Ref))
                    return "every document needs a unique ref.";
                if (document.Title != null && (document.Title.Length > MaxDocumentNameLength || !IsSingleLine(document.Title)))
                    return "document title must be one line of at most 260 characters.";
                if (document.MatchName != null && (document.MatchName.Length > MaxDocumentNameLength || !IsSingleLine(document.MatchName)))
                    return "document match_name must be one line of at most 260 characters.";
            }

            var links = report.Links ?? new List<ReportLink>();
            if (links.Count > ReportLimits.Links) return "a report must not have more than 300 links.";
            foreach (var link in links)
                if (link == null || link.Doc == null || !refs.Contains(link.Doc))
                    return "every link must point at a document of the report.";
            return null;
        }

        /// <summary><c>yyyy-MM-dd_&lt;slug&gt;.bwreport</c>, masked and safe as a Windows file name (RC-SHR-02, RC-SHR-03).</summary>
        public static string FileName(string summary, DateTime localDate)
        {
            var masked = MaskSecretText(summary ?? "");
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var builder = new StringBuilder();
            foreach (var c in masked)
                builder.Append(invalid.Contains(c) || char.IsControl(c) ? ' ' : c);
            var slug = string.Join(" ", builder.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            if (slug.Length > 60)
                slug = slug.Substring(0, char.IsHighSurrogate(slug[59]) ? 59 : 60);
            slug = slug.Trim(' ', '.');
            var stem = slug.Split('.')[0].Trim();
            if (slug.Length == 0 || ReservedNames.Contains(stem)) slug = "agent-report";
            return localDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "_" + slug + Extension;
        }

        internal static string MaskSecretText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text = BearerSecret.Replace(text, "Bearer [REDACTED]");
            text = PrefixedTokenSecret.Replace(text, "[REDACTED]");
            return KeyValueSecret.Replace(text, match => match.Groups[1].Value + "=[REDACTED]");
        }

        internal static string MaskBody(string body) =>
            body == null ? null : MaskSecretText(body).Replace("[REDACTED](", @"\[REDACTED\](");

        internal static string FormatUtc(DateTime utc) =>
            utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

        private static bool IsAsciiHex(char c) =>
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

        private static bool IsSingleLine(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (char.IsControl(c) || c == '\u2028' || c == '\u2029' || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
                    return false;
            }
            return true;
        }

        private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string Str(JObject obj, string key) =>
            obj[key] is JValue value && value.Type == JTokenType.String ? (string)value : null;

        private static bool IsOptionalString(JToken token) =>
            token == null || token.Type == JTokenType.Null || token.Type == JTokenType.String;

        private static long? Version(JToken token)
        {
            if (token == null || token.Type != JTokenType.Integer) return null;
            var text = token.ToString(Formatting.None, Array.Empty<JsonConverter>());
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return number;
            return text.StartsWith("-", StringComparison.Ordinal) ? 0 : long.MaxValue;
        }

        private static ReportImportResult Fail(ReportShareError error, string detail = null) =>
            new ReportImportResult { Error = error, Detail = detail };
    }
}
