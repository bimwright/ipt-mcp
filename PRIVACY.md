# Privacy and Data Notice

`ipt-mcp` is a local-only, open-source Model Context Protocol (MCP) gateway for Autodesk Inventor 2022-2027, maintained as an independent open-source project by BIMwright.

## Summary

- **No telemetry or analytics:** `ipt-mcp` does not collect usage metrics, crash reports, license pings, account identifiers, or CAD model contents. BIMwright operates no cloud relay or backend server for `ipt-mcp`.
- **One outbound network destination (GitHub release checks, default ON, opt-out supported):** The only outbound HTTP requests `ipt-mcp` makes go to `https://api.github.com/repos/bimwright/ipt-mcp/...` to check whether a newer stable release is available.
- **Local storage only:** Configuration, session discovery files, optional call logs, reports, spill files, captures, ToolBaker data, and user-saved modules/skills stay under your own Windows user profile (`%LOCALAPPDATA%\Bimwright\ipt-mcp\`) and your Inventor model folders (for opt-in checkpoints).
- **AI client boundary:** Any CAD part, assembly, BOM, parameter, iLogic, or drawing data read by `ipt-mcp` tools is returned to the MCP client (AI app) you connect. Transmission of that data to an LLM provider is controlled solely by your AI app and its provider terms.

## Outbound Network Activity

By default, `ipt-mcp` checks GitHub's public REST API for stable releases through two paths:

1. **Inventor add-in (`Bimwright.Ipt.Plugin`):** On Inventor startup, sends `GET https://api.github.com/repos/bimwright/ipt-mcp/releases/latest` (`User-Agent: ipt-mcp-update-check`, no auth headers, no model or user identifiers) at most once every **24 hours**, and with a **4-hour** cooldown when you open History. Failures are silent and cached in `update-check.json`.
2. **MCP server (`ipt-mcp.exe`):** Offline by default. Sends `GET https://api.github.com/repos/bimwright/ipt-mcp/releases/latest` (plus tag metadata endpoints `/git/ref/tags/<tag>` and `/git/tags/<sha>`) with `User-Agent: ipt-mcp/<version>` only when an AI client calls `inventor_health(check_updates=true)`.

GitHub receives the standard HTTPS connection metadata (your public IP address, request timestamp, and User-Agent header) under GitHub's own privacy statement.

### How to Disable All Update Checks

To disable GitHub release checks across **both** the MCP server and the Inventor add-in at the same time:

- **Shared config file (recommended):** Add `"disableUpdateCheck": true` to `%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json` (or in your `--config <path>` JSON file), then restart your MCP client (the add-in reads `iptmcp.config.json` automatically).
- **Windows environment variable:** Set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` (also accepts `true`, `yes`, or `on`) in your Windows user or system environment so both `Inventor.exe` and `ipt-mcp.exe` inherit it.
- **Server-only CLI / client env:** Pass `--disable-update-check` to `ipt-mcp.exe`, or set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` in your MCP client's server `env` block (note: MCP client `env` blocks reach the server process only, not `Inventor.exe`).

Precedence follows standard `ipt-mcp` configuration rules: **CLI** (`--disable-update-check` / `--enable-update-check`) > **environment** (`BIMWRIGHT_DISABLE_UPDATE_CHECK`) > **JSON** (`disableUpdateCheck`). When disabled, `inventor_health(check_updates=true)` makes no network request and reports `update.reason = "disabled_by_config"` and `update_guidance.mode = "disabled"`.

## Local Data Stored on Your PC

All runtime files live under `%LOCALAPPDATA%\Bimwright\ipt-mcp\` unless noted otherwise. None of these files are uploaded by `ipt-mcp`.

| Location | Default | What is stored | Retention and controls |
|---|---|---|---|
| `iptmcp.config.json` | When preferences change | Add-in UI settings (toast appearance/position, branding, snooze date, `disableUpdateCheck`, optional `reportsShareFrom` display name if entered in Reports Share dialog) | Kept until edited or purged |
| `inventor-<year>-<pid>.json` (and legacy `inventor-<year>.json`) | While Inventor MCP is running | Local PID, TCP port or Named Pipe name, process start time, per-session random auth token (ACL-restricted to current Windows user) | Removed on clean shutdown; stale files cleaned up |
| `update-check.json` | When update check is ON | Last check timestamp, latest release tag/URL, skipped version | Overwritten in place |
| `ready-shown.txt` | When toasts are ON | Local date stamp for the once-per-day ready notice | Overwritten in place |
| `ipt-mcp.log` | Always | Bounded MCP session/feature diagnostics; secrets (`SecretMasker`), PEM blocks, and Windows/UNC/Unix paths and Inventor filenames (`BakeRedactor`) are redacted before writing | 5 MiB rotate, 30 days / 100 MiB (unless `BIMWRIGHT_KEEP_ALL_LOGS=1`) |
| `ipt-mcp-calls.jsonl`, `mcp-calls.jsonl`, `send-code-journal.jsonl` | **OFF** | Opt-in redacted tool-call records (`--enable-call-log`) and opt-in TTL-bounded `send_code` body journal (`BIMWRIGHT_PERSIST_SEND_CODE_BODIES=1`); `send_code` and iLogic source bodies default to length + SHA-256 only | 5 MiB rotate, 30 days / 100 MiB per group (unless `BIMWRIGHT_KEEP_ALL_LOGS=1`) |
| `reports\` | When agent sends reports | Local clickable agent reports shown in Inventor Reports window | Capped at 500 reports unless `BIMWRIGHT_KEEP_ALL_LOGS=1` |
| `spill\` | On oversized `send_code` or baked-tool outputs | Temporary spill files for large script or baked-tool outputs | Auto-deleted after 36 hours (`--spill-retention-hours`) |
| `captures\` | On view/sheet capture | Generated raster view/sheet captures | 30 days / 200 MB cap unless `BIMWRIGHT_KEEP_ALL_LOGS=1` |
| `baked\` (`bake.db`, `audit.jsonl`) | When ToolBaker runs | Local ToolBaker registry, suggestions, and audit trail | Disable via `--disable-toolbaker` / `BIMWRIGHT_INVENTOR_ENABLE_TOOLBAKER=0` |
| `modules\`, `skills\` | When user saves them | Local user-created C# helper modules and workflow skills | Kept until deleted |
| Model checkpoint folder (next to model) | Opt-in (`inventor_save_checkpoint`) | Local CAD checkpoint copy and metadata sidecar including Inventor user name (`GeneralOptions.UserName`) or Windows username (`Environment.UserName`) | Managed by `inventor_manage_checkpoints` |

### Deleting Local Data

To remove all local `ipt-mcp` data:

- **Windows Setup uninstaller:** Open **Windows Settings -> Apps -> Installed apps -> ipt-mcp -> Uninstall** and choose **Delete them as well** (or pass `/PURGE` silently).
- **PowerShell script:** Run `uninstall-all.ps1 -Purge`.
- **Manual cleanup:** Close Inventor and your MCP clients, then delete `%LOCALAPPDATA%\Bimwright\ipt-mcp\`. Your `.ipt` / `.iam` / `.idw` / `.ipn` project files are never modified by uninstallation.

## Third-Party AI Clients and Legal Compliance Responsibility

`ipt-mcp` runs strictly on your local machine and acts as a bridge between Autodesk Inventor and the MCP client you choose (such as Claude, Codex, Antigravity, or a local LLM client).

- **Outbound CAD data is controlled by your AI client:** When you ask an AI client to inspect parts, assemblies, BOMs, parameters, iProperties, iLogic rules, or drawings, the tool results returned by `ipt-mcp` are sent by your AI client to your configured LLM provider, which may process data outside your country.
- **User and organizational compliance (including Vietnam regulations):** If you use `ipt-mcp` on projects containing personal data, proprietary/regulated mechanical designs, or public/critical infrastructure engineering data, you are responsible for ensuring compliance with applicable laws and contractual obligations before connecting a cloud AI provider. For users in Vietnam, this includes evaluating:
  - Cross-border personal data transfer and data-controller obligations under the **Law on Personal Data Protection No. 91/2025/QH15** (and implementing decrees such as Decree 356/2025/ND-CP).
  - Core and important data classification and cross-border transfer controls under the **Law on Data No. 60/2024/QH15** (and Decision 20/2025/QD-TTg).
  - Human-in-the-loop oversight and professional engineering accountability for AI-assisted design/engineering workflows under the **Law on Artificial Intelligence No. 134/2025/QH15** (and Decision 33/2026/QD-TTg).
- **Built-in risk-reduction controls:** Use `--read-only` (and `BIMWRIGHT_INVENTOR_PLUGIN_READ_ONLY=1`) to prevent model writes and exports, `--disable-send-code` (and `BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1`) to block arbitrary C#/iLogic execution, `"disableUpdateCheck": true` (or `BIMWRIGHT_DISABLE_UPDATE_CHECK=1`) for air-gapped environments, and consider a self-hosted/local LLM endpoint when project data must not leave your network.

## Related Documents

- [SECURITY.md](SECURITY.md): Threat model, token authentication, path policies, and secret masking.
- [docs/safety.md](docs/safety.md): Permissions, 41-tool read-only allowlist, target/document pinning, and `inventor_health`.
- [docs/configuration.md](docs/configuration.md): Full CLI, environment variable, and JSON config reference.
- Website privacy policy (for `bimwright.dev` and feedback submissions): https://bimwright.dev/privacy
