using System;
using System.Globalization;
using System.IO;
using Bimwright.Ipt.Shared.Localization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Views.Toast;

/// <summary>What the listener knows about one finished command (built in <c>HandleLine</c>).</summary>
public sealed record ToastEvent(
    string Command,
    bool Ok,
    JToken? Data,
    string? ErrorCode,
    string? ErrorMessage,
    long DurationMs,
    bool? HandlerIsReadOnly,
    string? ToolName = null,
    string? Toolset = null,
    string? Description = null,
    int? TimeoutMs = null);

/// <summary>Display copy for one toast.</summary>
public sealed record ToastModel(
    string Command,
    string Title,
    string Category,
    string Summary,
    string Detail,
    string? ThumbnailPath,
    ToolActivityKind Kind,
    bool Success,
    long DurationMs)
{
    /// <summary>Only set for an explicit agent-reported result, never inferred from activity.</summary>
    public string? TaskId { get; init; }

    /// <summary>The agent-reported outcome (completed, failed, cancelled); null for tool results.</summary>
    public string? Outcome { get; init; }

    /// <summary>The saved report the server named (32 hex digits); its card row opens it. Null when unknown.</summary>
    public string? ReportId { get; init; }
}

/// <summary>Turns an Inventor command result into toast copy. Cheap: never serializes large payloads.</summary>
public static class ToastContentBuilder
{
    public const int SummaryMax = 120;
    public const int DetailMax = 100;
    private const int PreviewChars = 400;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static ToastModel Build(ToastEvent e)
    {
        var command = e.Command == null || e.Command.Trim().Length == 0 ? "unknown" : e.Command;
        var kind = ToolActivityClassifier.Classify(command, e.HandlerIsReadOnly);
        var data = e.Data as JObject;
        if (e.Ok && command == "report_task_result" && Str(data, "task_id") is { } taskId)
        {
            var outcome = Str(data, "outcome") ?? "failed";
            var title = L.T(outcome == "completed" ? "toast.task.completed" : outcome == "cancelled" ? "toast.task.cancelled" : "toast.task.failed");
            return new ToastModel(command, title, L.T("toast.category.task"),
                Truncate(FirstLine(Str(data, "summary")) ?? L.T("toast.task.noSummary"), SummaryMax),
                Truncate(L.T("toast.task.detail", ("task", taskId)), DetailMax), null,
                ToolActivityKind.Read, outcome != "failed", 0) { TaskId = taskId, Outcome = outcome, ReportId = SavedReportId(data) };
        }
        var softError = SoftError(command, data);
        var success = e.Ok && softError == null;

        string summary, detail;
        string? thumb = null;
        if (success)
        {
            (summary, detail, thumb) = Describe(command, data);
            if (detail.Length == 0 && e.Description != null) detail = e.Description;
        }
        else
        {
            summary = FirstLine(softError ?? e.ErrorMessage) ?? L.T("toast.error.command");
            detail = Str(data?["error"] as JObject, "code") ?? Str(data, "error_code") ?? e.ErrorCode ?? (softError != null ? L.T("toast.error.script") : "ERROR");
        }

        return new ToastModel(
            command,
            ToolNameFormatter.Format(e.ToolName?.StartsWith("inventor_", StringComparison.Ordinal) == true ? e.ToolName.Substring(9) : command),
            ToolActivityClassifier.Category(command, kind, success),
            Truncate(summary, SummaryMax),
            Truncate(detail, DetailMax),
            thumb,
            kind,
            success,
            e.DurationMs);
    }

    /// <summary>A server-saved report id ("N" format GUID, as the report store names files); anything else is null.</summary>
    private static string? SavedReportId(JObject? data)
        => Str(data, "report_id") is { } id && id.Length == 32 && Guid.TryParseExact(id, "N", out _) ? id.ToLowerInvariant() : null;

    /// <summary>
    /// Envelope ok, payload failed: send_code / run_baked_tool <c>"ok": false</c>, or a rolled-back batch.
    /// </summary>
    private static string? SoftError(string command, JObject? data)
    {
        if (data == null) return null;
        if (data["ok"] is JValue { Type: JTokenType.Boolean } ok && !(bool)ok)
            return Str(data["error"] as JObject, "message") ?? Str(data, "message") ?? Preview(data["error"]) ?? L.T("toast.error.tool");
        if (command == "batch_execute" && data["rolled_back"] is JValue { Type: JTokenType.Boolean } rb && (bool)rb)
            return L.T("toast.error.batch");
        return null;
    }

    private static (string Summary, string Detail, string? Thumb) Describe(string command, JObject? data)
    {
        switch (command)
        {
            case "get_document_info":
            {
                var title = Str(data, "title") ?? Str(data, "path");
                if (title != null)
                    return (L.T("toast.document", ("name", FileName(title))),
                        data?["dirty"] is JValue { Type: JTokenType.Boolean } dirty && (bool)dirty ? L.T("toast.document.unsaved") : "", null);
                break;
            }
            case "new_part": case "new_assembly": case "open_document":
                if (Str(data, "title") is { } documentTitle)
                    return (L.T(command == "open_document" ? "toast.opened" : "toast.created", ("name", documentTitle)), "", null);
                break;
            case "set_material":
                if (Str(data, "material_name") is { } material)
                    return (L.T("toast.material", ("name", material)), "", null);
                break;
            case "set_units":
                if (Str(data, "length_unit") is { } unit)
                {
                    if (unit.StartsWith("k", StringComparison.Ordinal) && unit.EndsWith("LengthUnits", StringComparison.Ordinal))
                        unit = unit.Substring(1, unit.Length - 12);
                    return (L.T("toast.units", ("name", L.TOr("toast.unit." + unit, unit))), "", null);
                }
                break;
            case "capture_view":
            case "capture_sheet":
                return Capture(data);
            case "get_drawing_info":
                return (L.T("toast.drawing", ("name", Str(data,"document") ?? ""), ("count", Int(data?["sheets"] as JObject,"total") ?? 0)), "", null);
            case "new_drawing":
                return (L.T(Bool(data, "created") == false ? "toast.reused" : "toast.created", ("name", Str(data,"document") ?? L.T("toast.drawing.fallback"))), L.T("toast.drawing.unsaved"), null);
            case "add_sheet":
                return (L.T(Bool(data, "created") == false ? "toast.sheet.reused" : "toast.sheet.added", ("name", Str(data,"name") ?? "")), Str(data,"code") ?? "", null);
            case "set_title_block":
                return (L.T("toast.updated", ("name", Str(data,"title_block") ?? L.T("toast.titleBlock.fallback"))), Str(data,"sheet") ?? "", null);
            case "add_drawing_view": case "add_section_view": case "edit_drawing_view":
                return (L.T(command == "edit_drawing_view" ? "toast.view.updated" : Bool(data, "created") == false ? "toast.view.reused" : "toast.view.added", ("name", Str(data,"name") ?? "")), L.T("toast.view.scale", ("scale", Num(Dbl(data,"scale"),"0.###"))), null);
            case "add_drawing_dimension": case "add_balloon":
                return (L.T(command == "add_balloon" ? "toast.balloons" : "toast.dimensions", ("created", Int(data,"created_count") ?? 0), ("count", Int(data,"count") ?? 0)), "", null);
            case "export_drawing":
                return (L.T("toast.filesExported", ("count", Int(data,"completed_count") ?? 0)), Str(data,"format") ?? "", null);
            case "add_drawing_note": case "add_drawing_table":
                return (L.T((command == "add_drawing_note" ? "toast.note." : "toast.table.") + (Bool(data, "created") == false ? "reused" : "added"), ("name", Str(data,"name") ?? "")), command == "add_drawing_note" ? Str(data,"kind") ?? "" : Str(data,"title") ?? "", null);
            case "send_code":
                return (Preview(data?["result"]) ?? Preview(data?["stdout"]) ?? L.T("toast.script.finished"), L.T("toast.script.detail"), null);
            case "run_baked_tool":
                return (Preview(data?["result"]) ?? Preview(data?["stdout"]) ?? L.T("toast.baked.finished"), L.T("toast.baked.detail"), null);
            case "batch_execute":
            {
                var n = Int(data, "executed") ?? 0;
                return (L.Count("toast.batch", n), "", null);
            }
            case "check_interference":
            {
                var pairs = Int(data, "count") ?? 0;
                return pairs == 0
                    ? (L.T("toast.interference.none"), "", null)
                    : (L.Count("toast.interference", pairs), L.T("toast.interference.total", ("volume", Num(Dbl(data, "total_volume_mm3"), "0.##"))), null);
            }
            case "get_mass_properties":
            {
                var g = Dbl(data, "mass_g");
                var mass = g >= 1000 ? Num(g / 1000, "0.###") + " kg" : Num(g, "0.###") + " g";
                return (L.T("toast.mass", ("mass", mass)), L.T("toast.mass.volume", ("volume", Num(Dbl(data, "volume_mm3"), "0.##"))), null);
            }
        }

        var file = Str(data, "output_path") ?? Str(data, "path");
        if (file != null) return (L.T("toast.saved", ("name", FileName(file))), "", null);
        var count = Int(data, "count") ?? Int(data, "total");
        if (count != null) return (L.Count("toast.items", count.Value), "", null);
        var name = Str(data, "name") ?? Str(data, "feature_name");
        if (name != null) return (name, "", null);
        if (data != null)
        {
            foreach (var property in data.Properties())
                if (property.Value is JArray items)
                    return ($"{items.Count} {Noun(property.Name)}", "", null);
            foreach (var key in new[] { "count", "total", "affected_count", "created_count", "updated_count", "deleted_count" })
                if (Int(data, key) is { } fieldCount) return ($"{fieldCount} {Noun(key)}", "", null);
        }
        return (Str(data, "message") ?? ToolNameFormatter.Format(command), "", null);
    }

    /// <summary>
    /// The card only ever loads a thumbnail from a local image file: a real, non-UNC path with an image
    /// extension. The path comes from a successful capture_view result, so the handler's path policy has run.
    /// </summary>
    internal static bool IsSafeImagePath(string? path) => ToastThumbnail.PathIfImage(path) != null;

    private static (string Summary, string Detail, string? Thumb) Capture(JObject? data)
    {
        if (data?["captures"] is JArray captures && captures.Count > 0)
        {
            string? latest = null;
            for (var i = captures.Count - 1; i >= 0 && latest == null; i--)
            {
                var shot = captures[i] as JObject;
                latest = ToastThumbnail.PathIfImage(Str(shot, "path") ?? Str(shot, "output_path"));
            }
            return (L.Count("toast.captured", captures.Count),
                latest != null ? L.T("toast.captured.open") : "", latest);
        }
        var w = Int(data, "width");
        var h = Int(data, "height");
        var size = w != null && h != null ? $" · {w.Value}×{h.Value}" : "";
        if (data?["base64"] != null) return (L.T("toast.captured.inline") + size, L.T("toast.captured.inline.detail"), null);

        var path = Str(data, "path") ?? Str(data, "output_path");
        var thumb = ToastThumbnail.PathIfImage(path);
        return (L.T("toast.saved", ("name", FileName(path))) + size, thumb != null ? L.T("toast.captured.open") : "", thumb);
    }

    /// <summary>One short line from a result token, without serializing large arrays/objects.</summary>
    private static string? Preview(JToken? t)
    {
        switch (t)
        {
            case null:
                return null;
            case JValue { Type: JTokenType.Null }:
                return null;
            case JValue { Type: JTokenType.String } s:
                return FirstLine(Head((string?)s));
            case JValue v:
                return Convert.ToString(v.Value, L.NumberCulture);
            case JArray a:
                return L.Count("toast.result.items", a.Count);
            case JObject o:
                return L.Count("toast.result.fields", o.Count);
            default:
                return FirstLine(Head(t.ToString(Formatting.None)));
        }
    }

    private static string? Str(JObject? o, string key) => o?[key] is JValue { Type: JTokenType.String } v ? (string?)v : null;
    private static bool? Bool(JObject? o, string key) => o?[key] is JValue { Type: JTokenType.Boolean } v ? (bool?)v : null;
    private static int? Int(JObject? o, string key)
    {
        if (o?[key] is JValue { Type: JTokenType.Integer } v)
        {
            try { return Convert.ToInt32(v.Value, Inv); }
            catch (OverflowException) { return null; }
        }
        return null;
    }
    private static double Dbl(JObject? o, string key)
        => o?[key] is JValue { Type: JTokenType.Float or JTokenType.Integer } v ? (double)v : 0;
    private static string Num(double d, string format) => d.ToString(format, L.NumberCulture);

    /// <summary>A result field named on the card: its catalog name, or the JSON key in words.</summary>
    private static string Noun(string key) => L.TOr("toast.noun." + key, key.Replace('_', ' '));

    private static string FileName(string? path)
    {
        if (path == null) return L.T("toast.generic.fileFallback");
        try
        {
            var name = Path.GetFileName(path);
            return string.IsNullOrEmpty(name) ? L.T("toast.generic.fileFallback") : name;
        }
        catch
        {
            return L.T("toast.generic.fileFallback");
        }
    }

    private static string? Head(string? s) => s == null ? null : s.Length > PreviewChars ? s.Substring(0, PreviewChars) : s;

    private static string? FirstLine(string? s)
    {
        if (s == null) return null;
        foreach (var raw in s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length > 0) return line;
        }
        return null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";
}
