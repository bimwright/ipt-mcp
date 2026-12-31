# ipt-mcp

Open-source (Apache-2.0) MCP gateway that lets Claude Code (and any MCP-capable client) drive Autodesk Inventor 2022-2027.

## Architecture

Full C# stack. No TypeScript. Single language, single build system. Multi-version: one in-process add-in per Inventor 2022-2027, all compiled from the same `src/shared/**` source glob.

```
MCP client (Claude Code / Cursor / Cline / …) → stdio → C# MCP Server (.NET 10 console)
   → TCP (2022-2024) or Named Pipe (2025-2027) → per-version Inventor add-in → Inventor API
```

Two processes:
- **Bimwright.Ipt.Server.exe** — MCP server, separate process, stdio transport (`ModelContextProtocol` NuGet). Has NO Inventor reference; it only compiles the API-agnostic contract files.
- **Bimwright.Ipt.Plugin.InvNN.dll** — `ApplicationAddInServer` add-in, loads inside `Inventor.exe`, runs a TCP or Named-Pipe listener and marshals every command onto Inventor's STA thread.

Communication: newline-delimited JSON (NDJSON). Per-version discovery files are written to `%LOCALAPPDATA%\Bimwright\ipt-mcp\inventor-<year>-<pid>.json`.

Discovery / target descriptor (`TargetDescriptor`):
```json
{
  "target_id": "inventor-2025-12345",
  "inventor_year": 2025,
  "process_id": 12345,
  "process_start_utc": "2026-05-29T11:40:00Z",
  "host_app": "Inventor",
  "transport": "pipe",
  "port": 0,
  "pipe_name": "BimwrightInventor-12345",
  "auth_token": "…",
  "document_title": "Part1.ipt",
  "document_path": "C:\\…\\Part1.ipt",
  "last_heartbeat_utc": "2026-05-29T12:00:00Z"
}
```

The server scans these files (`TargetRegistry.List()`), dropping any whose `process_id` is dead, whose `last_heartbeat_utc` is older than the max age (~120 s), whose `host_app != "Inventor"`, or whose year is outside 2022-2027. Use 4-digit calendar years (2022..2027), never legacy version codes. Agents should call `inventor_list_available_targets` to enumerate live instances and `inventor_get_current_target` to inspect the pinned one rather than guessing.

Target binding (`src/server/TargetBinding.cs`, rvt-mcp #19 parity): with no selection, a call binds only when exactly one live target matches `--target` (or any target); several matches return `AMBIGUOUS_TARGET` with candidates. A selection is kept by pid + process start time and is never replaced implicitly: an exited or pid-reused process returns `TARGET_LOST` until `inventor_switch_target`; a running process whose descriptor is missing returns `TARGET_UNAVAILABLE` and keeps the selection. A failed switch leaves the current selection unchanged. Family contract FC-TGT-03..06: leaving a live session that was selected with `switch_target` (or has a confirmed document) needs `rebind=true`, and `auto`/a year never moves a selection, even a lost one (`TARGET_REBIND_REQUIRED`); a malformed selector returns `INVALID_TARGET_SELECTOR` (accepted: `auto`, 2022..2027, `pid:<n>`, `id:<target_id>`, plus a bare target id or pipe name for older clients); `get_current_target` never binds; descriptors carry `process_start_utc` and the registry drops one whose pid now belongs to another process.

Document target (`document_target_v1`, family contract FC-DOC/FC-PAIR; `src/shared/Contracts/DocumentTarget.cs`): `inventor_switch_target(verify=true)` pins the active document's lifetime id (add-in `DocumentIdTable`, keyed by InternalName + full path because copies made outside Inventor keep the InternalName, dropped on close; Save-As via `save_document` repins). The gateway refuses writes before that (`TARGET_UNCONFIRMED`) or to an add-in without the capability (`PAIRING_REQUIRED`); the add-in checks on the STA right before the handler (`DOCUMENT_UNCONFIRMED`, `DOCUMENT_CHANGED`, `PAIRING_REQUIRED` for an old gateway). Writes with an explicit `document` parameter skip the active-document check; open/create commands are exempt and move the pin to the document they activate (`repin_document_id`) when the pinned document was active before, or is no longer open (owner decision 16/11; `DocumentIdTable.IsOpen`); `send_code` compile_only and `apply_bake` are not document writes.

Save policy (`src/shared/Infrastructure/DocumentSavePolicy.cs`, host-free, rvt-mcp parity): `save_document` enforces the `get_document_state` policy. In place it refuses unsaved/template/read-only documents and missing files, returns `no_changes` when nothing is dirty (part/assembly: document or a referenced document), and needs `allow_format_upgrade` for an older-format file; Save-As needs a new local file of the document's type in an existing folder and never overwrites. Refusals are `INVALID_ARGUMENT` + `data.reason`/`data.mode`. `close_document(s)` with `save=true` apply it per document (a refused file stays open), and `save_all` checks the root plus every document it would save (template, or older format without `allow_format_upgrade`), also on `dry_run`.

## Project Structure

```
src/
├── IptMcp.sln                 # Solution (server, 6 add-ins, test projects)
├── server/                         # MCP server (console, net10.0). NO Inventor reference.
│   ├── Bimwright.Ipt.Server.csproj   # explicit-includes shared/Contracts + Security (+ ToolBaker)
│   ├── Program.cs                  # boot + ResolveToolTypesForRegistration → WithTools(...)
│   ├── InventorMcpConfig.cs        # CLI/env/JSON config (toolsets, read-only, send-code, …)
│   ├── ToolsetFilter.cs            # KnownToolsets + Resolve()
│   ├── PluginClient.cs             # transport client (tcp+pipe)
│   ├── TargetBinding.cs            # target selection: no fallback, AMBIGUOUS_TARGET / TARGET_LOST
│   ├── Bake/  Handlers/            # server-side ToolBaker database and bake-suggestion handlers
│   ├── Prompts/  Reports/          # MCP prompts; saved agent reports
│   └── Tools/                      # [McpServerToolType] classes, one per toolset
│       ├── MetaTools.cs  QueryTools.cs  DocumentTools.cs
│       ├── ParameterTools.cs  PropertyTools.cs  SketchTools.cs  FeatureTools.cs
│       ├── ExportTools.cs  CodeTools.cs  ToolBakerTools.cs  ToolBakerWriteTools.cs
│       ├── AssemblyTools.cs  AssemblyQueryTools.cs  DrawingTools.cs
│       └── SheetFabricationTools.cs  SheetFabricationQueryTools.cs  ILogicTools.cs  IPartTools.cs
├── shared/
│   ├── Contracts/                  # API-AGNOSTIC — server explicit-includes; add-ins glob too
│   │   ├── InventorCommandEnvelope.cs  InventorCommandResult.cs  InventorErrorCodes.cs
│   │   ├── TargetDescriptor.cs  TargetRegistry.cs  ResponseSizeGuard.cs
│   ├── Security/                   # ErrorSanitizer, SecretMasker
│   ├── Setup/                      # RuntimeLayout: per-user data and log paths
│   ├── Logging/                    # host-free call journal and session log
│   ├── Localization/  Update/      # UI strings; update check
│   ├── ToolBaker/                  # baked-tool compiler and runtime
│   ├── Infrastructure/             # PLUGIN-ONLY glob: IInventorCommand, InventorCommandContext,
│   │                               #   CommandDispatcher, IsExternalInit polyfill (net48)
│   ├── Transport/                  # ITransportServer, TcpTransportServer, PipeTransportServer, AuthToken
│   ├── Plugin/                     # InventorAddInServer, InventorStaDispatcher, registry, descriptor writer
│   ├── Views/                      # History and Status windows, toast, update notice
│   └── Handlers/                   # one file per wire command
├── plugin-inv22/ inv23/ inv24/     # net48, TCP transport
├── plugin-inv25/ inv26/            # net8.0-windows7.0, Named Pipe
└── plugin-inv27/                   # net10.0-windows7.0, Named Pipe
tests/Bimwright.Ipt.Tests/     # net10.0, xUnit. Server-only — no Inventor needed.
```

The **server** compiles only `shared/Contracts/*` + `shared/Security/*` (and ToolBaker) explicitly, so it builds with no Inventor SDK present. Each **add-in** uses `<Compile Include="..\shared\**\*.cs" />` to pull in everything, including the API-touching `Infrastructure`/`Plugin`/`Handlers`.

## Documentation Boundary

This is a public repository. Keep private design discussions, implementation plans,
handoffs, review transcripts, raw session logs and diagnostic captures in the
maintainer's separate private documentation checkout, never inside this repository
or its worktrees. Do not create junctions to private notes in the public tree.
Public docs describe the product, contributor procedures and reproducible tests.
Run `pwsh -NoProfile -File scripts/check-public-tree.ps1` before publishing changes.

## Build & Test

```bash
# Server + tests (server-only; no Inventor required, works on any machine with the .NET 10 SDK):
dotnet build src/IptMcp.sln -c Debug
dotnet test  tests/Bimwright.Ipt.Tests -c Debug

# One Inventor year's add-in (no Inventor required; build all six after a change in src/shared):
dotnet build src/plugin-inv27 -c Debug
```

Inventor must be CLOSED before deploying add-in DLLs it would otherwise lock. The Inventor-API handlers have been smoke-tested against a live Inventor session; hold new handler bodies to the same verification bar before calling them done.

## Multi-Version Matrix

| Inventor year | TFM                    | Transport   | Notes                                   |
|---------------|------------------------|-------------|-----------------------------------------|
| 2022 / 2023 / 2024 | `net48`           | TCP         | references `System.Windows.Forms` directly |
| 2025 / 2026   | `net8.0-windows7.0`    | Named Pipe  | `<UseWindowsForms>true</UseWindowsForms>`, `EnableDynamicLoading` |
| 2027          | `net10.0-windows7.0`   | Named Pipe  | needs the .NET 10 SDK; `UseInventorAssemblyContext=0` honored |

- The MCP server is one process, unaffected by the Inventor version.
- Each add-in is a thin shell per year (`src/plugin-invNN/`) compiling the same `src/shared/**` glob.
- Version differences via `#if INVENTOR2022 … #endif` compile symbols (e.g. `InventorVersion.Year`).
- Inventor API references: `src/InventorReferences.targets`, NuGet packages pinned to each year's first release (`<year>.0.0`). Never raise them to an update: the add-in would not load on a machine without it. `/p:InventorInteropDir=<folder>` uses local DLLs.

## Key Patterns

### Threading / STA marshalling (the novel piece)
Inventor has **no `ExternalEvent`** (unlike Revit). The add-in marshals every command onto Inventor's main STA thread via `InventorStaDispatcher`: a hidden message-only WinForms `Control` created during `Activate` (on the STA thread), whose handle is forced so `BeginInvoke` works.
- TCP / Named-Pipe listener runs on a background thread and serves up to 4 connections at once, each on its own thread, so health and the next call connect while a long call holds its connection. The gateway reports a connect timeout as `TARGET_BUSY` (a missing pipe as `TARGET_UNAVAILABLE`); nothing was sent in either case.
- Each request → `InventorStaDispatcher.InvokeAsync(work)` → `Control.BeginInvoke` → runs on the UI thread; `HandleLine` applies the `env.TimeoutMs` wait and is the single owner of TIMEOUT. Host busy (`HostBusyPolicy`, family contract FC-BUSY): a modal dialog (probed before queueing and again on the STA), a full queue, or work that expired before it started returns `HOST_BUSY` (not started, never runs later); `TIMEOUT` is only for a command that started.
- `CommandDispatcher.Dispatch` runs **inside** `InvokeAsync`, so all `Inventor.Application` access is STA-bound.
- `InventorStaDispatcher.Stats` counts queued/executing work; `health` reports `sta_busy`/`pending_commands` and still answers (queue counters only) when the STA thread is jammed.
- The listener thread NEVER touches `_marshal` except via `BeginInvoke`.
- Shutdown (`Deactivate`): dispose transport, dispose dispatcher, null out `_app`, `GC.Collect()`.

### Command history (rvt-mcp parity)
`HandleLine` fans every authorized command outcome through `RecordOutcome` → plugin-side journal + in-memory session log + toast, covering the STA path, the STA-independent `report_task_result` path, timeouts, and dispatch errors.

- `src/shared/Logging/` (host-free — compiled into the test project):
  - `McpLogger` — `mcp-calls.jsonl` under `%LOCALAPPDATA%\Bimwright\ipt-mcp`, 5 MB rotation + `mcp-calls.version`, per-launch `session_id`, sanitized/redacted fields (`send_code` params collapse to `{code_hash, code_length}`). Writes are locked — they arrive from the listener thread AND the STA (re-run).
  - `McpSessionLog` — `ObservableCollection` capped at 1000 live entries; mutations marshal through the history UI thread (`HistoryHost.Post`) so the bound grid never sees a cross-thread write. `EntryAdded` drives the ribbon count. `send_code` bodies redact to hash/length unless `BIMWRIGHT_CACHE_SEND_CODE_BODIES=1`.
  - `SessionLogHistoryLoader` — rotated archives + current journal → `IsHistorical` rows (negative index, session tag); hides the newest `liveSessionCount` rows of the current session so evicted live rows return read-only without duplicating the tail.
  - `SendCodeJournal` + `SendCodeJournalGate` + `PersistSendCodeTtl` — opt-in (`BIMWRIGHT_PERSIST_SEND_CODE_BODIES`, TTL default 4 h) bake-redacted body persistence; `TryFindCodeByHash` recovers bodies for re-run. `RunMaintenance` purges at Activate.
  - `IptPrivacyConfig` — env-driven privacy flags (rvt-mcp uses a JSON config; same env names).
  - `LogRetentionPolicy` — `BIMWRIGHT_KEEP_ALL_LOGS` (family switch, server + add-in): skips every automatic log/journal/report deletion (`BoundedLogFile` prune, send-code purge, report cap, call-log version migration, captures prune); rotation still archives. Tests pin it via `ReadValue`.
- `HistoryHost` (`src/shared/Views/`) owns a dedicated WPF STA thread (`Bimwright.Ipt.History`) — separate from the demand-driven toast thread because the session log marshals mutations through it from the first command. `HistoryWindow` is API-free: re-run is injected as `Func<string,string?,Task<InventorCommandResult>>` and marshals through `InventorStaDispatcher.InvokeAsync` (Inventor has no `ExternalEvent`). Kind filtering uses the handler's `IsReadOnly` captured on the entry (authoritative; rvt classifies by name).
- `ToastHost` (`src/shared/Views/Toast/`) owns the toast STA thread (`Bimwright.Ipt.Toast`). The card files (`McpToastWindow`, `McpToastTheme`, `RollingToastNumber`, `ToastRimLight`, `ToastStatusMark`, `ToastActivityPanel`, `ToastScrollBarStyles`, `ToastCardViewModel`) are rvt-mcp's with names changed: change them there first. `Model/DailyReadyNotice` (once a day, `ready-shown.txt` in the data root) is shared the same way. `McpToastManager` is merged by hand. Live tool results use `RequestResultRender` → `ScheduleRender` (bursts draw at most every 60 ms); everything else uses `RequestRender` → `Render`. `SystemEvents` is process-wide: subscribe off the toast thread (on .NET Framework the first STA subscriber owns its window), marshal its events to the toast dispatcher, and unsubscribe on every way the thread can end.
- Ribbon: `Bimwright ▸ MCP → History (N)` — Inventor ribbon captions are creation-time only, so `BimwrightRibbon` recreates the `ButtonDefinition` + its bound `CommandControl`s in place on count change (coalesced via a pending flag + STA post).

### Commands / handlers
- `IInventorCommand { string Name; bool IsReadOnly; InventorCommandResult Execute(InventorCommandContext, JObject); }`.
- Wire command names are snake_case and unprefixed (`extrude`); the MCP tool name is `inventor_extrude`. The meta tools (targets, workflows, user skills), the code-module tools and the server-side ToolBaker DB tools have NO wire command.
- Handlers cast `ctx.Application` to `Inventor.Application`. They NEVER call the ROT / `GetActiveObject`, and NEVER serialize API objects — always return DTOs (anonymous objects / `JObject`).
- Registration: partial registrars (`InventorCommandRegistry.<Domain>.cs`), one file per workstream, so nobody edits a shared `Build()` list.
- **Units:** the Inventor API uses internal **centimetres**. Every mm input → cm (`mm/10`); every length output → mm (`cm*10`). Centralized in `shared/Handlers/UnitConvert.cs`.
- **Assembly refs resolve iMate → work feature → origin by NAME** (`AssemblyRefResolver`; occurrence-scope entities are wrapped in assembly-context proxies via `CreateGeometryProxy`); face selection is deterministic (`FaceSelectorSpec`/`FaceSelector`, no face indexes); constraint responses carry `health` and callers MUST check it (a solver-sick constraint does not throw).

### MCP tools / registration
- All MCP-facing names prefixed `inventor_`. Tools live in `[McpServerToolType]` classes grouped by domain.
- `Program.ResolveToolTypesForRegistration(cfg)` maps toolset → type; `query` and `document` are separate tool classes so read-only filtering is by type.
- Progressive disclosure: `--toolsets sketch,feature` and `--read-only` gate which tools register, so weak models never see disabled tools.
- `ServerInstructions.Text` is keyword-dense (part/sketch/extrude/parameter/iproperty/export) so MCP Tool Search can discover the surface.

### Read-only and execution switches
- `code` is on by default. `--disable-send-code` hides the code-execution tools; `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1` is the host kill switch. `--read-only` keeps only annotated read tools, with no script execution. Treat send_code as full local host trust. Tool counts are not repeated here: the README quotes them.
- `--read-only` registers only tools annotated `ReadOnly = true`, in every toolset (`Program.RegisterToolsets`), so write tools disappear tool by tool rather than by toolset. It also DROPS `inventor_switch_target` (family contract FC-SRV-08: a read-only gateway uses `--target`, or the only live session). The server also sends read-only state in each envelope; the add-in can be hard-locked with `BIMWRIGHT_INVENTOR_PLUGIN_READ_ONLY=1` / `BIMWRIGHT_INVENTOR_READ_ONLY=1`.
- `CommandDispatcher` is the second line of defense: write command under read-only → `READ_ONLY`; `send_code` without the gate → `SEND_CODE_DISABLED`; unknown command → `INVALID_ARGUMENT`; oversized response → `RESPONSE_TOO_LARGE`; handler throw or handler-returned error → sanitized `API_ERROR`.

### Config precedence
`InventorMcpConfig.Load(args)`: JSON file (`--config`) < environment (`BIMWRIGHT_INVENTOR_*`) < CLI flags. Descriptor dir defaults to `%LOCALAPPDATA%\Bimwright\ipt-mcp`.
The call journal path is **env-only**: `BIMWRIGHT_INVENTOR_CALL_LOG` (full file path; the default is `ipt-mcp-calls.jsonl` at the path `RuntimeLayout.GatewayLogPath` resolves, `src/shared/Setup/RuntimeLayout.cs`) — `ServerLogger` is static and initializes before config loads, so there is no CLI/JSON equivalent.

Agent reports (family contract FC-RPT-04/05, `src/server/Reports/`): `inventor_report_task_result` shows the toast through the add-in and the server saves the report (`ReportStore`, one JSON file per report in `<data>\reports\`, newest 500 kept, a resent `task_id` replaces its report) with the write calls `ReportTracker` recorded since the last report; it saves even when the add-in is unreachable. `inventor_get_report_history` is read-only and server-only. The add-in's Reports window is dwg-mcp's, ported into `src/shared/Reports/` (`Model`, `Presentation` host-free and unit-tested; `Views` WPF; `Host` adapts it to Inventor: it runs on the History UI thread, reads the server's report files through `IptReportAdapter`, gets the active document title pushed from the STA, and has no entity links). `PluginClient.SendAsync` adds `_report` to successful model writes (classified by the tool's `ReadOnly` annotation; open/close/save/checkpoint commands, `export_*` and `send_code` compile_only excluded; `send_code` gets one conditional reminder).

MCP prompts (`src/server/Prompts/InventorPrompts.cs`, rvt-mcp parity): `inventor_getting_started`, `inventor_change`, `inventor_save`; read-only gateways get read-only wording. Tests check that every tool a prompt names exists, and that read-only prompts name only read-only tools.

Update notice (`src/shared/Update/UpdateCheck.cs` host-free + `Views/UpdateNoticeWindow.cs`, rvt-mcp parity): the add-in checks GitHub's latest stable release at most once a day (`update-check.json` in the data root; `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` turns it off) and shows one unowned, non-activating card per Inventor session on the History UI thread: a four-line agent prompt to copy (folded at first), a **What's new** link to the release page and "Skip this version". It shows no release notes. `StartUpdateNotice` stays the last step of `Activate`, so nothing is checked when the MCP server did not start.

## Error Codes (`InventorErrorCodes`)
`NO_TARGET, CLIENT_SANDBOXED, TARGET_UNAVAILABLE, TARGET_BUSY, AMBIGUOUS_TARGET, TARGET_LOST, TARGET_REBIND_REQUIRED, INVALID_TARGET_SELECTOR, HOST_CRASHED, TARGET_UNCONFIRMED, DOCUMENT_UNCONFIRMED, DOCUMENT_CHANGED, PAIRING_REQUIRED, NO_DOCUMENT, WRONG_DOCUMENT_TYPE, INVALID_ARGUMENT, UNSUPPORTED_HOST, API_ERROR, TIMEOUT, HOST_BUSY, RESPONSE_TOO_LARGE, READ_ONLY, SEND_CODE_DISABLED, TOOL_DISABLED, TOOLBAKER_DISABLED, BATCH_ROLLED_BACK, BATCH_STEP_FAILED, MODULE_CONFLICT, CONFLICT, NOT_FOUND, LIMIT_EXCEEDED, UNAUTHORIZED`.

`BATCH_ROLLED_BACK` / `BATCH_STEP_FAILED`: `inventor_batch_execute` with a failed step, rolled back (default) or with the successful steps kept (`continue_on_error=true`). `MODULE_CONFLICT`: a code module does not match `expected_hash`. `CONFLICT` / `NOT_FOUND` / `LIMIT_EXCEEDED`: user skill save over an existing skill without `overwrite`, delete of a missing skill, skill store full. `MODULE_CONFLICT`, `CONFLICT` and `LIMIT_EXCEEDED` change nothing.

## Decision Log
- **C# server over TypeScript** — single language, direct API access patterns shared with rvt-mcp / nwd-mcp.
- **STA via hidden WinForms control** — Inventor lacks `ExternalEvent`; `Control.BeginInvoke` is the reliable UI-thread marshaller. Created on the STA thread during `Activate`.
- **TCP ≤2024 / Named Pipe ≥2025** — Named Pipe avoids the loopback-firewall prompt on modern Windows; net48 add-ins keep TCP.
- **DTO mapping mandatory** — Inventor COM objects are not serializable (circular refs, interop).
- **Internal centimetres** — Inventor's API length unit is cm; convert at the handler boundary.
- **Server has no Inventor reference** — keeps the gateway buildable / testable on any machine; the API-agnostic contract files are the only shared source the server compiles.
- **Per-version unique ClientId GUID** on each `InventorAddInServer` (matches the `.addin`), so only the matching year loads.

## Drawing tools

The drawing implementation uses shared wire validation, registry/STA dispatch, persistent AttributeSets, atomic batches, per-call timeout, metadata catalog and truthful compact write responses. Inventor 2027 is the first host; older add-ins return UNSUPPORTED_HOST. See docs/testing/drawing-phase1.md for acceptance gaps and the disposable live fixture.
