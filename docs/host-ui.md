# Host UI: Smart Toasts, Reports, and Command History

When Autodesk Inventor is visible, the in-process add-in provides non-intrusive activity feedback, task reports, ribbon controls, and command history without blocking Inventor's main STA thread.

## Smart Activity Toast Card

- **Single shared card:** Command results update one compact light-styled activity card with the latest tool name and rolling **Success / Failed / Capture** counters (matching the shared card design used by `rvt-mcp` and `dwg-mcp`).
- **Counters:** Captures are a subset of successes (including `inventor_capture_view` with `inline=true`). Failures include soft script failures and rolled-back batches. Read and write calls use blue accents; a recorded failure keeps the card accent red.
- **Thumbnails:** Successful image captures display a centered thumbnail inside a fixed frame; clicking it opens the saved image file.
- **Title and PID identity:** The card title always names the gateway, Inventor year, and latest calling agent (for example `ipt-mcp 2027 - Claude`). Hovering fades in `PID <n>` beside the title so you can match it to the selected session.
- **Lifetime and hover behavior:** Activity cards expire after **20 seconds** by default (configurable to 10, 20, 30, or 60 seconds in **Status -> Toast duration -> Apply**, stored as `toastIdleSeconds`). Real pointer movement over the card pauses expiry and rearms the full interval on leave; appearing under a stationary cursor does not count as hover. Clicking the card opens **History** and dismisses it; clicking `x` only dismisses it.
- **Excluded signals:** `inventor_health` never triggers a toast. **Agent connected** is a status notification that does not increment counters or replace an active card or report.
- **Threading and focus:** Built with code-only WPF on a dedicated STA UI thread using an unowned, no-activate window with zero Inventor COM calls on the UI thread. Toasts never steal focus, hide while Inventor is minimized or showing a modal dialog, and stay topmost over other desktop apps when Inventor is visible. Toast UI labels stay in English regardless of README language.

## Agent Task Reports (`inventor_report_task_result`)

To report the outcome of a finished multi-step job, the agent calls `inventor_report_task_result` with a unique `task_id` (1-80 chars), `outcome` (`completed`, `failed`, or `cancelled`), single-line `summary` (1-120 chars), and optional Markdown `body` (max 32 KiB UTF-8).

- **Toast summary card:** Replaces the shared card slot, displays **Agent reported**, and expires after **8 seconds** (paused on real hover, rearmed on leave). It does not increment activity counters; the next tool call starts a new activity card.
- **Queue bypass:** Task reports touch no Inventor API and bypass the Inventor command queue, so they still arrive while a long `inventor_send_code` script holds the main thread.
- **Persistence:** Saved as JSON files under `%LOCALAPPDATA%\Bimwright\ipt-mcp\reports\` (newest 500 kept unless `BIMWRIGHT_KEEP_ALL_LOGS=1` is set), recording write tools run since the previous report. Resending the same `task_id` from the same session replaces that report. `inventor_get_report_history` reads saved reports back even when Inventor is not reachable.
- **Reminders:** Model-changing tool results include a `_report` reminder until the agent submits a report (reads, open/close/save, checkpoints, and exports carry none). Reports are agent-reported, not independently verified.

## Ribbon Controls and Preferences

From the Inventor ribbon (**Bimwright -> MCP**):

- **Toasts:** Enable or disable toasts (clicking **Toasts** while snoozed resumes toasts for today).
- **Status:** Opens diagnostics, **Toast duration** (10 / 20 / 30 / 60 s), and **Pause for today**.
- **Pause for today / Resume:** Available on an expanded card or in **Status**; silences non-critical toasts and connection notifications for the current local calendar day (`toast_shown=false` when paused).
- **Toast Brand:** Off by default (`showBranding`). When enabled, reserves a bottom row that wipes in the BIMwright wordmark on real hover (respecting Windows animation settings).

Preferences persist in `%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json` (`enableToast`, `toastSnoozedDate`, `toastIdleSeconds`, `showBranding`). `BIMWRIGHT_INVENTOR_ENABLE_TOAST` overrides `enableToast`. Retired `toastTheme` / `BIMWRIGHT_INVENTOR_TOAST_THEME` settings are ignored. Malformed config files are never overwritten.

## MCP Command History and Transport Lifecycle

- Open **History** from the ribbon or by clicking an activity card to inspect recent calls in memory (available even when file logging is disabled).
- `send_code`, `ilogic_run_snippet`, and `ilogic_upsert_rule` bodies are redacted by default. Opt into in-memory caching (`BIMWRIGHT_CACHE_SEND_CODE_BODIES=1`) or journaled recovery (`BIMWRIGHT_PERSIST_SEND_CODE_BODIES=1`, warning that recovered bodies are bake-redacted) if re-running `send_code` from History is needed. See [docs/configuration.md](configuration.md).
- Transport startup reserves the endpoint before advertising readiness. Stopping closes live connections and cancels queued work that has not started (up to 64 queued/executing STA items), while work already running on Inventor's STA thread finishes cleanly. On `TIMEOUT` or disconnect, check `inventor_health` and `inventor_get_document_state` before retrying writes.
