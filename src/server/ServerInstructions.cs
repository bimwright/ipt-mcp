namespace Bimwright.Ipt.Server;

/// <summary>
/// MCP server instructions. Kept at or under 2,048 UTF-8 bytes (INSTR-MAX-2KB) so every client reads the
/// whole text, including the safety block at the end. Order (INSTR-ORDER): product keywords, target -> health
/// -> report, short tool index, then <see cref="SafetyAndPermissions"/> last (FC-SRV-06). Detail that belongs
/// to one tool lives in that tool's description, not here (INSTR-MOVE-TO-TOOL).
/// </summary>
public static class ServerInstructions
{
    public const string Text =
        "ipt-mcp - Autodesk Inventor 2022-2027 MCP gateway (tools: inventor_*) " +
        "for .ipt parts, .iam assemblies, .idw/.dwg drawings: sketch, extrude, constraints, BOM, " +
        "interference, parameter, iproperty, iLogic, iPart, sheet metal, STEP/STL/DXF export. Lengths are in mm. " +
        "Use only registered tools. Auto-bind requires a unique target. AMBIGUOUS_TARGET: " +
        "inventor_list_available_targets, ask user, then inventor_switch_target(\"pid:<n>\"). " +
        "TARGET_LOST: confirm, switch explicitly. If switching is unavailable, restart with --target pid:<n>. " +
        "Then, if available, call inventor_health(check_updates=true) once. " +
        "Confirm before first active-doc write: inventor_switch_target(\"pid:<n>\", verify=true); include meta in writable mode. " +
        "HOST_BUSY/TARGET_BUSY: not started; resend when free. TIMEOUT: unknown outcome; inspect before retrying writes. " +
        "HOST_CRASHED: unsaved edits lost; do not resend, tell user. " +
        "If available, call inventor_report_task_result once after verifying the outcome (not chat-only). " +
        "Tool index: open/new/save/close docs, get_document_state, checkpoints, undo; create_sketch, draw_*; " +
        "revolve, fillet, hole, create_work_*, build_solids; place_occurrence, add_constraint; " +
        "list_bodies/features, probe_brep, measure_min_distance, get_mass_properties; " +
        "set_camera, capture_view/sheet; get/set_parameter/iproperty, excel; add_drawing_*; " +
        "ilogic_*, sheet_fabrication_*, export_*; baked; inventor_get_workflow; send_code last. " +
        "inventor_send_code is enabled by default; --disable-send-code or --read-only removes it.\n" +
        "Problems or feedback: https://bimwright.dev/feedback\n" +
        SafetyAndPermissions;

    /// <summary>FC-SRV-06 / BW-PERM-001 R-C safety block; always the last part of <see cref="Text"/> (INSTR-SAFETY-BLOCK).</summary>
    public const string SafetyAndPermissions =
        "Safety & permissions: prefer read tools; preview (dry_run) destructive tools. " +
        "Before overwriting, deleting or discarding anything not created in this session, name the exact targets, " +
        "get the user's confirmation, then pass those literal paths or names. If a permission check or auto mode denies a call, do not repeat it via inventor_batch_execute, " +
        "a baked tool, iLogic or inventor_send_code (full local trust); report the denial to the user. " +
        "Work in the user's project folder; give full paths.";
}
