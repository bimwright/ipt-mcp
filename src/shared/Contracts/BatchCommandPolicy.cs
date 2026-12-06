using System;
using System.Collections.Generic;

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
    /// Commands that must never run inside a batch. OrdinalIgnoreCase: the command registry
    /// compares case-insensitively, so a case-sensitive list here would be bypassable.
    /// </summary>
    public static IReadOnlyCollection<string> BlockedCommands => BlockedSet;

    public static bool IsBlocked(string? name)
        => !string.IsNullOrEmpty(name) && BlockedSet.Contains(name!);

    public static string TooManyCommandsMessage(int count)
        => $"batch_execute supports at most {MaxCommands} commands (got {count}). Split the batch.";

    public static string BlockedCommandMessage(string name)
        => $"'{name}' cannot run inside batch_execute — call it directly.";
}
