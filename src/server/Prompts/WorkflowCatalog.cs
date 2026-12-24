using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace Bimwright.Ipt.Server.Prompts;

internal sealed record WorkflowDefinition(
    string Id,
    string? PromptName,
    string SkillName,
    string Description,
    bool RequiresWrite = false)
{
    internal string SkillUri => $"skill://{SkillName}/SKILL.md";
}

/// <summary>
/// Single source of truth for Inventor workflow procedures (BW-MCP-UPGRADE-001: SKILL-ROLES,
/// SKILL-BUNDLED, SKILL-FROM-PROMPTS, SKILL-WORKFLOW-TOOL). Feeds MCP Skills (SEP-2640),
/// the <c>inventor_get_workflow</c> fallback tool, and the thin <see cref="InventorPrompts"/> wrappers.
/// </summary>
internal static class WorkflowCatalog
{
    internal const string ChangeDescription =
        "Make a requested model change safely: survey, agree the smallest scope, confirm, optionally checkpoint, change, read back and report. Read-only gateways survey and propose only.";
    internal const string GettingStartedDescription =
        "Read-only orientation for the connected Inventor: target, versions, open documents and their save state. Safe first command.";
    internal const string SaveDescription =
        "Save the active document following its save policy: check state, ask before format conversion or a new path, save, verify.";
    internal const string TypedToolsDescription =
        "Choose typed Inventor tools before falling back to inventor_send_code: routing table for occurrences, constraints, interference, clearance, captures, exports and solid batch building.";

    internal static readonly IReadOnlyList<WorkflowDefinition> All = new[]
    {
        new WorkflowDefinition("change", "inventor_change", "inventor-change", ChangeDescription),
        new WorkflowDefinition("getting_started", "inventor_getting_started", "inventor-getting-started", GettingStartedDescription),
        new WorkflowDefinition("save", "inventor_save", "inventor-save", SaveDescription),
        new WorkflowDefinition("typed_tools", null, "inventor-typed-tools", TypedToolsDescription),
    };

    internal static bool TryFind(string? nameOrAlias, [NotNullWhen(true)] out WorkflowDefinition? definition)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(nameOrAlias))
            return false;

        var key = nameOrAlias.Trim();
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.Id, key, StringComparison.OrdinalIgnoreCase)
                || (candidate.PromptName != null && string.Equals(candidate.PromptName, key, StringComparison.OrdinalIgnoreCase))
                || string.Equals(candidate.SkillName, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.SkillUri, key, StringComparison.OrdinalIgnoreCase))
            {
                definition = candidate;
                return true;
            }
        }
        return false;
    }

    internal static bool TryFindPrompt(string? promptName, [NotNullWhen(true)] out WorkflowDefinition? definition)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(promptName))
            return false;
        var key = promptName.Trim();
        foreach (var candidate in All)
        {
            if (candidate.PromptName != null && string.Equals(candidate.PromptName, key, StringComparison.OrdinalIgnoreCase))
            {
                definition = candidate;
                return true;
            }
        }
        return false;
    }

    internal static bool TryFindBySkillUri(string? uri, [NotNullWhen(true)] out WorkflowDefinition? definition)
    {
        definition = null;
        if (string.IsNullOrWhiteSpace(uri))
            return false;

        var key = uri.Trim();
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.SkillUri, key, StringComparison.OrdinalIgnoreCase))
            {
                definition = candidate;
                return true;
            }
        }
        return false;
    }

    internal static string RenderGettingStarted(InventorMcpConfig config) =>
        "Orient yourself in Inventor without changing anything.\n\n"
        + "1. Call inventor_list_available_targets. If several Inventor sessions run, ask me which one to use.\n"
        + (config.ReadOnly
            ? "2. This gateway is read-only: the session comes from --target, or the only running Inventor. Call inventor_get_current_target.\n"
            : "2. Select it with inventor_switch_target(target=\"pid:<n>\", verify=true) and tell me which document it confirmed.\n")
        + "3. Call inventor_health(check_updates=true) once and report the server and add-in versions and any update notice.\n"
        + "4. Call inventor_list_open_documents, then inventor_get_document_state for the active document: mode, unsaved changes, dirty references and whether saving would convert an older format.\n"
        + "5. Summarize what is open and what I should know before working. Do not open, save or change anything.";

    internal static string RenderChange(InventorMcpConfig config, string? change = null)
    {
        var hasRequest = change is not null;
        var request = string.IsNullOrWhiteSpace(change)
            ? "Not specified. Ask me what to change before doing anything."
            : change;
        var header = hasRequest ? $"Requested change: {request}\n\n" : string.Empty;

        if (config.ReadOnly)
            return "This gateway is read-only. Survey and propose only; do not write.\n\n"
                + header
                + "1. Read the affected document with the query tools (inventor_get_document_info, inventor_list_parameters, inventor_list_features, inventor_get_assembly_bom as relevant).\n"
                + "2. Propose the smallest concrete change: which document, which parameters or features, which values, and what else depends on them.\n"
                + "3. Say that a gateway without --read-only is needed to make it.";

        var editStep = config.EnableSendCode
            ? "5. Make the change with the dedicated tools; use inventor_send_code only when no tool covers it. Never retry a timed-out write before checking its outcome.\n"
            : "5. Make the change with the dedicated tools (code execution is disabled on this gateway). Never retry a timed-out write before checking its outcome.\n";

        return header
            + "1. Confirm the target: inventor_switch_target(target=\"pid:<n>\", verify=true). Check with me that the confirmed document is the one to change.\n"
            + "2. Survey before writing: read the parameters, features or occurrences involved and what depends on them. Call inventor_get_document_state.\n"
            + "3. Propose the smallest concrete change (document, items, old and new values) and wait for my confirmation.\n"
            + "4. If the change is risky or hard to undo and the document is a saved local file, offer inventor_save_checkpoint first; create one only if I agree.\n"
            + editStep
            + "6. Read back the changed values or geometry and compare them with the proposal.\n"
            + "7. Do not save unless I ask. When saving, follow inventor_get_document_state; inventor_save_document refuses what the policy forbids.\n"
            + "8. Call inventor_report_task_result once with the outcome, a one-line summary and a body listing what changed and what to check.";
    }

    internal static string RenderSave(InventorMcpConfig config) =>
        config.ReadOnly
            ? "This gateway is read-only and cannot save. Call inventor_get_document_state and tell me what would be saved and which rules apply."
            : "Save the active Inventor document safely.\n\n"
              + "1. Call inventor_get_document_state and read mode, is_modified, dirty_references, needs_migrating and policy.rules.\n"
              + "2. Never-saved document or template: ask me for a new file path; never choose one yourself. Read-only file: stop and tell me.\n"
              + "3. If needs_migrating is true, tell me the file will be converted from the older Inventor format and that older versions cannot open it; pass allow_format_upgrade=true only after I agree.\n"
              + "4. For an assembly, say which dirty references will be saved with it (inventor_save_all saves them all; a drawing save does not save its models).\n"
              + "5. Save with inventor_save_document (or inventor_save_all). If it refuses, report data.reason; do not work around it.\n"
              + "6. Call inventor_get_document_state again and confirm is_modified is false.";

    internal static string RenderTypedTools(InventorMcpConfig config)
    {
        if (config.ReadOnly)
            return "This gateway is read-only. Prefer the registered read-only typed tools:\n"
                + "- Model health audit (missing refs, sick constraints/features, DOF, unsaved, sketches) -> inventor_audit_model\n"
                + "- Dirty documents / references -> inventor_list_open_documents, inventor_get_document_info, inventor_get_document_state\n"
                + "- Occurrence tree / bbox / transforms -> inventor_list_occurrences\n"
                + "- Constraint health -> inventor_list_constraints\n"
                + "- Clearance -> inventor_measure_min_distance\n"
                + "- Clashes / intersection volumes -> inventor_check_interference\n"
                + "- Part bodies, features, faces, edges, B-Rep -> inventor_list_bodies, inventor_list_features, inventor_list_faces, inventor_list_edges, inventor_probe_brep\n"
                + "- Parameters & properties -> inventor_list_parameters, inventor_get_parameter, inventor_list_iproperty_sets, inventor_get_iproperty, inventor_get_mass_properties\n"
                + "Write tools, exports and script execution require a writable gateway without --read-only.";

        return SendCodeTaskGuide.Text.TrimEnd();
    }

    internal static string RenderBody(WorkflowDefinition def, InventorMcpConfig config) => def.Id switch
    {
        "change" => RenderChange(config),
        "getting_started" => RenderGettingStarted(config),
        "save" => RenderSave(config),
        "typed_tools" => RenderTypedTools(config),
        _ => throw new ArgumentOutOfRangeException(nameof(def), def.Id, "Unknown workflow definition.")
    };

    internal static string BuildSkillMarkdown(WorkflowDefinition def, InventorMcpConfig config)
    {
        var body = RenderBody(def, config).Replace("\r\n", "\n").Trim();
        var escapedDesc = def.Description.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return $"---\nname: {def.SkillName}\ndescription: \"{escapedDesc}\"\n---\n\n{body}\n";
    }
}
