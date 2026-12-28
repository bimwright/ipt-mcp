<!-- mcp-name: io.github.bimwright/ipt-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/ipt-mcp.png" alt="ipt-mcp" width="160" />
</p>

<h1 align="center">ipt-mcp</h1>

<p align="center">
  Local Model Context Protocol (MCP) gateway for Autodesk Inventor 2022-2027.
</p>

<p align="center">
  <a href="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/ipt-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#supported-versions"><img src="https://img.shields.io/badge/Inventor-2022--2027-F5A300" alt="Inventor 2022-2027" /></a>
  <a href="#tools"><img src="https://img.shields.io/badge/MCP-155%20tools-6C47FF" alt="MCP 155 tools" /></a>
  <a href="https://github.com/bimwright/ipt-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/ipt-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  English | <a href="README.vi.md">Tiếng Việt</a> | <a href="README.zh-CN.md">简体中文</a> | <a href="README.ja.md">日本語</a>
</p>

## Overview

`ipt-mcp` connects MCP-capable AI clients (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, and other stdio MCP clients) directly to a local Autodesk Inventor 2022-2027 CAD session through its native .NET API. Model parametric parts, compose and inspect assemblies, automate native drawings, drive Excel parameters, Standard iParts, sheet fabrication, and iLogic, or run C# scripts locally with no cloud relay.

| Aspect | Details |
|---|---|
| Host application | Autodesk Inventor 2022-2027 (Windows) |
| Architecture | .NET 10 MCP stdio server + in-process per-year Inventor add-in (STA marshaled) |
| Local transport | Loopback TCP (2022-2024) and Named Pipe (2025-2027), token-authenticated |
| Tool surface | 155 typed tools across 19 toolsets (149 with `--disable-send-code`), plus C# scripting and ToolBaker |
| Safety controls | `--read-only` mode (41 read-only tools), explicit PID/document pinning, output budgets, checkpoints |
| MCP protocol | MCP stdio (Tools, Prompts, explicit permission annotations, response budgets) |
| License | Apache-2.0 |

## Capabilities

| Area | What you can do |
|---|---|
| Parametric parts and sketches | Create sketches, lines, circles, arcs, rectangles, text, constraints, and sketch point dimensions; extrude, revolve, loft, sweep, fillet, chamfer, hole, pattern, combine, or build full parts from JSON recipes (`inventor_create_part`, `inventor_build_solids`). |
| Parameters, iProperties, Excel, iParts | Read/edit model and user parameters, link and reload `.xlsx` parameter tables, inspect iProperties and mass properties, and manage Standard iPart factories and Excel catalogs. |
| Assemblies and verification | Place single or batch occurrences, author iMates, add constraints, configure design views and appearances, and run BOM, DOF, constraint health, interference, and minimum-distance clearance checks. |
| Native drawings | Create `.idw`/`.dwg` sheets, base/projected/section/detail views, attached dimensions, balloons, notes, symbols, custom tables, view sketches, document-local styles, PNG sheet captures, and PDF/DWG/DXF exports. |
| Sheet fabrication and iLogic | Author sheet fabrication parts, faces, flanges, cutouts, thickness overrides, trial unwraps, and flat patterns; inspect and run internal/external iLogic rules, commands, and undo. |
| Export and visual inspection | Control camera and view states, capture multi-angle PNGs, derive lightweight envelopes, and export STEP, STL (whole document, or named solids per body for CFD such as OpenFOAM), ACIS SAT (Revit interop), and DXF. |
| C# scripting, ToolBaker, host UI | Execute synchronous Roslyn C# (`inventor_send_code`) with reusable code modules, bake repeated workflows via ToolBaker, and monitor live WPF activity toasts, command history, and saved task reports. |

## Showcase

[![Native Inventor drawing produced with ipt-mcp: assembly and exploded views, sections, details, dimensions, parts lists and a BIMwright title block](.github/assets/showcase/inventor-assembly-drawing.png)](.github/assets/showcase/inventor-assembly-drawing.png)

*Native Autodesk Inventor 2027 mechanical assembly and installation drawing (15 views, 111 native dimensions, 21 item tags, 2 parts lists, custom title block) created and refined through an agent-driven `ipt-mcp` workflow with human review. Click to inspect full resolution (`4096 x 2893`).*

Benchmark records and verification scope: [docs/benchmarks/README.md](docs/benchmarks/README.md) ([v0.2.1 Inventor 2027 live record](docs/benchmarks/v0.2.1-inventor-2027.md)).

Example prompts you can run immediately:

- "Inspect the active assembly BOM, list any sick constraints, check interference, and summarize clearances below 5 mm."
- "Create a parametric mounting bracket part in mm with a 4-hole bolt pattern driven by user parameters, then report mass properties."
- "Link `C:/parts/flange.xlsx` starting at `A6` to the active part, verify parameter readback, and capture an isometric preview."
- "Inspect the active drawing sheets and views, align annotation styles locally, and capture sheet 1 as PNG."

## Quick Start

### Option 1: Agent-assisted install

Paste this prompt into an AI agent with local terminal access (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, ...):

```text
Check the current version of Inventor in this PC and install the BIMwright ipt-mcp latest release for me
```

### Option 2: Manual install (Windows Setup or PowerShell ZIP)

**Windows Setup (.exe, from v2.6.1):** download `IptMcp.Setup-<tag>-win-x64.exe` from [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest), close Inventor, run the file, then choose your Inventor versions and the AI apps to connect. No administrator rights are needed. The file is not code-signed yet, so compare it with its `.sha256` file if Windows asks before running it. To remove it later, use **Windows Settings -> Apps -> Installed apps -> ipt-mcp**.

**PowerShell Setup ZIP:**

1. **Download latest release:** open [GitHub Releases](https://github.com/bimwright/ipt-mcp/releases/latest), download `IptMcp.Setup-<tag>-win-x64.zip` (and `.zip.sha256` to verify), and extract it to a folder.
2. **Run the installer:** close Inventor, open PowerShell in the extracted folder, preview with `-WhatIf`, then install:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

3. **Or build and install from source:** clone this repository, build the server (no Inventor required) or package the add-ins (no Inventor required either; `-Years` limits the Inventor years), then run `install.ps1`:

```powershell
git clone https://github.com/bimwright/ipt-mcp.git
cd ipt-mcp
dotnet build src/server -c Release
pwsh -NoProfile -File .\scripts\package-client-setup.ps1 -Years 2026
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

**Verify:** wire `%LOCALAPPDATA%\Bimwright\ipt-mcp\server\current\ipt-mcp.exe` in your AI client, restart the client, open a file in Inventor, and ask your agent to run `inventor_get_document_info`.

**Agent finds no Inventor?** Inventor blocks a new add-in until you allow it, and may not say so. In Inventor open **Tools > Add-Ins**, select **Bimwright Inventor MCP &lt;year&gt;**, clear **Block**, tick **Loaded/Unloaded** and **Load Automatically**, click **OK**, then restart Inventor.

Full setup details (checksum verification, upgrades, uninstall, build from source, per-client wiring): [docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md).

## Architecture

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP over stdio
  v
Bimwright.Ipt.Server (.NET 10 console gateway; no Inventor SDK dependency)
  |  Loopback TCP (2022-2024) or Named Pipe (2025-2027) + session token
  v
Bimwright.Ipt.Plugin.InvNN (per-year ApplicationAddInServer inside Inventor.exe)
  |  InventorStaDispatcher (hidden message-only WinForms STA marshaling)
  v
Autodesk Inventor .NET API (2022-2027)
```

- Two local Windows processes: the MCP server builds and tests without Inventor installed; per-year add-ins compile from shared `src/shared/**` source against real `Autodesk.Inventor.Interop.dll`.
- STA-thread safe: because Inventor has no Revit-style `ExternalEvent`, commands marshal onto Inventor's main STA thread via `InventorStaDispatcher`, while WPF toasts run on a separate dedicated STA UI thread.
- Full design, discovery, and wire protocol details: [ARCHITECTURE.md](ARCHITECTURE.md).

## Supported Versions

| Version | Target Framework | Transport | Verification Status |
|---|---|---|---|
| 2022-2023 | `net48` | Loopback TCP | Build-verified against Autodesk Inventor API reference assemblies (not live-tested) |
| 2024 | `net48` | Loopback TCP | Live-verified (per-year shell compiled from shared source) |
| 2025-2026 | `net8.0-windows7.0` | Named Pipe | Live-verified (avoids Windows loopback firewall prompt) |
| 2027 | `net10.0-windows7.0` | Named Pipe | Live-verified (native .NET 10 host target, `UseInventorAssemblyContext`) |

Release packages include prebuilt add-ins for all six years (`2022-2027`, listed in `manifest.json`); live verification covers Inventor `2024-2027`, while `2022-2023` are build-verified only. Always use 4-digit calendar years (`2022-2027`), never legacy version codes.

## Tools

| Toolset | Default | Read-only | Count | Examples |
|---|---:|---:|---:|---|
| `meta` | Yes | 3 | 6 | `inventor_list_available_targets`, `inventor_get_current_target`, `inventor_switch_target`, `inventor_get_workflow`, `inventor_save_skill` |
| `query` | Yes | 12 | 12 | `inventor_health`, `inventor_get_document_state`, `inventor_list_bodies`, `inventor_probe_brep` |
| `document` | Yes | 0 | 12 | `inventor_new_part`, `inventor_open_document`, `inventor_save_document`, `inventor_save_checkpoint` |
| `parameters` | Yes | 3 | 7 | `inventor_list_parameters`, `inventor_set_parameter`, `inventor_link_excel_table`, `inventor_reload_excel_table` |
| `properties` | Yes | 3 | 4 | `inventor_get_iproperty`, `inventor_set_iproperty`, `inventor_list_iproperty_sets`, `inventor_get_mass_properties` |
| `sketch` | Yes | 0 | 11 | `inventor_create_sketch`, `inventor_draw_rectangle`, `inventor_add_sketch_point_dimension`, `inventor_close_sketch` |
| `feature` | Yes | 0 | 17 | `inventor_extrude`, `inventor_fillet`, `inventor_hole`, `inventor_create_part`, `inventor_build_solids`, `inventor_batch_execute` |
| `export` | Yes | 1 | 12 | `inventor_capture_view`, `inventor_export_step`, `inventor_export_sat`, `inventor_export_dxf`, `inventor_view_fit` |
| `assembly` | Yes | 0 | 9 | `inventor_place_occurrence`, `inventor_place_occurrences`, `inventor_add_constraint`, `inventor_create_design_view` |
| `assembly_query` | Yes | 7 | 7 | `inventor_audit_model`, `inventor_get_assembly_bom`, `inventor_list_constraints`, `inventor_check_interference`, `inventor_measure_min_distance` |
| `drawing_query` | Yes | 2 | 2 | `inventor_get_drawing_info`, `inventor_find_view_geometry` |
| `drawing` | Yes | 0 | 20 | `inventor_new_drawing`, `inventor_add_drawing_view`, `inventor_add_section_view`, `inventor_add_drawing_dimension`, `inventor_export_drawing` |
| `sheet_fabrication_query` | Yes | 1 | 1 | `inventor_sheet_fabrication_info` |
| `sheet_fabrication` | Yes | 0 | 7 | `inventor_new_sheet_fabrication_part`, `inventor_sheet_fabrication_flange`, `inventor_flat_pattern`, `inventor_unwrap_try` |
| `ilogic` | Yes | 4 | 8 | `inventor_ilogic_list_rules`, `inventor_ilogic_run_rule`, `inventor_list_commands`, `inventor_undo` |
| `ipart` | Yes | 1 | 8 | `inventor_get_ipart_info`, `inventor_create_ipart_factory`, `inventor_sync_ipart_excel`, `inventor_generate_ipart_members` |
| `code` | Yes | 1 | 6 | `inventor_send_code`, `inventor_save_code_module`, `inventor_list_code_modules`, `inventor_ilogic_upsert_rule` |
| `toolbaker` | Yes | 3 | 3 | `inventor_list_baked_tools`, `inventor_list_bake_suggestions`, `inventor_create_bake_issue_draft` |
| `toolbaker_write` | Yes | 0 | 3 | `inventor_run_baked_tool`, `inventor_accept_bake_suggestion`, `inventor_dismiss_bake_suggestion` |

Default startup (`--toolsets all`) exposes **155 tools** (**149** with `--disable-send-code`; **41** under `--read-only`). Use `--toolsets <csv>` to narrow exposure.
Complete 155-tool catalog: [docs/tools.md](docs/tools.md). Benchmarks: [docs/benchmarks/README.md](docs/benchmarks/README.md).

## Safety and Permissions

- Local-only loopback transport authenticated by a per-session random token (never exposed by MCP meta tools).
- Explicit PID and active-document confirmation required before writes (`inventor_switch_target(target="pid:<n>", verify=true)`).
- `--read-only` removes all write and code-execution tools at registration time, leaving only the 41 read-only tools.
- `inventor_send_code` and iLogic source authoring are gated by `--disable-send-code` and the host kill switch `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1`.
- Never approve broad `mcp__ipt-mcp__*` wildcards; use the test-verified 41-tool read-only allowlist in [docs/safety.md](docs/safety.md).
- Detailed security, auto mode, ToolBaker policy, response budgets, and opt-in logging: [docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md) | [docs/toolbaker.md](docs/toolbaker.md).

## Documentation

| Document | Topic |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Process model, STA marshaling, discovery, Roslyn scripting, wire protocol |
| [AGENTS.md](AGENTS.md) | Agent installation, update verification, and operating instructions |
| [docs/install.md](docs/install.md) | Setup ZIP, checksums, upgrades, uninstall, build from source, Not Redistributed |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Configuration for Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw |
| [docs/tools.md](docs/tools.md) | Full catalog of all 155 MCP tools, document targeting, selectors, dialogs |
| [docs/configuration.md](docs/configuration.md) | CLI flags, environment variables, response budgets, spill files, call logging |
| [docs/safety.md](docs/safety.md) | Target pinning, verified 41-tool read-only allowlist, permissions, C#/iLogic policy, health |
| [PRIVACY.md](PRIVACY.md) | Zero-telemetry architecture, GitHub update-check opt-out, local data inventory, AI client boundary |
| [docs/host-ui.md](docs/host-ui.md) | Smart WPF activity toasts, task reports, ribbon toggles, command history |
| [docs/workflows.md](docs/workflows.md) | Parametric parts, Excel tables, iParts, assemblies, drawings, sheet fabrication, smoke checklist |
| [docs/toolbaker.md](docs/toolbaker.md) | ToolBaker self-evolution lifecycle, dispatch policy, and code modules |
| [docs/benchmarks/README.md](docs/benchmarks/README.md) | Public live benchmark records and verification scope |
| [CHANGELOG.md](CHANGELOG.md) | Version history and release notes |

Problems or feedback: <https://bimwright.dev/feedback>

## The bimwright Family

| Repository | Scope | License |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP gateway | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP gateway | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP gateway | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP gateway (this repository) | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | Bilingual BIM knowledge base (ISO 19650 and Vietnam BIM regulations) | CC-BY-SA 4.0 |

## License

[Apache License 2.0](LICENSE). Autodesk and Inventor are registered trademarks of Autodesk, Inc.; bimwright is an independent open-source project and is not affiliated with, sponsored by, or endorsed by Autodesk, Inc.
