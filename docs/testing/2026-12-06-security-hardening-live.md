# Security hardening and v2.5.3 parity live check - 2026-12-06

Native live verification of the security, transport, path policy, argument guard, inline MCP image capture, collectible `send_code` assembly unloading, and unit inspection changes merged in PR #29 (`d741f18`), PR #32 (`e084038`), and PR #33 (`fce34dd`). This is a scoped live verification record on Inventor 2027, not a cross-year release certification.

## Tested builds

- **Pass 1 (full suite + ceiling stress):** `master` at `e084038` (`2.5.2+e0840384...`), installed via `scripts/package-client-setup.ps1` + `scripts/install.ps1` (self-contained `ipt-mcp.exe` + real-interop `Bimwright.Ipt.Plugin.Inv27.dll`).
- **Pass 2 (PR #33 review-fix smoke):** `master` at `fce34dd` (`2.5.2+fce34dda...`), installed via `scripts/package-client-setup.ps1` + `scripts/install.ps1`, matching `server` and `plugin` identities verified via `inventor_health`.
- **Host:** Autodesk Inventor 2027 (Windows x64, Named Pipe transport, single Windows user, same elevation).
- **Documents:** Disposable metric/imperial `.ipt` and `ISO.idw` files created under `%TEMP%`, closed without saving, and removed after each run.

## Pass 1 - Full functional suite (`e084038`, 31/31 PASS)

| Area | Check | Result |
|---|---|---|
| Transport & config | Non-JSON frame written directly to Named Pipe | Dropped immediately; main session unaffected |
| Transport & config | Corrupt `--config <path>` and `--local-app-data \\evil\share\data` | Both exit fail-closed before MCP initialize |
| Session policy | `--read-only` mode | 39 tools exposed; `inventor_health` `host_connected: true` |
| Session policy | `--toolsets meta,document,query,feature --disable-send-code --disable-toolbaker` + `batch_execute` with `set_parameter` | Rejected before dispatch with `TOOL_DISABLED` |
| Wire compatibility | Older `v2.5.2` server (`c93dbc8`) connecting to `e084038` add-in | Connected cleanly (`host_connected: true`, Inventor 2027) |
| `ToolArgumentGuard` | `dryRun: true` typo on `inventor_save_all` and `inventor_create_part`; missing `lengthUnit` on `inventor_set_units` | Rejected in 3.9-12.8 ms with `INVALID_ARGUMENT` and `did_you_mean` |
| `ToolArgumentGuard` | Ordinary unknown key on read-only `inventor_list_open_documents` | Executed and attached `_ignored_arguments` |
| `ExportPathPolicy` | 9 COM write/export attacks (UNC, ADS, wildcard, Bimwright dir, `.ssh`, directory junction, `.exe`/`.txt` extensions, capture through junction) | 9/9 rejected; valid STEP (`9,464 B`) and STL (`684 B`) exports succeeded |
| Inline capture | `inventor_capture_view` PNG/JPEG and `inventor_capture_sheet` PNG on `ISO.idw` (`include_image=true`) | Attached verified `ImageContentBlock` (PNG `71,219 B` / `18,207 B`, JPEG `51,685 B`, SHA-256 matched disk bytes) |
| Inline capture | `.bmp`, `shots[]`, `include_image=false`, legacy `inline=true` | File-only / non-duplicated as specified |
| Units | Live Metric (`mm`) to Imperial (`in`) toggle on `inventor_health` and `inventor_get_document_state` | `display_unit_system` and `units` (`length`/`angle`/`mass`/`time`) updated immediately |
| Units | 11 live Inventor user parameters (`mm`, `in`, `deg`, `mm^2`, `mm^3`, `ul`, `s`, `min`, `kg`, `mm/s`, `MPa`) | 11/11 classified accurately into `unit_kind` |
| Collectible ALC | 50-run soak (25 repeated same-script with varying `data` + 25 distinct scripts with DTOs/`McpTaskResult`/`[JsonIgnore]`/`#line`) | 50/50 PASS; repeat cold `232.5 ms` -> hit avg `31.1 ms` (7.5x faster); `AppDomain` assemblies `226 -> 226` (`delta = 0`), `alcs = 1` |
| `BakeCompilerPolicy` | `System.Linq.Expressions` and `AsParallel()` in `inventor_send_code` | Both rejected with `INVALID_ARGUMENT` |

## Pass 1 - Ceiling stress suite (`e084038`)

| Stress category | Load tested | Observed outcome |
|---|---|---|
| Heavy COM + SAT | 50 solid bodies (`build_solids`), 54 mixed-unit parameters, 50-body `export_bodies_sat(verify=true)` | 50/50 bodies (`1.97 s`), 54/54 params (`31.2 ms`), 50/50 SAT verified (`max_vol_err = 0.0`, `818 ms`) |
| Capture resolution & cap | `1920x1080`, `2560x1440`, `4096x4096`, tight `--max-response-bytes 20000`, `12` and `13` `shots[]` | `1080p` (`894 KB`) and `1440p` (`1.37 MB`) attached inline; `4096x4096` (`3.99 MB` PNG) and `20 KB` cap fell back cleanly to file-only; `12 shots[]` passed (`9.04 s`); `13 shots[]` rejected |
| 180-run LRU-64 eviction soak | 80 distinct scripts (forcing 16 LRU evictions) + 20 cache hits + 16 evicted recompiles + 64 COM hits | 180/180 PASS; in-cache P50 `18.4 ms` vs distinct P50 `132.3 ms`; `AppDomain` assemblies `228 -> 228` (`delta = 0`), `alcs = 1`, Working Set `-6.4 MB` |
| Detach & loop guard | Depth 50 vs 70, reference cycle, direct/nested COM `doc`, 2,500-row DTO (`170 KB` spill), >100k nodes, infinite `while(true)` (`timeout_ms=1500`) | All 7 cases behaved cleanly; loop guard stopped at `1,321 ms`, `health` responsive in `19.9 ms` |
| Pipe concurrency & flood | 1.1 MiB UTF-8 frame drop, 12-connection malformed flood, `4x10` (`MaxConnections=4`) and `8x5` over-saturation, queued client disconnect, 100 adversarial guard calls | `40/40` and `40/40` concurrent calls passed (0 errors), 1.1 MiB frame dropped cleanly, queued disconnect left `pending = 0`, guard blocked `100/100` with 0 secret leaks (P50 `4.7 ms`) |

## Pass 2 - PR #33 review-fix live smoke (`fce34dd`, 10/10 PASS)

| Check | Result |
|---|---|
| Runtime identity (`server` + `plugin`) | `2.5.2+fce34dda6567` on both sides (`revision_alignment: match`) |
| Bare `--config` and `--config --read-only` | Both exit fail-closed |
| `batch_execute` with server-only `switch_target` / `list_bake_suggestions` | Returns `INVALID_ARGUMENT` (not `TOOL_DISABLED`) |
| `create_part(dry_run=true)` with UNC `save_as` / `template` | Rejected before `File.Exists` in `6-11 ms` |
| `export_sat` `.exe`, `export_bodies_sat` into Bimwright dir, `\\<MachineName>\C$`, `CONIN$.step` | All rejected (`INVALID_ARGUMENT`) |
| `kOunceMassUnits` user parameter | Classified as `unit_kind: "other_physical"` + `value_database` (no `value_mm3`) |
| `Parameter.Expression.Trim()` / `.Contains("mm")` vs static `Expression.Constant(1)` | Property access allowed; static `Expression.*` blocked |
| 9-run detach check (3x `ExpandoObject`, 3x `JRaw(doc)`, 3x `JRaw(anon)`) | `ExpandoObject` returned JSON object; `JRaw(doc)` refused as live COM object; `JRaw(anon)` detached; `roslyn` assemblies `17 -> 17` (`delta = 0`), `alcs = 1` |
| `capture_sheet(inline=true)` > 256 KiB vs `include_image=true` | `inline=true` returned `inline_omitted: true` with 1 content block (no image block); `include_image=true` attached 2 blocks with matching SHA-256 |
| Cleanup | Disposable part/drawing closed without saving; Inventor idle (`has_active_document: false`, `host_busy: false`) |

## Observations that are not regressions

- Scripts that explicitly use the C# `dynamic` keyword emit a `CallSite` binder cached statically by .NET's `Microsoft.CSharp.RuntimeBinder` in the default ALC, which pins that script's collectible ALC until process exit. Strongly-typed scripts (including `ExpandoObject` accessed via `IDictionary<string, object?>`, `JRaw`, and anonymous DTOs) unload with zero retained assemblies.

## Not run

- Live verification on Autodesk Inventor 2022-2024 (`net48` loopback TCP) and Inventor 2025-2026 (`net8.0-windows7.0` Named Pipe); `net48` and `net8` paths were checked via host-free unit tests and multi-TFM compilation only.
- Same-user cross-elevation UAC test (elevated MCP client vs. normal Inventor) and cross-user Windows session isolation (covered by host-free transport tests).
