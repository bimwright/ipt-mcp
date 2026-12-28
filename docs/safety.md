# Safety, Permissions, Scripting, and Health

`ipt-mcp` keeps all CAD data and execution on your local machine and gates destructive or arbitrary code operations with explicit controls.

## Security Model

- **Local-only authenticated transport:** Loopback TCP (`127.0.0.1`) for Inventor 2022-2024 and local Named Pipe (`CurrentUserOnly`, `FirstPipeInstance`, identification-only impersonation, local client check, and server PID check before token transmission) for Inventor 2025-2027. An MCP client and Inventor must run under the same Windows user and elevation level. Unauthenticated idle connections (15 s) and non-JSON frames are dropped immediately; client disconnect cancels queued unstarted STA work; locks use per-session `Local\` mutexes. Each running add-in writes a random per-session authentication token to its local discovery descriptor; MCP meta tools never return the token.
- **Explicit target and document confirmation:** Writes require a verified PID and confirmed active document (`inventor_switch_target(target="pid:<n>", verify=true)`). Unconfirmed writes fail with `TARGET_UNCONFIRMED`; switching active documents fails with `DOCUMENT_CHANGED` unless re-confirmed or explicitly addressed via `document`.
- **Schema argument validation (`ToolArgumentGuard`):** Missing required keys and unknown keys on mutating tools (or safety/scope keys such as `dryRun` on read-only tools) fail with `INVALID_ARGUMENT` before dispatch; rejected calls record only key names in logs and activity reports.
- **Read-only mode (`--read-only`):** Registers only the 41 tools annotated `ReadOnly = true`. The add-in independently enforces `BIMWRIGHT_INVENTOR_PLUGIN_READ_ONLY=1` and `BIMWRIGHT_INVENTOR_READ_ONLY=1`, and `inventor_batch_execute` rejects any sub-command disabled by the session with `TOOL_DISABLED`.
- **Hardened file and export paths (`ExportPathPolicy`):** Export, save-as, open/import, Excel, iPart, capture, and external iLogic paths reject literal UNC/device paths, wildcards, control characters, NTFS ADS (`:`), and symbolic links/junctions; writes stay under allowed export roots and never enter protected system, Inventor, Startup, MCP client, or Bimwright directories (except generated raster captures). Inline MCP `ImageContentBlock` attachment for `inventor_capture_view` and `inventor_capture_sheet` re-validates paths, bounds reads to the transport cap, and checks SHA-256 digests when present.
- **Sanitized errors and secret masking:** Error strings and journals mask quoted key-value credentials, `Bearer` tokens, and (by default) 24+ character alphanumeric runs. Set `BIMWRIGHT_INVENTOR_MASK_LONG_TOKENS=0` on a trusted machine if long COM or part identifiers must remain readable.

## Permissions and Auto Mode

Every tool except `inventor_send_code` declares explicit `ReadOnly`, `Destructive`, `Idempotent`, and `OpenWorld` annotations.

- Default / `--toolsets all`: **155 tools**.
- `--disable-send-code`: **149 tools** (hides `code`, including iLogic source authoring).
- `--read-only`: **41 read-only tools** listed below (verified against `docs/testing/readonly-tools.json` and live stdio `tools/list` by `tests/stdio/release-contract.py`).

Replace `ipt-mcp` with your exact client server ID. **Never approve `mcp__ipt-mcp__*` or other server-wide wildcards**, because they also allow document writes, file exports, and arbitrary local C# / iLogic execution. `inventor_send_code` intentionally carries no permission annotations and no forced-interaction metadata; any allow rule for it must be an explicit user choice. Actual client permission persistence must be verified in that client.

<!-- BEGIN GENERATED READONLY -->
```json
{
  "permissions": {
    "allow": [
      "mcp__ipt-mcp__inventor_audit_model",
      "mcp__ipt-mcp__inventor_check_interference",
      "mcp__ipt-mcp__inventor_create_bake_issue_draft",
      "mcp__ipt-mcp__inventor_find_view_geometry",
      "mcp__ipt-mcp__inventor_get_assembly_bom",
      "mcp__ipt-mcp__inventor_get_current_target",
      "mcp__ipt-mcp__inventor_get_document_info",
      "mcp__ipt-mcp__inventor_get_document_state",
      "mcp__ipt-mcp__inventor_get_drawing_info",
      "mcp__ipt-mcp__inventor_get_ipart_info",
      "mcp__ipt-mcp__inventor_get_iproperty",
      "mcp__ipt-mcp__inventor_get_mass_properties",
      "mcp__ipt-mcp__inventor_get_parameter",
      "mcp__ipt-mcp__inventor_get_report_history",
      "mcp__ipt-mcp__inventor_get_workflow",
      "mcp__ipt-mcp__inventor_health",
      "mcp__ipt-mcp__inventor_ilogic_get_rule",
      "mcp__ipt-mcp__inventor_ilogic_list_rules",
      "mcp__ipt-mcp__inventor_ilogic_read_log",
      "mcp__ipt-mcp__inventor_list_available_targets",
      "mcp__ipt-mcp__inventor_list_bake_suggestions",
      "mcp__ipt-mcp__inventor_list_baked_tools",
      "mcp__ipt-mcp__inventor_list_bodies",
      "mcp__ipt-mcp__inventor_list_code_modules",
      "mcp__ipt-mcp__inventor_list_commands",
      "mcp__ipt-mcp__inventor_list_constraints",
      "mcp__ipt-mcp__inventor_list_edges",
      "mcp__ipt-mcp__inventor_list_excel_tables",
      "mcp__ipt-mcp__inventor_list_faces",
      "mcp__ipt-mcp__inventor_list_features",
      "mcp__ipt-mcp__inventor_list_interfaces",
      "mcp__ipt-mcp__inventor_list_iproperty_sets",
      "mcp__ipt-mcp__inventor_list_occurrences",
      "mcp__ipt-mcp__inventor_list_open_documents",
      "mcp__ipt-mcp__inventor_list_parameters",
      "mcp__ipt-mcp__inventor_list_sketch_points",
      "mcp__ipt-mcp__inventor_measure_min_distance",
      "mcp__ipt-mcp__inventor_probe_brep",
      "mcp__ipt-mcp__inventor_report_task_result",
      "mcp__ipt-mcp__inventor_sheet_fabrication_info",
      "mcp__ipt-mcp__inventor_view_fit"
    ]
  }
}
```
<!-- END GENERATED READONLY -->

## C# Scripting (`inventor_send_code`) and iLogic Source Policy

`inventor_send_code` compiles and runs inline C# via Roslyn on Inventor's STA thread with `app` (`Inventor.Application`), nullable `doc`, and imports `System`, `System.Collections.Generic`, `System.Linq`, and `Inventor`. It has full local access and is not a sandbox.

- **Server toggle:** Enabled by default. Pass `--disable-send-code` or `BIMWRIGHT_INVENTOR_ENABLE_SEND_CODE=0` to hide all 6 `code` tools (`inventor_send_code`, module tools, `inventor_ilogic_upsert_rule`, `inventor_ilogic_run_snippet`). `--read-only` excludes execution while keeping `inventor_list_code_modules`.
- **Host kill switch:** Set `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1` to reject execution inside Inventor with `SEND_CODE_DISABLED`.
- **Transaction boundary:** Writes to the active document share one Inventor undo transaction; runtime errors abort that transaction and return warnings. New or closed documents, other documents, and external file writes fall outside rollback scope.
- **Usage context:** Pass `usage_context="project"` for project work or `"test"` when testing `ipt-mcp` (default `"unknown"`). It is logged in the call journal and does not alter execution.
- **Code modules:** Reusable helper modules (`inventor_save_code_module`) pass `BakeCompilerPolicy`, dry-compile in the add-in, reject credential-like values before storage, and live under `%LOCALAPPDATA%\Bimwright\ipt-mcp\modules\`. Pass `expected_hash` to replace or delete only the version you listed (`MODULE_CONFLICT` otherwise, nothing changed).
- **User skills:** `inventor_save_skill` / `inventor_delete_skill` (meta, hidden under `--read-only`) keep Markdown skills under `%LOCALAPPDATA%\Bimwright\ipt-mcp\skills\<name>\SKILL.md`. A user skill is served with a notice that it is not bimwright guidance and changes no safety rule; it cannot replace or delete a bundled skill. The skill is stored and served as written, so keep secrets out of it; its arguments are masked in the call journal and History like every tool call. A skills folder reached through a symbolic link or junction (including a redirected `%LOCALAPPDATA%`) is neither written nor served.
- **iLogic boundaries:** Running existing internal/external rules belongs to `ilogic`, while creating or modifying VB source (`inventor_ilogic_upsert_rule`, `inventor_ilogic_run_snippet`) requires the `code` toolset and send-code permission. Rule execution, source authoring, UI commands, and undo are blocked inside `inventor_batch_execute`.
- **Collectible script unloading:** On Inventor 2025-2027 (.NET 8/10), compiled `send_code` assemblies load inside a collectible `AssemblyLoadContext` (`SendCodeAssemblyLoader`), detach return values to JSON-safe primitives/collections, and unload after execution while reusing cached Roslyn metadata references (`ScriptReferences`).
- **ToolBaker:** Enabled by default (`--disable-toolbaker` / `BIMWRIGHT_INVENTOR_ENABLE_TOOLBAKER=0` to disable; host kill switch `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_TOOLBAKER=1`). Baked tools are stored in per-user SQLite `BakeDb` and executed on demand (no startup C# file loader); tool names enforce `[a-z][a-z0-9_]{2,63}` without Windows reserved device names, `BakeCompilerPolicy` allows only LINQ-to-Objects, and disabled sessions reject baked-tool wire commands with `TOOLBAKER_DISABLED`. See [docs/toolbaker.md](toolbaker.md) and [SECURITY.md](../SECURITY.md) for the banned-API gate, dispatch allowlist/denylist, and adaptive script bake controls.

## Runtime Health and Update Verification (`inventor_health`)

Select the intended target at session start, then call `inventor_health(check_updates=true)` once to discover newer stable releases. If network access is unavailable or disallowed, keep the offline default (`check_updates=false`); later routine probes always stay offline.

- Reports host connectivity, document/modal/STA state (`host_busy`, `busy_reason`, `modal_dialog`), `setup_gateway`/`setup_plugin` identities, and `mcp` alignment (`match`, `mismatch`, or `unknown`). `artifact_sha256` observes the disk file at identity capture (`on_disk_at_identity_capture`), not loaded memory.
- If the host is absent or unreachable, `inventor_health` still returns server identity with `ok:false` and `host_connected:false`.
- `check_updates=true` queries one official GitHub stable release and resolves its tag to a commit within a 5-second budget (256 KiB per response). `update.components.server` and `.plugin` each report `update_available`, `release_match`, `release_mismatch`, `ahead_of_release`, `unknown`, or `not_checked`.
- Inspect both `update.components`, `update.notification`, `lookup_reason`, `protected_components`, `protected_component_reasons`, and `unobserved_components` before summarizing:
  - `UPDATE_CHECK_UNAVAILABLE` reports external lookup failure, not a local fault or install prompt.
  - `LOCAL_VERSION_AHEAD` is informational; never downgrade or auto-replace development builds.
  - `comparison_reason=release_revision_unavailable` means missing external tag evidence; stop the update workflow, not healthy Inventor work.
  - Only `update_guidance.mode=prepare_update` with `bundle_update_proposal_allowed=true` permits proposing the release ZIP, and installation always requires explicit user authorization.
- **Post-update client verification:** After restarting Inventor and reconnecting the MCP client, record a fresh `initialize.serverInfo` and `tools/list` on that same connection, then call `inventor_health`. Compare `serverInfo` with `client_verification.expected_server_info` and `_meta["bimwright/ipt-mcp/runtime"]` with `client_verification.expected_runtime`, plus schema/annotations (`check_updates`, read-only/open-world hints). Because `client_verification.status=not_observable_by_server`, hidden client caches remain unverified.
- **Disabling update checks:** Separately, the Inventor add-in checks `api.github.com` at most once per 24 hours on startup (and with a 4-hour cooldown when opening History) to show a non-blocking update window. To disable GitHub release checks in **both** the server and the add-in, set `"disableUpdateCheck": true` in `%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json` (or your `--config` file) or `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` in your Windows user environment (or pass `--disable-update-check` for the server). When disabled, `inventor_health(check_updates=true)` makes no network call and returns `update.reason = "disabled_by_config"` with `update_guidance.mode = "disabled"`. See [PRIVACY.md](../PRIVACY.md).
