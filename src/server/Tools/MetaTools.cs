using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server.Prompts;
using Bimwright.Ipt.Shared.Contracts;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server.Tools;

/// <summary>
/// Server-side target/meta tools. These never round-trip to the add-in; they
/// operate purely on the server's view of the descriptor registry. List and get
/// stay under <c>--read-only</c>; switch_target does not (family contract
/// FC-SRV-08): a read-only gateway uses <c>--target</c>, or the only live session.
/// save_skill/delete_skill edit user skills on the server's disk (Q9 9.3) and are hidden under <c>--read-only</c> too.
/// </summary>
[McpServerToolType]
[Toolset("meta")]
public sealed class MetaTools
{
    private readonly PluginClient _client;
    private readonly UserSkillStore? _skills;

    // The skill store is optional so tests and hosts that register none serve only the bundled workflows.
    public MetaTools(PluginClient client, UserSkillStore? skills = null)
    {
        _client = client;
        _skills = skills;
    }

    [McpServerTool(Name = "inventor_list_available_targets", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("List detected live Inventor add-in targets (year, pid, transport, active document); `selected` marks this gateway's target. Use 4-digit calendar years (2022..2027), never legacy version codes. The gateway binds automatically only when exactly one Inventor is live; with several, calls return AMBIGUOUS_TARGET with candidates: list them here, ask the user which model if unclear, then call inventor_switch_target with pid:<n> or id:<target_id> (--read-only keeps read tools, list/get target and baked-tool listing but drops inventor_switch_target: restart with --target pid:<n>).")]
    public string ListAvailableTargets() =>
        LoggedMeta("inventor_list_available_targets", null, () =>
        {
            var selected = _client.SelectedTargetId;
            var targets = _client.ListTargets();
            // FC-TGT-07: inside the client's AppContainer no target is visible; explain instead of an empty list.
            if (targets.Count == 0 && _client.SandboxJson() is { } sandbox)
                return ToolResponse.Serialize(new JObject
                {
                    ["targets"] = new JArray(),
                    ["sandbox"] = sandbox,
                    ["note"] = ClientSandbox.Message,
                });
            return ToolResponse.Serialize(targets.Select(t => PublicTarget(t, t.TargetId == selected)));
        });

    [McpServerTool(Name = "inventor_get_current_target", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Report the Inventor target this gateway uses. Never selects one: with no selection yet it returns bound=false with the live candidates (the first host call binds only when exactly one is live). A selection that exited returns TARGET_LOST: it is never replaced automatically, so confirm the model with the user and switch explicitly.")]
    public string GetCurrentTarget()
    {
        return LoggedMeta("inventor_get_current_target", null, () =>
        {
            try
            {
                if (_client.CurrentTarget() is not { } t)
                {
                    var candidates = _client.ListTargets();
                    var sandbox = candidates.Count == 0 ? _client.SandboxJson() : null;
                    var unbound = new JObject
                    {
                        ["bound"] = false,
                        ["candidates"] = JArray.FromObject(candidates.Select(c => PublicTarget(c, false))),
                        ["next_step"] = sandbox is not null ? ClientSandbox.Message
                            : candidates.Count == 0
                            ? "No live Inventor target. Start Inventor with the bimwright add-in loaded."
                            : "Check with the user which Inventor to use, then inventor_switch_target(target=\"pid:<n>\", verify=true) before writes.",
                    };
                    if (sandbox is not null) unbound["sandbox"] = sandbox; // FC-TGT-07
                    return ToolResponse.Serialize(unbound);
                }
                var json = JObject.FromObject(PublicTarget(t, true));
                json["bound"] = true;
                json["selected_by"] = _client.SelectedBy;
                AddDocumentPin(json, t);
                return ToolResponse.Serialize(json);
            }
            catch (InventorGatewayException ex) { return ToolResponse.Error(ex); }
        });
    }

    [McpServerTool(Name = "inventor_switch_target", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Select the Inventor session this gateway uses: pid:<n> or id:<target_id> (preferred), auto, or a 4-digit year (2022..2027); other text returns INVALID_TARGET_SELECTOR. A selector matching several sessions is refused. The selection is kept until switched again and is never replaced automatically. " +
                 "auto and a year never move an existing selection to another Inventor, and leaving a running session this gateway selected needs rebind=true (TARGET_REBIND_REQUIRED otherwise); check with the user first. A refused switch keeps the current selection. Not available under --read-only (use --target at startup). " +
                 "verify=true also confirms the document that is active in that Inventor now: writes run only on a confirmed target and return TARGET_UNCONFIRMED until this is called once, DOCUMENT_UNCONFIRMED (no document confirmed) or DOCUMENT_CHANGED (another document became active) — write not started: confirm the intended document again, or pass document=<path or name>. PAIRING_REQUIRED: update the server and add-in together; reads still work. " +
                 "Check with the user that the reported document is the one to change. Opening or creating a document with inventor_open_document/new_part/new_assembly/new_drawing/create_part moves the confirmation to it; a write with an explicit document parameter is not tied to the active document. " +
                 "Selecting the same session again keeps its confirmed document. After HOST_CRASHED, tell the user and confirm before switching to another Inventor. Does not change the Inventor document.")]
    public Task<string> SwitchTarget(string target, bool verify = false,
        [Description("Leave a running Inventor this gateway selected and move to another (default false). Only after the user agreed.")] bool rebind = false,
        CancellationToken ct = default) =>
        LoggedMetaAsync("inventor_switch_target", new { target, verify, rebind }, async () =>
        {
            try
            {
                // verify=true selects the target only once its document is confirmed (FC-TGT-01).
                var t = verify ? await _client.SwitchAndConfirmAsync(target, rebind, ct) : _client.SwitchTarget(target, rebind);
                var json = new JObject { ["ok"] = true, ["selector"] = target, ["target"] = JObject.FromObject(PublicTarget(t, true)) };
                AddDocumentPin(json, t);
                return ToolResponse.Serialize(json);
            }
            catch (InventorGatewayException ex) { return ToolResponse.Error(ex); }
        });

    [McpServerTool(Name = "inventor_get_workflow", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Read a bundled Inventor workflow guide (or list available guides when name is omitted): change (safe survey-confirm-edit-readback guide), getting_started, save, or typed_tools (choose typed tools before inventor_send_code), plus any user skills saved with inventor_save_skill (source \"user\"). Honors --read-only and --disable-send-code. Read-only fallback for clients without MCP Skills. Example: {name: \"change\"} or {}.")]
    public string GetWorkflow(
        [Description("Workflow name (change, getting_started, save, typed_tools), a user skill name or skill://<name>/SKILL.md, or omit to list all workflows.")]
        string? name = null) =>
        LoggedMeta("inventor_get_workflow", string.IsNullOrWhiteSpace(name) ? null : new { name }, () =>
        {
            var clientName = PluginClient.ResolveCurrentClientName();
            if (string.IsNullOrWhiteSpace(name))
            {
                McpFeatureLogging.LogWorkflowTool(name, null, "stdio", clientName);
                var workflows = new JArray(Prompts.WorkflowCatalog.All.Select(w => JObject.FromObject(new
                {
                    name = w.Id,
                    source = "built-in",
                    prompt = w.PromptName,
                    skill = w.SkillUri,
                    description = w.Description,
                    available = true,
                })));
                foreach (var u in _skills?.ListAll() ?? Array.Empty<UserSkillRecord>())
                    workflows.Add(new JObject
                    {
                        ["name"] = u.Name,
                        ["source"] = "user",
                        ["prompt"] = null,
                        ["skill"] = u.SkillUri,
                        ["description"] = u.Description,
                        ["available"] = true,
                        ["updated_utc"] = u.UpdatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    });
                return ToolResponse.Serialize(new JObject
                {
                    ["workflows"] = workflows,
                    ["hint"] = "Call inventor_get_workflow(name=\"change\") (or any listed workflow name) to load its full procedure.",
                });
            }

            if (Prompts.WorkflowCatalog.TryFind(name, out var def))
            {
                McpFeatureLogging.LogWorkflowTool(name, def, "stdio", clientName);
                return Prompts.WorkflowCatalog.RenderBody(def, _client.Config);
            }

            // A user skill is logged as (unknown): its name stays out of the feature log.
            McpFeatureLogging.LogWorkflowTool(name, null, "stdio", clientName);
            if (_skills is not null && _skills.TryFind(name, out var userSkill))
                return UserSkillStore.RenderBody(userSkill);

            return ToolResponse.Error(new InventorGatewayException(
                InventorErrorCodes.INVALID_ARGUMENT,
                "Unknown workflow name. Call inventor_get_workflow() with no arguments to list available workflows.",
                new JObject
                {
                    ["available_workflows"] = new JArray(Prompts.WorkflowCatalog.All.Select(w => w.Id)
                        .Concat((_skills?.ListAll() ?? Array.Empty<UserSkillRecord>()).Select(u => u.Name))),
                }));
        });

    [McpServerTool(Name = "inventor_save_skill", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Save a user-defined Markdown workflow skill to local MCP storage (%LOCALAPPDATA%\\Bimwright\\ipt-mcp\\skills\\<name>\\SKILL.md) without Inventor. " +
                 "Served at once through MCP Skills (skills/list, resources/list) and inventor_get_workflow, marked as a user-saved skill. Built-in skills cannot be overwritten. " +
                 "overwrite=true replaces an existing user skill (CONFLICT otherwise); at most 50 skills (LIMIT_EXCEEDED) of 96 KiB each. Do not put secrets in a skill: it is stored and served as written. " +
                 "Changes local storage; Inventor undo cannot restore it. Not available under --read-only. " +
                 "Example: {\"name\":\"company-standards\",\"description\":\"Company part naming and QA checklist.\",\"content\":\"# Company standards\\n1. Check iProperties.\"}.")]
    public string SaveSkill(
        [Description("Lowercase kebab-case skill name (1-64 chars, e.g. company-standards). Cannot match a built-in skill.")]
        string name,
        [Description("Short single-line description (<=500 chars) shown in skills/list and inventor_get_workflow.")]
        string description,
        [Description("Markdown procedure body (<=96 KiB UTF-8). Declarative guidance only; server safety gates still apply.")]
        string content,
        [Description("Set true to update an existing user skill; default false refuses overwriting an existing skill.")]
        bool overwrite = false)
    {
        if (SkillEditRefusal("inventor_save_skill") is { } refused) return refused;
        var result = _skills!.Save(name, description, content, overwrite);
        if (!result.Ok) return ToolResponse.Error(result.Code!, result.Message!);
        var saved = result.Skill!;
        return ToolResponse.Serialize(new JObject
        {
            ["ok"] = true,
            ["action"] = result.Action,
            ["name"] = saved.Name,
            ["skill"] = saved.SkillUri,
            ["description"] = saved.Description,
            ["path"] = saved.FilePath,
            ["bytes"] = saved.SizeBytes,
            ["sha256"] = saved.Sha256,
            ["updated_utc"] = saved.UpdatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        });
    }

    [McpServerTool(Name = "inventor_delete_skill", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Delete a user-defined workflow skill from local MCP storage (%LOCALAPPDATA%\\Bimwright\\ipt-mcp\\skills\\<name>) without Inventor. " +
                 "Built-in skills cannot be deleted; a missing skill returns NOT_FOUND. Removes the skill from MCP Skills (skills/list, resources/list) and inventor_get_workflow at once. " +
                 "Changes local storage; Inventor undo cannot restore it. Not available under --read-only. Example: {\"name\":\"company-standards\"}.")]
    public string DeleteSkill(
        [Description("User skill name (e.g. company-standards) or skill URI (skill://company-standards/SKILL.md).")]
        string name)
    {
        if (SkillEditRefusal("inventor_delete_skill") is { } refused) return refused;
        var result = _skills!.Delete(name);
        if (!result.Ok) return ToolResponse.Error(result.Code!, result.Message!);
        return ToolResponse.Serialize(new JObject
        {
            ["ok"] = true,
            ["deleted"] = true,
            ["name"] = result.Skill!.Name,
            ["skill"] = result.Skill.SkillUri,
        });
    }

    // Defense in depth: --read-only never registers the skill edit tools; a host without a skill store refuses them.
    private string? SkillEditRefusal(string tool)
    {
        if (_client.Config.ReadOnly)
            return ToolResponse.Error(InventorErrorCodes.READ_ONLY, $"{tool} is disabled when the server runs with --read-only.");
        if (_skills is null)
            return ToolResponse.Error(InventorErrorCodes.TOOL_DISABLED, $"{tool} is not available: this gateway has no user skill store.");
        return null;
    }

    private void AddDocumentPin(JObject json, TargetDescriptor t)
    {
        var pin = _client.PinnedDocument(t);
        json["document_confirmed"] = pin is not null;
        json["confirmed_document_id"] = pin?.Id;
        json["confirmed_document_title"] = pin?.Title;
        if (pin is null)
            json["next_step"] = PluginClient.SupportsDocumentTarget(t)
                ? $"Before writes: inventor_switch_target(target=\"pid:{t.ProcessId}\", verify=true)."
                : "This add-in does not confirm documents (document_target_v1); writes return PAIRING_REQUIRED until the server and add-in are updated together.";
    }

    private static async Task<string> LoggedMetaAsync(string tool, object? parameters, Func<Task<string>> run)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var sw = Stopwatch.StartNew();
        ServerLogger.LogStart(requestId, tool, parameters);
        try
        {
            var result = await run();
            sw.Stop();
            JToken? payload = null;
            try { payload = JToken.Parse(result); } catch { /* non-JSON payload */ }
            ServerLogger.LogFinish(requestId, tool, true, sw.ElapsedMilliseconds, data: payload);
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            ServerLogger.LogFinish(requestId, tool, false, sw.ElapsedMilliseconds, ex.Message);
            throw;
        }
    }

    private static string LoggedMeta(string tool, object? parameters, Func<string> run)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var sw = Stopwatch.StartNew();
        ServerLogger.LogStart(requestId, tool, parameters);
        try
        {
            var result = run();
            sw.Stop();
            // Feed the JSON payload as `data` so payload-level ok:false (e.g. NO_TARGET) lands in data_ok (spec F1-R3).
            JToken? payload = null;
            try { payload = JToken.Parse(result); } catch { /* non-JSON payload */ }
            ServerLogger.LogFinish(requestId, tool, true, sw.ElapsedMilliseconds, data: payload);
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            ServerLogger.LogFinish(requestId, tool, false, sw.ElapsedMilliseconds, ex.Message);
            throw;
        }
    }

    private static object PublicTarget(TargetDescriptor t, bool selected) => new
    {
        target_id = t.TargetId,
        selected,
        inventor_year = t.InventorYear,
        process_id = t.ProcessId,
        host_app = t.HostApp,
        transport = t.Transport,
        port = t.Port,
        pipe_name = t.PipeName,
        document_title = t.DocumentTitle,
        document_path = t.DocumentPath,
        last_heartbeat_utc = t.LastHeartbeatUtc,
    };
}
