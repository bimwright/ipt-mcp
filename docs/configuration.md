# Configuration, Response Budgets, and Logging

Configuration precedence is: **CLI flags** override **environment variables**, which override `--config <path>` **JSON** values.

## Runtime Settings (v2.6.2)

| Setting | Default | CLI / JSON |
|---|---|---|
| `send_code` | on | `--enable-send-code` / `--disable-send-code`; `enableSendCode` |
| Call-log files | off | `--enable-call-log` / `--disable-call-log`; `enableCallLog` |
| Toolsets | `all` (19 toolsets) | `--toolsets <csv>`; `toolsets` |
| Read-only | off | `--read-only`; `readOnly` |
| ToolBaker | on | `--disable-toolbaker`; `enableToolBaker` |
| Adaptive bake | off | `--enable-adaptive-bake`; `enableAdaptiveBake` |
| Disable GitHub update checks (server and add-in) | off | `--disable-update-check` / `--enable-update-check`; `disableUpdateCheck` |
| Response guard | on | `--enable-output-guard` / `--disable-output-guard`; `enableOutputGuard` |
| Warning / strong warning / budget | 65536 / 262144 / 1048576 bytes | `--output-warning-bytes`, `--output-strong-warning-bytes`, `--output-budget-bytes`; `outputWarningBytes`, `outputStrongWarningBytes`, `outputBudgetBytes` |
| Transport cap | 5000000 bytes | `--max-response-bytes`; `maxResponseBytes` |
| Per-command timeout | 30000 ms | `--timeout-ms`; `timeoutMs` |
| Spill retention | 36 hours | `--spill-retention-hours`; `spillRetentionHours` (invalid values fall back to 36) |
| Target selector | auto (single live host) | `--target <selector>`; `target` |
| Isolated data root | `%LOCALAPPDATA%\Bimwright\ipt-mcp` | `--local-app-data <path>` (CLI only, for isolated probes/tests) |

## Environment Variables

| Variable | Scope | Purpose |
|---|---|---|
| `BIMWRIGHT_INVENTOR_TARGET` | Server | Initial target selector (`pid:<n>`, `id:<target_id>`, or 4-digit year `2022-2027`). |
| `BIMWRIGHT_INVENTOR_TOOLSETS` | Server | Comma-separated toolsets or `all`. |
| `BIMWRIGHT_INVENTOR_READ_ONLY` | Server + Add-in | Set to `1` / `true` to register and allow only read-only tools. |
| `BIMWRIGHT_INVENTOR_PLUGIN_READ_ONLY` | Add-in | Host-side read-only enforcement (`1`). |
| `BIMWRIGHT_INVENTOR_ENABLE_SEND_CODE` | Server | Set to `0` / `false` to hide the `code` toolset (including iLogic source authoring). |
| `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE` | Add-in | Host-side kill switch (`1`) returning `SEND_CODE_DISABLED`. |
| `BIMWRIGHT_INVENTOR_ENABLE_TOOLBAKER` | Server | Set to `0` to disable both `toolbaker` and `toolbaker_write`. |
| `BIMWRIGHT_INVENTOR_ENABLE_ADAPTIVE_BAKE` | Server | Set to `1` to enable adaptive script bake suggestions. |
| `BIMWRIGHT_INVENTOR_CALL_LOG_ENABLED` | Server | Set to `1` / `true` to enable redacted call-log files. |
| `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_CALL_LOG` | Add-in | Set to `1` to veto call-log file writing in the add-in. |
| `BIMWRIGHT_INVENTOR_EXPORT_ROOT` | Server + Add-in | Additional allowed root folder for file exports and captures (restart Inventor and client). |
| `BIMWRIGHT_INVENTOR_MASK_LONG_TOKENS` | Server + Add-in | Default on (`1`). Set to `0` on trusted machines if 24+ char identifiers must stay readable in errors/journals. |
| `BIMWRIGHT_INVENTOR_ENABLE_TOAST` | Add-in | Override `enableToast` from `iptmcp.config.json`. |
| `BIMWRIGHT_DISABLE_UPDATE_CHECK` | Server + Add-in | Set to `1` / `true` / `yes` / `on` to disable GitHub release checks across both server and add-in (overrides `disableUpdateCheck` in `iptmcp.config.json`). |
| `BIMWRIGHT_INVENTOR_TIMEOUT_MS` | Server | Per-command timeout in milliseconds (default `30000`). |
| `BIMWRIGHT_INVENTOR_MAX_RESPONSE_BYTES` | Server | Transport response size cap in bytes (default `5000000`). |
| `BIMWRIGHT_INVENTOR_OUTPUT_GUARD` | Server | Enable/disable the agent output budget guard (transport cap still applies). |
| `BIMWRIGHT_INVENTOR_OUTPUT_WARNING_BYTES` | Server | Output warning threshold (default `65536`). |
| `BIMWRIGHT_INVENTOR_OUTPUT_STRONG_WARNING_BYTES` | Server | Strong output warning threshold (default `262144`). |
| `BIMWRIGHT_INVENTOR_OUTPUT_BUDGET_BYTES` | Server | Final MCP result budget (default `1048576`). |
| `BIMWRIGHT_INVENTOR_SPILL_RETENTION_HOURS` | Server | Lifetime for spill files under `%LOCALAPPDATA%\Bimwright\ipt-mcp\spill` (default `36`). |
| `BIMWRIGHT_CACHE_SEND_CODE_BODIES` | Add-in | Set to `1` to keep `send_code` source bodies in memory for History inspection and re-run. |
| `BIMWRIGHT_PERSIST_SEND_CODE_BODIES` | Add-in | Set to `1` (with call logging enabled) to persist bake-redacted `send_code` bodies to `send-code-journal.jsonl`. |
| `BIMWRIGHT_PERSIST_SEND_CODE_BODIES_TTL` | Add-in | Retention TTL for persisted `send_code` bodies (e.g. `4h`, `2d`; default `4h`). |
| `BIMWRIGHT_KEEP_ALL_LOGS` | Server + Add-in | Env-only (`1` / `true` / `yes` / `on`). Disables automatic log, journal, report, and capture pruning (see below). |

## Add-in UI Language

`uiLanguage` in `%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json`: `auto` (default, follows Inventor's own language), `en` or `es`. The ribbon **Status** dialog writes it. It changes on-screen text only, never what the agent receives. See [docs/host-ui.md](host-ui.md#language).

## Response Guard and Spill Files

- The final MCP output guard warns at 64 KiB / 256 KiB and enforces a 1 MiB UTF-8 result budget by default.
- Oversized read responses return `RESPONSE_TOO_LARGE` and ask the caller to narrow the query.
- Completed typed writes retain compact truthful effects (`response_compacted=true`) and instruct the caller not to replay the mutation.
- Oversized `inventor_send_code` and `inventor_run_baked_tool` outputs spill redacted payloads to `%LOCALAPPDATA%\Bimwright\ipt-mcp\spill` and return `response_file`, `spill_schema`, `readback_required=true`, and `mutation_applied: null`. Read the file rather than re-running the script.
- Passing `--disable-output-guard` removes the 1 MiB agent budget while keeping the 5 MiB transport fence active. See [docs/testing/drawing-phase1.md](testing/drawing-phase1.md) for detailed guard behavior.

## Call Logging, Rotation, and Retention

- Call-log files are **off by default**. Enable them with `--enable-call-log` or `BIMWRIGHT_INVENTOR_CALL_LOG_ENABLED=1`; the server forwards the flag to the add-in unless `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_CALL_LOG=1` vetoes it.
- The add-in writes redacted call records to `%LOCALAPPDATA%\Bimwright\ipt-mcp\mcp-calls.jsonl`. In-memory History remains available even when file logging is off. History re-runs do not persist call logs.
- `send_code`, `ilogic_run_snippet`, and `ilogic_upsert_rule` source bodies are redacted to `{code_hash, code_length}` in call logs by default. iLogic source has no recovery journal and redacted iLogic entries cannot be re-run from History.
- Plugin, gateway, `ipt-mcp.log` (secrets and paths redacted before writing), and `send-code-journal.jsonl` segments rotate before exceeding 5 MiB UTF-8. Each generated group retains at most 100 MiB for 30 days using timestamped archives under a cross-process lock. Startup maintenance runs even when call logging is off (without turning it on) and never touches config, recovery state, models, or user exports. See [PRIVACY.md](../PRIVACY.md) for the full local data inventory and update-check opt-out details.
- Generated view captures in `captures\` are retained for 30 days and capped at 200 MB (explicit `output_path` files are never deleted).
- **Keep-all switch (`BIMWRIGHT_KEEP_ALL_LOGS=1`):** Set in the user environment and restart both Inventor and the MCP client to skip automatic pruning of call logs, `send-code-journal.jsonl`, saved reports (500-report cap), and generated captures. Files still rotate so nothing is overwritten, and disk usage grows without bound. This does not turn on a disabled recorder or change body TTL; spill files, checkpoints, code modules, ToolBaker data, and discovery files keep their normal cleanup.

## Allowed Export Paths

File export and capture tools require absolute `output_path` targets inside an allowed root: the user profile directory, `%TEMP%`, or a custom root configured via `BIMWRIGHT_INVENTOR_EXPORT_ROOT` (restart Inventor and the MCP client after setting it).
