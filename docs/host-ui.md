# Host UI: Smart Toasts, Reports, and Command History

When Autodesk Inventor is visible, the in-process add-in provides non-intrusive activity feedback, task reports, ribbon controls, and command history without blocking Inventor's main STA thread.

## Smart Activity Toast Card

- **Single shared card:** Command results update one compact activity card with the latest tool name and rolling **Success / Failed / Capture / Report** counters. It has the optical-glass look of `rvt-mcp`: a one-row "island" capsule that expands on hover, with a soft status wave coloured by the latest result, in a light (default) or dark theme.
- **Counters:** Captures are a subset of successes (including `inventor_capture_view` with `inline=true`). Failures include soft script failures and rolled-back batches. Reports count agent task reports (see below). Clicking a counter on the expanded card shows only those calls; clicking it again shows all. A recorded failure keeps the card accent red.
- **Thumbnails:** Successful image captures display a centered thumbnail inside a fixed 156 px frame with a hairline rounded border, without cropping or dark side bars; clicking it opens the saved image file.
- **Title and PID identity:** The card title always names the gateway, Inventor year, and latest calling agent (for example `ipt-mcp 2027 - Claude`). Hovering fades in `PID <n>` beside the title so you can match it to the selected session.
- **Lifetime and hover behavior:** Activity cards expire after **20 seconds** by default (configurable to 10, 20, 30, or 60 seconds in **Status -> Toast duration -> Apply**, stored as `toastIdleSeconds`). A card that holds a report uses the same duration. Real pointer movement over the card pauses expiry and rearms the full interval on leave; appearing under a stationary cursor does not count as hover; leaving the expanded card collapses it. Clicking the card body does nothing; clicking `x` dismisses it. Open **History** from the ribbon.
- **Footer:** The expanded card ends with **Pause for today** on the left and a gear on the right that opens **Status** (the toast settings), as the ribbon button does; the card stays open.
- **Dragging:** Drag the card by its title row (on by default). The drop is kept even when the mouse capture is lost after the drag started. The card can be dragged to any monitor, including mixed DPI and monitors left of or above the primary; it stays there and comes back inside the primary work area when that monitor is unplugged.
- **Excluded signals:** `inventor_health` never triggers a toast. **Agent connected** is a status notification that does not increment counters or replace an active card or report.
- **Threading and focus:** Built with code-only WPF on a dedicated STA UI thread using an unowned, no-activate window with zero Inventor COM calls on the UI thread. Toasts never steal focus, hide while Inventor is minimized or showing a modal dialog, and stay topmost over other desktop apps when Inventor is visible. Toast UI labels stay in English regardless of README language.

## Agent Task Reports (`inventor_report_task_result`)

To report the outcome of a finished multi-step job, the agent calls `inventor_report_task_result` with a unique `task_id` (1-80 chars), `outcome` (`completed`, `failed`, or `cancelled`), single-line `summary` (1-120 chars), and optional Markdown `body` (max 32 KiB UTF-8).

- **Row on the activity card:** The report becomes a row of the shared card, titled by its outcome (**Task completed**, **Task failed** or **Task cancelled**) with the summary. It counts under **Success** and under the violet **Report** counter; the card keeps the normal duration. Clicking the report row opens that report in the **Reports** window; the card stays open.
- **Reports window:** Ribbon **Bimwright -> MCP -> Reports**, or a report row on the card. The same window as `dwg-mcp` and `rvt-mcp`: reports grouped by day, newest first, with the outcome, time, document, task and a *Self-reported by the agent* chip over the Markdown body (headings, lists, tables, code, collapsible sections), then the write calls recorded for the report. **Open document** lists the reports whose recorded writes ran on the active Inventor document, plus reports that recorded none; **All documents** lists every report. **Wide** (list beside the report) and **Compact** (one column) views, text size 90-150 % (Ctrl+Plus, Ctrl+Minus, Ctrl+0), **Copy text**, and **Delete** (a second click confirms; it deletes that report's file). A report saved while the window is open appears without a click. Closing hides the window; its view, size, position and text size are kept in `reportsWindow`. It runs on the History UI thread and never calls Inventor; the add-in tells it the active document's name.
- **Queue bypass:** Task reports touch no Inventor API and bypass the Inventor command queue, so they still arrive while a long `inventor_send_code` script holds the main thread.
- **Persistence:** Saved as JSON files under `%LOCALAPPDATA%\Bimwright\ipt-mcp\reports\` (newest 500 kept unless `BIMWRIGHT_KEEP_ALL_LOGS=1` is set), recording write tools run since the previous report. Resending the same `task_id` from the same session replaces that report. `inventor_get_report_history` reads saved reports back even when Inventor is not reachable.
- **Reminders:** Model-changing tool results include a `_report` reminder until the agent submits a report (reads, open/close/save, checkpoints, and exports carry none). Reports are agent-reported, not independently verified.

## Ribbon Controls and Preferences

From the Inventor ribbon (**Bimwright -> MCP**), laid out like `rvt-mcp`'s: small buttons with drawn icons in two stacks, **Toasts / History / Toast Brand** and **Reports / Status**:

- **Toasts:** Enable or disable toasts (clicking **Toasts** while snoozed resumes toasts for today).
- **Status:** Opens diagnostics, position, **Appearance** (Light, the default, or Dark; it themes both the card and the Reports window, and an open Reports window changes at once), **Glass opacity** (70-100%, default 80%; the card previews the value while the slider moves and it is saved when released), **Toast duration** (10 / 20 / 30 / 60 s), and **Pause for today**.
- **Reports:** Opens the Reports window (see above).
- **Pause for today / Resume:** Available on an expanded card or in **Status**; silences non-critical toasts and connection notifications for the current local calendar day (`toast_shown=false` when paused).
- **Toast Brand:** Off by default (`showBranding`). When enabled, reserves a bottom row that wipes in the BIMwright wordmark on real hover (respecting Windows animation settings).

Preferences persist in `%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json` (`enableToast`, `toastSnoozedDate`, `toastIdleSeconds`, `showBranding`, `toastTheme` = `light` / `dark` (any other value, including a legacy `auto`, reads as `light`), `toastOpacity` = 70-100, position keys, `reportsWindow` for the Reports window; dragging the card by its title row is on unless `toastDragEnabled` is `false`). `BIMWRIGHT_INVENTOR_ENABLE_TOAST` overrides `enableToast`; the retired `BIMWRIGHT_INVENTOR_TOAST_THEME` is ignored. Malformed config files are never overwritten.

## MCP Command History and Transport Lifecycle

- Open **History** from the ribbon to inspect recent calls in memory (available even when file logging is disabled).
- `send_code`, `ilogic_run_snippet`, and `ilogic_upsert_rule` bodies are redacted by default. Opt into in-memory caching (`BIMWRIGHT_CACHE_SEND_CODE_BODIES=1`) or journaled recovery (`BIMWRIGHT_PERSIST_SEND_CODE_BODIES=1`, warning that recovered bodies are bake-redacted) if re-running `send_code` from History is needed. See [docs/configuration.md](configuration.md).
- Transport startup reserves the endpoint before advertising readiness. Stopping closes live connections and cancels queued work that has not started (up to 64 queued/executing STA items), while work already running on Inventor's STA thread finishes cleanly. On `TIMEOUT` or disconnect, check `inventor_health` and `inventor_get_document_state` before retrying writes.
