# Smart toast verification

Public behavior, motion contract, and verification coverage for the single activity card.
The card is the one rvt-mcp and dwg-mcp show (same window, counters, thumbnail and wordmark code); only the host around it is Inventor-specific. Live checks below predate that switch and are limited evidence, not a claim about the currently deployed add-in or a release certification.

## Behavior covered

- One card. Tool results share it and roll **Success / Failed / Capture / Report** counters. Capture counts a successful `capture_view` (including inline) and is not added again on top of Success. A failure sticks the accent red until the card closes. The card uses the rvt-mcp optical glass: a small card with the app line and the latest tool that expands on hover, a light (default) or dark theme, glass opacity 50-100 % and a short ripple on the status orb coloured by the latest result. The mark in the orb is a green tick for a success, blue for a capture, violet for a report and a red cross for any failure; it is written stroke by stroke, and results that come fast show the finished mark at once. Nothing on the card uses a WPF `Effect` or `OpacityMask`. Clicking a counter on the expanded card filters its rows; clicking it again shows all. The card title is `Inventor {year}` (or `Inventor {year} | {Agent}` when an agent name is present; hovering fades in `PID {pid}`), the line under it names the latest tool. Both show at once.
- The card idles for 20 seconds by default after the latest result. Status offers 10, 20, 30 or 60 seconds; Apply saves `toastIdleSeconds` and the next result or pointer leave uses the new duration. A failed save keeps the previous duration active, shows an error and allows retry. A real pointer move pauses the deadline; leaving rearms the full interval. A card shown under a stationary cursor is not a hover. In the last 10 seconds a thin streak of light runs once around the card's rim; a new result takes it away, and it is hidden while the pointer is on the card.
- Tool results go through `McpToastManager.ScheduleRender`: the first one draws at once, a burst is drawn at most every 60 ms, and its last state is always drawn. Status cards, previews, resets and a parked card coming back use `Render` and draw at once. Opening or closing the card resizes its window once.
- Clicking the card body does nothing; × dismisses. Only a report row is clickable: it opens that report in the Reports window and leaves the card open. A successful `capture_view` that saved a local image also shows it as a thumbnail, centred in one fixed frame whatever its shape; clicking the thumbnail opens the file. Captures are read and decoded off the toast thread: while the next one loads, the shown capture stays and is the one a click opens, and a click during the cross-fade opens nothing. A path that is not a real local image never renders.
- **Agent connected**, the toast on/off confirmation and the appearance preview (Status ▸ Appearance or Glass opacity) are status cards. They do not change counters and do not cover an open activity card; the preview updates a status card already showing.
- `inventor_report_task_result` (`query`, read-only) takes `task_id` (1-80 characters), `outcome` (`completed` / `failed` / `cancelled`), and a single-line `summary` (1-120 characters, control/format characters rejected). It does not modify the model. The server saves the report first and sends the add-in its `report_id`; the report becomes a row of the activity card titled by the outcome, counted under Success and Report; the card keeps the normal duration. A report from an older server (no `report_id`) is a plain success row. `toast_shown` is true when a card was retained, including while Inventor is minimized or behind a dialog.
- A minimized or modal-blocked frame holds the card hidden and shows it with the same counts once the frame is usable. A hidden or destroyed frame, or invisible Inventor, gets no card. Inventor has no Idling event, so a 100 ms tracker on the dedicated toast thread restores a parked card and follows the owner frame. The card remains unowned and never calls Inventor COM from that thread. Monitor bounds are cached; a display change, a taskbar or docked bar changing on Inventor's own monitor, or the start of a drag refreshes them. A taskbar change on another monitor is picked up by the next drag.
- Status offers independent Left/Right and Top/Bottom alignment, dragging by the title row (on by default; `toastDragEnabled: false` turns it off) and Reset position. Default: 16 DIP inside the owner's top-left corner. Saved DIP offsets are relative to that corner; monitor clamping does not rewrite them. The card opens downward. It opens upward, as a mirror image, only when the tallest card (hover rows, capture and wordmark) does not fit below the resting card and there is more space above; the corner does not matter. A card that opens upward has its free room above from the start, so opening and closing never move or resize its window. An open card keeps its side; it is chosen again at rest, after a drop and after a corner change. A new card slides in from above, or from below when it opens upward, and leaves the same way.
- Deliberate hover opens the activity timeline after 140 ms; leaving has 120 ms grace. It displays up to three virtualized rows, keeps earlier scroll position and follows new results at the bottom. Entries retain bounded/redacted summaries, completion time and measured duration. New results glide/fade/pop when motion is enabled; reduced motion and Remote Desktop sessions update directly.
- `inventor_report_task_result` is STA-independent: it answers on the listener thread, so the report still lands while the STA is jammed behind a timed-out `send_code`.
- `inventor_health` does not toast.
- `ipt-mcp is ready` is a status card for the first Inventor session of a local day: 20 seconds, body `Inventor {year}`. `ConnectionWatch` asks once a second, before it reports a connection, so **Agent connected** replaces it; it never covers activity. The day is kept in `ready-shown.txt` in the data root, which all Inventor sessions share. With toasts off or paused at the first check the session is decided at once: no card, the day stays free, and turning toasts on later does not bring the card up.
- Appearance is `toastTheme` (`light`, the default, or `dark`; a legacy `auto` and any other value read as `light`, and Inventor's own theme is not read; the same value themes the Reports window, live) and `toastOpacity` (50-100, step 2, default 80). The retired `BIMWRIGHT_INVENTOR_TOAST_THEME` is ignored, and nothing samples the screen behind the card.

## Brand motion contract

Off by default. The ribbon choice persists as `showBranding` in `iptmcp.config.json` and is restored at the next start. `McpToastWindow` reveals `BrandAssets` on a real hover:

- The wordmark uses 10 DIP SemiBold text. Its row stays collapsed until a real hover, and is omitted with branding off. The title (`Inventor {year}`, plus agent when known and `PID {pid}` on hover) is visible either way.
- No fade when the card appears. A real hover starts one after 140 ms, together with the rest of the expanded card: 200 ms, quadratic ease-out, up to alpha 0.8. Leaving fades the wordmark out over 150 ms.
- Updates, reflow, and a further hover while the wordmark is already revealed do not replay the fade.
- With Windows' **Animate controls and elements** setting disabled, or in a Remote Desktop session, the wordmark settles directly at alpha 0.8, and the card opens and closes without a fade.
- The **Toast Brand** ribbon button is disabled while toasts are off and keeps its pressed state.

## Verification

Automated test commands:

```bash
# The card, identical to the rvt-mcp / dwg-mcp harness: a console app, exit code 0 = every check passed
dotnet run --project tests/Bimwright.Ipt.Toast.Tests -c Release
# Only the lightweight-card contract: no effects, window resizes, burst drawing, background thumbnails, Remote Desktop
dotnet run --project tests/Bimwright.Ipt.Toast.Tests -c Release -- --lightweight
# Interactive preview with simulated results (no Inventor, no model edits)
dotnet run --project tests/Bimwright.Ipt.Toast.Tests -c Release -- --demo
# The Inventor-specific host (dedicated thread, anchoring, parking, bursts, display changes, ready card) and the update card on net48, net8 and net10
dotnet test tests/Bimwright.Ipt.Toast.Wpf.Tests -c Debug
# Host-free model: card state machine, content builder, layout, config, status text, source policy
dotnet test tests/Bimwright.Ipt.Tests -c Debug --filter "FullyQualifiedName~Toast|FullyQualifiedName~StatusText|FullyQualifiedName~ToolActivity"
```

The harness is a Windows-only STA console app using the production card window and manager with real WPF and no Inventor
dependency; it needs the .NET 10 SDK and an interactive session, and briefly shows test cards. Exit code 0 requires all of:

- One merged body for outcome and context, keeping errors and capture hints and dropping blank or duplicate context.
- The five-row card: title names the app (`Inventor`, or the instance identity such as `Inventor 2027`, plus `| <Agent>` when known and `PID <pid>` on hover), the line under it names the latest tool,
- Daily pause (`Pause for today` / `Resume` on expanded card and in `ToastPositionForm` **Status**, persisting `toastSnoozedDate` in `iptmcp.config.json`), ribbon resume behavior, and server `client_name` forwarding, Success | Failed | Capture counters are spread evenly with the first lined up with the tool line, the brand row is right-aligned, and the height never depends on the result text.
- Odometer counters: only changed digits roll, a new value continues the roll, a number that gains a digit widens gradually, a burst settles on the last value without resizing the card, and unchanged counters do not animate.
- Thumbnail: centred on both axes in one fixed frame, opens with the card growing around it, cross-fades to the next capture, fades out before the card closes, ends fully open after an interrupted close, and never animates when Windows animation effects are off. A path outside the local-image policy never renders.
- The × background stays transparent on hover; the wordmark fades in on hover and out on leave. Reduced-motion preferences are honoured and every animation clock is released on close.
- `ActivityAggregator → McpToastManager` sets finite coordinates before `Show`, never animating from WPF's default `NaN` position (the failure that crashed rvt-mcp's card on Revit 2027).
- A stationary pointer baseline is filtered; 100 results land in one card that updates without replaying the enter animation; a card is replaced during its fade; closing is synchronous.
- Status mark: its colour and shape follow the latest result, it is written over time on a new card, a burst or reduced motion shows the finished mark at once, and it is finished before the card glides to another corner or is dragged.
- Rim light: one lap in the last 10 seconds before the card closes. It hides while the pointer holds the card, never changes the card's size, stays off with reduced motion and stops when the card closes.
- Opening side: downward unless the tallest card does not fit below and there is more space above. The header never moves, an upward card never moves or resizes its window, and its free room lets clicks through and stays inside the work area. A drop chooses the side again. The slide follows the side.
- Ready card (`--ready-card` runs only this): `ipt-mcp is ready` and the Inventor year are shown in full.
- A status card uses the shared slot and × dismisses it; a report row click reaches the host with its report id and leaves the card open.
- Optical glass and appearance: the violet Report counter, counter filters, the report orb ripple, the 50-100 % glass opacity preview, the light/dark theme and the card view model bindings (no WPF binding errors).

`--demo` opens the same window and manager with simulated results (no Inventor calls or model edits): ten successes play
automatically, two counted as captures (one wide, one tall), with controls to replay, burst, add an error, show a status
card, cycle the instance title, or reset. Hover pauses the 60-second preview idle timer.

Automated results (2026-09-29): the harness passes all 18 checks; `Bimwright.Ipt.Toast.Wpf.Tests` 5 passed on each of
net48, net8.0 and net10.0; `Bimwright.Ipt.Tests` 736 passed, 0 failed with `BIMWRIGHT_INVENTOR_MASK_LONG_TOKENS`
unset (three secret-masking tests in `ServerLoggerTests` / `ResponseSpillTests` assume it is unset).

Limited live checks on Inventor 2027, made before the card was replaced by the shared one, covered write, read,
error, and task-result card accents; the delayed wordmark wipe; and `inventor_report_task_result` responding while
ordinary commands queued behind a busy STA. They do not establish coverage for the current card or for every
supported Inventor year.

## Remaining coverage

- Run a 100-call `inventor_list_open_documents` burst: one window, counters that match the calls, and no further windows after the calls return.
- While a card is open, change the resolution or display scaling, plug in or remove a monitor, and move or resize the taskbar: it stays anchored to the Inventor frame. Repeat in a Remote Desktop session, where the card must not animate.
- Minimize or a modal dialog parks the card; restoring shows the same counts and a fresh idle deadline. A stationary cursor on restore does not count as a hover.
- Live-check the v2.6.0 card in Inventor 2027 (and 2025, the other installed year): title `Inventor {year}`, position over the graphics view versus the home page, the capture thumbnail and its click, success/error glyphs, × dismissing, dragging by default (including across monitors and a drop after a lost mouse capture), the Light / Dark theme on the card and an open Reports window, the footer gear opening Status, the opacity slider preview (the card parks while the modal Status dialog is open), a `completed` / `failed` / `cancelled` report row opening the Reports window at that report, the ribbon Reports button, a report saved while the window is open appearing without a click, the Open document / All documents filter following the active document, Wide / Compact and text size kept after closing and reopening Inventor, Copy text, Delete after its confirmation, and the ribbon's two stacks of small icon buttons on the light and dark Inventor themes (History keeping its place when its count changes).
