#nullable disable
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Bimwright.Ipt.Shared.Reports.Model
{
    public sealed class AgentReport
    {
        [JsonProperty("schema_version")]
        public int SchemaVersion { get; set; } = 1;
        [JsonProperty("report_id")]
        public string ReportId { get; set; }
        [JsonProperty("task_id")]
        public string TaskId { get; set; }
        [JsonProperty("outcome")]
        public string Outcome { get; set; }
        [JsonProperty("summary")]
        public string Summary { get; set; }
        [JsonProperty("body")]
        public string Body { get; set; }
        [JsonProperty("created_utc")]
        public string CreatedUtc { get; set; }
        [JsonProperty("updated_utc")]
        public string UpdatedUtc { get; set; }
        [JsonProperty("source")]
        public ReportSource Source { get; set; }
        [JsonProperty("documents")]
        public List<ReportDocument> Documents { get; set; } = new List<ReportDocument>();
        [JsonProperty("links")]
        public List<ReportLink> Links { get; set; } = new List<ReportLink>();
        [JsonProperty("changes", NullValueHandling = NullValueHandling.Ignore)]
        public ReportChanges Changes { get; set; }
        /// <summary>Present only on reports imported from a .bwreport file; local reports omit it (RC-SHR-04).</summary>
        [JsonProperty("share", NullValueHandling = NullValueHandling.Ignore)]
        public ReportShare Share { get; set; }
        /// <summary>Unmodified agent-written body (without the adapter's appended Recorded writes section) for RC-SHR-03 export.</summary>
        [JsonIgnore]
        public string RawBody { get; set; }
        [JsonIgnore]
        public bool HasRawBody { get; set; }
    }

    public sealed class ReportShare
    {
        [JsonProperty("source_product")]
        public string SourceProduct { get; set; }
        [JsonProperty("source_report_id")]
        public string SourceReportId { get; set; }
        [JsonProperty("shared_by", NullValueHandling = NullValueHandling.Ignore)]
        public string SharedBy { get; set; }
        [JsonProperty("shared_note", NullValueHandling = NullValueHandling.Ignore)]
        public string SharedNote { get; set; }
        [JsonProperty("exported_utc", NullValueHandling = NullValueHandling.Ignore)]
        public string ExportedUtc { get; set; }
        [JsonProperty("imported_utc")]
        public string ImportedUtc { get; set; }
    }

    /// <summary>Why a .bwreport export or import failed (BW-REPORT-001 RC-SHR-05, RC-SEC).</summary>
    public enum ReportShareError { None, TooLarge, InvalidFormat, WrongProduct, NewerVersion, Invalid, ReadFailed, WriteFailed }

    /// <summary>Result of importing one .bwreport file through the runtime.</summary>
    public sealed class ReportImportOutcome
    {
        public string ReportId { get; set; }
        public bool Replaced { get; set; }
        public ReportShareError Error { get; set; }
        public string SourceHost { get; set; }
    }

    public sealed class ReportSource
    {
        /// <summary>One gateway process; the same task_id from another gateway never replaces this report.</summary>
        [JsonProperty("client_session", NullValueHandling = NullValueHandling.Ignore)]
        public string ClientSession { get; set; }
        public static string TaskKey(string taskId, string session) => session == null ? "process:" + taskId : "client:" + session + ":" + taskId;
        [JsonProperty("target_id")]
        public string TargetId { get; set; }
        [JsonProperty("pid")]
        public int Pid { get; set; }
        [JsonProperty("process_start_utc")]
        public string ProcessStartUtc { get; set; }
    }
}
