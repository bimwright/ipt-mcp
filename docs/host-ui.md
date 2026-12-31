# Host UI: Smart Toasts, Reports, and Command History

When Autodesk Inventor is visible, the in-process add-in provides non-intrusive activity feedback, task reports, ribbon controls, and command history without blocking Inventor's main STA thread.

## Smart Activity Toast Card

- **Single shared card:** Command results update one compact activity card (300 DIP wide) with the app/agent line and the latest tool name at rest, expanding on hover to show the rolling **Success / Failed / Capture / Report** counters (named without dots). It has the optical-glass look of `rvt-mcp`: a small "island" card with a short ripple on the status orb coloured by the latest result, in a light (default) or dark theme. A burst of results is drawn at most about 16 times a second and always ends on the latest counts.
- **Counters:** Captures are a subset of successes (including `inventor_capture_view` with `inline=true`). Failures include soft script failures and rolled-back batches. Reports count agent task reports (see below). Clicking a counter on the expanded card shows only those calls; clicking it again shows all. A prior failure is counted in the expanded card rather than leaving a red border on the resting card.
- **Thumbnails:** Successful image captures display a centered thumbnail inside a fixed 156 px frame with a hairline rounded border, without cropping or dark side bars; clicking it opens the saved image file. The image loads in the background; until it appears, the card keeps showing, and opening, the previous capture.
- **Latest result at a glance:** The mark on the left is a green tick for a success, a blue tick for a capture, a violet tick for an agent report, and a red cross for anything that failed.
- **App line and PID identity:** The card always names the app, Inventor year, and latest calling agent (for example `Inventor 2027 - Claude`) above the tool name, so toasts from several Autodesk apps are told apart at a glance. Hovering fades in `PID <n>` beside it so you can match it to the selected session.
- **Lifetime and hover behavior:** Activity cards expire after **20 seconds** by default (configurable to 10, 20, 30, or 60 seconds in **Status -> Toast -> Toast duration**, stored as `toastIdleSeconds`). A card that holds a report uses the same duration. Real pointer movement over the card pauses expiry and rearms the full interval on leave; appearing under a stationary cursor does not count as hover; leaving the expanded card collapses it. Clicking the card body does nothing; clicking `x` dismisses it. Open **History** from the ribbon.
- **Coming and going:** A new card slides in from above and leaves the same way; a card that opens upward comes from below instead. Later results update the same card without sliding it.
- **Time left:** A thin streak of light runs once around the card in the last 10 seconds before it closes. A new result takes it away, because the card then stays longer. It is hidden while the pointer is on the card, and off when Windows animations are off or over Remote Desktop.
- **Opens where there is room:** The card opens downward. When the full card, with a capture, does not fit below it and there is more space above, it opens upward as a mirror image. The place of the card decides, not the corner set in **Status**. The header stays under the pointer either way, and the direction is checked again after each drag.
- **Footer:** The expanded card ends with **Pause for today** on the left and a gear on the right that opens **Status** on its **Toast** tab; the card stays open.
- **Dragging:** Drag the card by its title row (on by default). The drop is kept even when the mouse capture is lost after the drag started. The card can be dragged to any monitor, including mixed DPI and monitors left of or above the primary; it stays there and comes back inside the primary work area when that monitor is unplugged.
- **Ready for the day:** The first Inventor session of each day shows `ipt-mcp is ready` with the Inventor year for 20 seconds, once per computer. It waits until the Inventor window is usable, and an agent that connects replaces it. A session that starts with toasts off or paused stays silent and leaves the card to a later one.
- **Excluded signals:** `inventor_health` never triggers a toast. **Agent connected** is a status notification that does not increment counters or replace an active card or report.
- **Threading and focus:** Built with code-only WPF on a dedicated STA UI thread using an unowned, no-activate window with zero Inventor COM calls on the UI thread. Toasts never steal focus, hide while Inventor is minimized or showing a modal dialog, and stay topmost over other desktop apps when Inventor is visible. UI labels follow the language chosen in **Status** (English or Spanish).

## Agent Task Reports (`inventor_report_task_result`)

To report the outcome of a finished multi-step job, the agent calls `inventor_report_task_result` with a unique `task_id` (1-80 chars), `outcome` (`completed`, `failed`, or `cancelled`), single-line `summary` (1-120 chars), and optional Markdown `body` (max 32 KiB UTF-8).

- **Row on the activity card:** The report becomes a row of the shared card, titled by its outcome (**Task completed**, **Task failed** or **Task cancelled**) with the summary. It counts under **Success** and under the violet **Report** counter; the card keeps the normal duration. Clicking the report row opens that report in the **Reports** window; the card stays open.
- **Reports window:** Ribbon **Bimwright -> MCP -> Reports**, or a report row on the card. The same window as `dwg-mcp` and `rvt-mcp`: reports grouped by day, newest first, with the outcome, time, document, task and a *Self-reported by the agent* chip over the Markdown body (headings, lists, tables, code, collapsible sections), then the write calls recorded for the report. **Open document** lists the reports whose recorded writes ran on the active Inventor document, plus reports that recorded none; **All documents** lists every report. **Wide** (list beside the report) and **Compact** (one column) views, text size 90-150 % (Ctrl+Plus, Ctrl+Minus, Ctrl+0), **Share** (exports a portable `.bwreport` file with agent-written body only, no local recorded calls, secrets masked, 2 MiB max), **Import** or drag-and-drop onto the window (stores under `%LOCALAPPDATA%\Bimwright\ipt-mcp\reports\imported\`, up to 200 files, matched by normalized model filename for **Open document**, invisible to `inventor_get_report_history`), **Copy text**, and **Delete** (a second click confirms; it deletes that report's file). Note: `ipt-mcp` reports do not carry element hyperlinks in v1, so shared reports are read-only for review. A report saved while the window is open appears without a click. Closing hides the window; its view, size, position and text size are kept in `reportsWindow` (and the remembered **From** name in `reportsShareFrom`). It runs on the History UI thread and never calls Inventor; the add-in tells it the active document's name.
- **Queue bypass:** Task reports touch no Inventor API and bypass the Inventor command queue, so they still arrive while a long `inventor_send_code` script holds the main thread.
- **Persistence:** Saved as JSON files under `%LOCALAPPDATA%\Bimwright\ipt-mcp\reports\` (newest 500 kept unless `BIMWRIGHT_KEEP_ALL_LOGS=1` is set), recording write tools run since the previous report. Resending the same `task_id` from the same session replaces that report. `inventor_get_report_history` reads saved reports back even when Inventor is not reachable.
- **Reminders:** Model-changing tool results include a `_report` reminder until the agent submits a report (reads, open/close/save, checkpoints, and exports carry none). Reports are agent-reported, not independently verified.

## Ribbon Controls and Preferences

From the Inventor ribbon (**Bimwright -> MCP**), laid out like `rvt-mcp`'s: small buttons with drawn icons in two stacks, **Toasts / History / Toast Brand** and **Reports / Status**:

- **Toasts:** Enable or disable toasts (clicking **Toasts** while snoozed resumes toasts for today).
- **Status:** Opens the Status window, laid out like `rvt-mcp`'s Settings window. It does not block Inventor: commands keep running and the activity card keeps showing while it is open. Like History, it is a separate window with its own taskbar button, so it can go behind Inventor; Escape closes it. Every choice applies and is saved at once; a choice that cannot be saved says so on its row.
  - **General:** whether the add-in is ready, the time of the last MCP call, the target id (with **Copy**) and its pipe or port; the **Language** selector (**Automatic (Inventor)**, **English**, **Español**; see [Language](#language)); whether `send_code` and the read-only lock are on; privacy notes and the config file path.
  - **Toast:** activity notifications on or off, **Pause for today**, branding, **Appearance** (Light, the default, or Dark; it themes both the card and the Reports window, and an open Reports window changes at once), **Glass opacity** (50-100%, default 80%; the card previews the value while the slider moves and it is saved when released), position, dragging, **Reset position** and **Toast duration** (10 / 20 / 30 / 60 s). The gear on the activity card opens this tab.
  - **About:** the add-in version, license and links to GitHub.
- **Reports:** Opens the Reports window (see above).
- **Pause for today / Resume:** Available on an expanded card or in **Status**; silences non-critical toasts and connection notifications for the current local calendar day (`toast_shown=false` when paused).
- **Toast Brand:** Off by default (`showBranding`). When enabled, a bottom row fades in the BIMwright wordmark on real hover. Like the other card animations, the fade is off when Windows animations are off or Inventor runs in a Remote Desktop session.

Preferences persist in `%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json` (`enableToast`, `toastSnoozedDate`, `toastIdleSeconds`, `showBranding`, `toastTheme` = `light` / `dark` (any other value, including a legacy `auto`, reads as `light`), `toastOpacity` = 50-100, position keys, `uiLanguage` = `auto` / `en` / `es` (see [Language](#language)), `reportsWindow` for the Reports window, `reportsShareFrom` for the remembered Share sender name; dragging the card by its title row is on unless `toastDragEnabled` is `false`). `BIMWRIGHT_INVENTOR_ENABLE_TOAST` overrides `enableToast`; the retired `BIMWRIGHT_INVENTOR_TOAST_THEME` is ignored. Malformed config files are never overwritten.

## Language

The add-in UI is available in English and Spanish. Choose the language in **Status -> General -> Language**, or set `uiLanguage` in `iptmcp.config.json`:

- `auto` (default, and any unknown value): Inventor's own language when the add-in has it, otherwise English.
- `en` or `es`: that language, whatever Inventor uses.

Dates and numbers in Spanish follow the Windows regional format when it is a Spanish one.

The choice is saved when you select it. The toast and the open Status, Reports and History windows change at once; the ribbon buttons change the next time Inventor starts, because Inventor sets their captions only once. An update card that is already open keeps its language.

Only on-screen text is translated. Tool names, error codes and messages, everything returned to the MCP client, logs and saved reports stay in English, with the same number format in every language.

## MCP Command History and Transport Lifecycle

- Open **History** from the ribbon to inspect recent calls in memory (available even when file logging is disabled).
- `send_code`, `ilogic_run_snippet`, and `ilogic_upsert_rule` bodies are redacted by default. Opt into in-memory caching (`BIMWRIGHT_CACHE_SEND_CODE_BODIES=1`) or journaled recovery (`BIMWRIGHT_PERSIST_SEND_CODE_BODIES=1`, warning that recovered bodies are bake-redacted) if re-running `send_code` from History is needed. See [docs/configuration.md](configuration.md).
- Transport startup reserves the endpoint before advertising readiness. Stopping closes live connections and cancels queued work that has not started (up to 64 queued/executing STA items), while work already running on Inventor's STA thread finishes cleanly. On `TIMEOUT` or disconnect, check `inventor_health` and `inventor_get_document_state` before retrying writes.
