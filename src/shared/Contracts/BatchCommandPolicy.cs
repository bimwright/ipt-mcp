using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Contracts;

/// <summary>
/// Shared <c>batch_execute</c> command limits and blocklist used by both the server-side preflight
/// (<c>FeatureTools.BatchExecute</c>) and the add-in <c>BatchExecutor</c>.
/// </summary>
public static class BatchCommandPolicy
{
    public const int MaxCommands = 20;

    private static readonly HashSet<string> BlockedSet = new(StringComparer.OrdinalIgnoreCase)
    {
        "batch_execute",   // nesting would re-enter the transaction wrapper
        "send_code",       // escape hatch — its own gate, timeout path, and audit trail
        // Rules and UI commands can change documents, undo transactions or perform external I/O.
        "ilogic_run_rule", "ilogic_run_external_rule", "ilogic_upsert_rule", "ilogic_run_snippet",
        "run_command", "undo",
        "link_excel_table", "reload_excel_table", // External snapshots and table membership have their own recovery contract.
        "create_ipart_factory", "update_ipart_table", "set_ipart_row", "generate_ipart_members", "sync_ipart_excel", "place_ipart_member", "change_ipart_member",
        "run_baked_tool",  // ToolBaker runtime — its own dispatch authorizer
        "apply_bake",      // ToolBaker registration — mutates the tool cache, not the model
        // Checkpoints, task reports, internal protocol commands, and server-only meta/code-module/ToolBaker tools.
        "save_checkpoint", "manage_checkpoints", "report_task_result", "document_target",
        "list_available_targets", "get_current_target", "switch_target", "get_report_history",
        "list_baked_tools", "list_bake_suggestions", "create_bake_issue_draft", "accept_bake_suggestion", "dismiss_bake_suggestion",
        "save_code_module", "delete_code_module", "list_code_modules",
        // Document lifecycle: every sub-handler resolves app.ActiveDocument fresh, so these
        // would silently move later steps onto a different document than the transaction's
        // (rolled_back would lie) or fail End/Abort by invalidating the current transaction.
        "new_part", "new_sheet_fabrication_part", "new_assembly", "open_document", "close_document", "save_document",
        "derive_envelope",  // also creates + activates a new document mid-transaction
        "create_part",      // creates, saves and may close a new part
        "save_all", "open_documents", "close_documents",
        "get_drawing_info", "new_drawing", "add_sheet", "set_title_block", "add_drawing_view",
        "add_section_view", "edit_drawing_view", "add_drawing_dimension", "add_balloon",
        "export_drawing", "capture_sheet",
        "add_drawing_note", "add_drawing_table",
        "add_drawing_symbol", "edit_drawing_annotation",
        "delete_drawing_items", "edit_drawing_table", "set_drawing_styles", "edit_sheet",
        "find_view_geometry", "sketch_on_view", "hide_view_edges", "create_design_view",
    };

    /// <summary>
    /// Commands that must never run inside a batch. Checked trimmed and case-insensitively
    /// before command dispatch as defense in depth.
    /// </summary>
    public static IReadOnlyCollection<string> BlockedCommands => BlockedSet;

    public static bool IsBlocked(string? name)
        => !string.IsNullOrWhiteSpace(name) && BlockedSet.Contains(name!.Trim());

    public static string TooManyCommandsMessage(int count)
        => $"batch_execute supports at most {MaxCommands} commands (got {count}). Split the batch.";

    public static string BlockedCommandMessage(string name)
        => $"'{name}' cannot run inside batch_execute — call it directly.";

    /// <summary>
    /// True when <paramref name="subParams"/> carries a <c>document</c> parameter (a non-whitespace
    /// string or a non-null non-string value). <c>batch_execute</c> opens a single Inventor transaction
    /// on <c>ActiveDocument</c> only, so cross-document sub-commands cannot roll back with the batch.
    /// </summary>
    public static bool HasCrossDocumentTarget(JObject? subParams)
    {
        if (subParams is null) return false;
        foreach (var prop in subParams.Properties())
        {
            if (!string.Equals(prop.Name, "document", StringComparison.OrdinalIgnoreCase)) continue;
            var token = prop.Value;
            if (token is null || token.Type == JTokenType.Null) continue;
            if (token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string?)token)) continue;
            return true;
        }
        return false;
    }

    public static string CrossDocumentNotAllowedMessage(string name)
        => $"'{name}' targets another document via params.document, which cannot run inside batch_execute: " +
           "batch_execute runs one transaction on the active document only and cannot roll back cross-document edits. " +
           "Call it directly outside batch_execute.";

    /// <summary>
    /// Q1/A2: a batch with a failed step is a failed call, rolled back or not. When <paramref name="batch"/> (the
    /// batch_execute data: executed, rolled_back, results) shows a failed step, puts <c>ok:false</c> and
    /// <c>error {code, message}</c> in front of it and keeps every other field, so the MCP result is <c>isError</c>.
    /// A step failed only by the batch's own step status: a <c>results</c> entry with <c>ok:false</c>, or
    /// <c>rolled_back:true</c> (the transaction is aborted only after a failed step). A step's <c>data</c> is never
    /// read, so an <c>ok</c> field in Inventor data is not a failure. The add-in marks the batch before results can
    /// move to a spill file; the gateway marks the result of an add-in that did not. A boolean <c>ok</c> is kept.
    /// </summary>
    /// <param name="commands">The batch's {command, params} items, to name the failed step's command.</param>
    /// <param name="results">The step results, when they are no longer inline in <paramref name="batch"/>.</param>
    /// <returns>True when a step failed.</returns>
    public static bool MarkFailedStep(JObject batch, JArray? commands, JArray? results = null)
    {
        if (batch["ok"] is JValue { Type: JTokenType.Boolean } decided) return !(bool)decided;
        results ??= batch["results"] as JArray;
        var failed = results?.OfType<JObject>()
            .Where(step => step["ok"] is JValue { Type: JTokenType.Boolean } ok && !(bool)ok)
            .ToList() ?? new List<JObject>();
        var rolledBack = batch["rolled_back"] is JValue { Type: JTokenType.Boolean } rb && (bool)rb;
        if (failed.Count == 0 && !rolledBack) return false;

        var tail = rolledBack
            ? "The batch was rolled back."
            : "continue_on_error=true kept the changes of the steps that succeeded.";
        string message;
        if (failed.Count == 0)
        {
            message = "A step failed. " + tail + " See results_file for the step results.";
        }
        else
        {
            var first = failed[0];
            var index = first["index"] is JValue { Type: JTokenType.Integer } i ? (int)i : -1;
            var command = index >= 0 && commands != null && index < commands.Count
                && commands[index] is JObject item && item["command"] is JValue { Type: JTokenType.String } name
                    ? " (" + ((string)name!).Trim() + ")" : "";
            var error = first["error"]?.Type == JTokenType.String ? ((string)first["error"]!).TrimEnd('.', ' ') : "unknown error";
            if (error.Length > 300) error = error.Substring(0, 300) + "…";
            message = $"Step {index}{command} failed: {error}. "
                + (failed.Count > 1 ? $"{failed.Count} steps failed. " : "")
                + tail + " results lists every step that ran.";
        }

        batch.Remove("ok");
        batch.Remove("error");
        batch.AddFirst(new JProperty("error", new JObject
        {
            ["code"] = rolledBack ? InventorErrorCodes.BATCH_ROLLED_BACK : InventorErrorCodes.BATCH_STEP_FAILED,
            ["message"] = message,
        }));
        batch.AddFirst(new JProperty("ok", false));
        return true;
    }
}
