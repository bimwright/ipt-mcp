#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Bimwright.Ipt.Shared.Localization
{
    /// <summary>
    /// UI string catalog of the add-in. Same call signature as rvt-mcp's L.T (key + named placeholders, "{name}" or
    /// "{name:n}" for thousands-separated numbers). English is the reference table: a key another language lacks
    /// falls back to it, an unknown key returns the key, and nothing here throws.
    /// The language is process-wide and safe to read and change from any thread: one immutable state object is
    /// swapped, and <see cref="Changed"/> tells open windows to refresh.
    /// Only on-screen text belongs here. Tool names, error codes and messages, JSON keys, logs and saved report
    /// data are read by agents and stay as they are.
    /// To add a language: copy L.Es.cs, translate it, and add one line to <see cref="Catalogs"/>.
    /// </summary>
    public static partial class L
    {
        private static readonly Dictionary<string, string> En = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["toast.connected.title"] = "Agent connected",
            ["toast.connected.summary"] = "ipt-mcp is ready",
            ["toast.activity.success"] = "Success",
            ["toast.activity.failed"] = "Failed",
            ["toast.activity.capture"] = "Capture",
            ["toast.activity.open_image"] = "Open image",
            ["toast.activity.report"] = "Report",
            ["toast.activity.filter"] = "Show only these calls. Click again to show all.",
            ["toast.activity.open_report"] = "Click to open the report",
            // Footer gear of the expanded card: it opens the Status window, where the toast settings live.
            ["ribbon.settings.text"] = "Status",
            ["settings.tab.toast"] = "Toast",
            ["settings.tab.general"] = "General",
            ["settings.tab.about"] = "About",
            ["settings.notSaved"] = "This could not be saved. The previous setting is still in use.",
            ["settings.toast.heading"] = "Activity notifications",
            ["settings.toast.enabled"] = "Show activity notifications",
            ["settings.toast.brand"] = "Show branding",
            ["settings.toast.brand.help"] = "The BIMwright wordmark appears when you point at the activity card.",
            ["settings.toast.opacity"] = "Glass opacity",
            ["settings.toast.opacity.help"] = "Adjusts the frosted glass background while keeping text crisp. Previews live on the card and saves on release.",
            ["settings.toast.theme"] = "Appearance",
            ["settings.toast.theme.help"] = "Uses Sculpted Light glass by default, or Dark Smoked glass. Applies to both the toast and the Reports window, previews live, and saves immediately.",
            ["settings.toast.theme.light"] = "Light",
            ["settings.toast.theme.dark"] = "Dark",
            // Reports window (shared with dwg-mcp and rvt-mcp; wording for Inventor documents).
            ["reports.body.collapse"] = "Collapse section:",
            ["reports.body.expand"] = "Expand section:",
            ["reports.body.next"] = "Next",
            ["reports.body.previous"] = "Previous",
            ["reports.body.rows"] = "Rows {first}–{last} of {total}",
            ["reports.calls"] = "Recorded writes ({count:n})",
            ["reports.calls.truncated"] = "More writes ran than were recorded.",
            ["reports.calls.unconfirmed"] = "script; may not have changed the model",
            ["reports.copy.button"] = "Copy text",
            ["reports.day.many"] = "{day} · {count} reports",
            ["reports.day.one"] = "{day} · 1 report",
            ["reports.day.today"] = "Today",
            ["reports.day.unknown"] = "Unknown date",
            ["reports.day.yesterday"] = "Yesterday",
            ["reports.delete.button"] = "Delete",
            ["reports.delete.confirm"] = "Confirm?",
            ["reports.detail.selectHint"] = "Select a report in the list.",
            ["reports.detail.unverified"] = "Self-reported by the agent, not verified",
            ["reports.detail.unverifiedShort"] = "Self-reported by the agent",
            ["reports.empty.noActiveDocument"] = "No active document.",
            ["reports.empty.noDrawingReports"] = "No reports for this document. Choose All to see other reports.",
            ["reports.empty.noReports"] = "No reports yet.",
            ["reports.filter.activeDrawing"] = "Open document",
            ["reports.filter.all"] = "All documents",
            ["reports.filter.label"] = "Filter reports",
            ["reports.host.process"] = "Process: {pid} - {status}",
            ["reports.host.stopped"] = "Stopped",
            ["reports.host.unavailable"] = "Endpoint unavailable",
            ["reports.link.entity"] = "Item",
            ["reports.link.otherDrawing"] = "Belongs to {drawing}",
            ["reports.link.tip.entities"] = "{count} items",
            ["reports.link.tip.handle"] = "Item {handle}",
            ["reports.link.tip.more"] = "+{count} more",
            ["reports.link.tip.select"] = "Click to select in Inventor",
            ["reports.list.count"] = "Reports: {count}",
            ["reports.list.label"] = "Report list",
            ["reports.list.otherDrawing"] = "other document",
            ["reports.mode.compact"] = "Compact view",
            ["reports.mode.wide"] = "Wide view",
            ["reports.navigation.entitiesGone"] = "The items are no longer in the document.",
            ["reports.navigation.failed"] = "Could not show the items.",
            ["reports.navigation.noExtents"] = "The items have no extents to zoom to.",
            ["reports.navigation.pending"] = "Working in Inventor…",
            ["reports.navigation.selected"] = "Selected {selected} items in {layout}.",
            ["reports.navigation.selectedSome"] = "{missing} of {total} items are no longer in the document. Selected {selected} in {layout}.",
            ["reports.newReports"] = "New reports: {count}",
            ["reports.outcome.cancelled"] = "Cancelled",
            ["reports.outcome.completed"] = "Completed",
            ["reports.outcome.failed"] = "Failed",
            ["reports.status.copied"] = "Report copied.",
            ["reports.status.copyFailed"] = "Could not copy the report.",
            ["reports.status.deleteFailed"] = "Could not delete the report.",
            ["reports.status.deleted"] = "Report deleted.",
            ["reports.status.hint"] = "Open document: reports whose writes ran on the active document.",
            ["reports.status.loadFailed"] = "Could not load reports.",
            ["reports.share.button"] = "Share",
            ["reports.share.title"] = "Share report",
            ["reports.share.from"] = "From",
            ["reports.share.note"] = "Note (optional)",
            ["reports.share.export"] = "Export…",
            ["reports.share.cancel"] = "Cancel",
            ["reports.share.fileType"] = "BIMwright Report",
            ["reports.import.tooltip"] = "Import shared reports (.bwreport). You can also drag and drop files onto this window.",
            ["reports.import.error.tooLarge"] = "File is larger than 2 MB and was not imported.",
            ["reports.import.error.invalidFormat"] = "Not a valid BIMwright report file.",
            ["reports.import.error.wrongProduct"] = "This report was created in {host}. Open it in {host}.",
            ["reports.import.error.newerVersion"] = "This file was created by a newer version of BIMwright. Update the add-in.",
            ["reports.import.error.invalid"] = "The report in this file exceeds limits and was not imported.",
            ["reports.import.error.readFailed"] = "Could not read the file.",
            ["reports.import.error.writeFailed"] = "Could not save the imported report.",
            ["reports.status.imported"] = "Report imported.",
            ["reports.status.importUpdated"] = "Imported report updated.",
            ["reports.status.importedMany"] = "Imported {imported} reports ({skipped} skipped).",
            ["reports.status.exported"] = "Report exported to {file}.",
            ["reports.status.exportFailed"] = "Could not export the report.",
            ["reports.status.exportTooLarge"] = "The export is larger than 2 MB and was not saved.",
            ["reports.status.exportInvalid"] = "The report breaks a sharing limit and was not exported.",
            ["reports.shared.chip"] = "Shared",
            ["reports.shared.from"] = "From {name}",
            ["reports.textSize.larger"] = "Larger (Ctrl+Plus)",
            ["reports.textSize.reset"] = "Reset to 100%",
            ["reports.textSize.smaller"] = "Smaller (Ctrl+Minus)",
            ["reports.textSize.title"] = "Text size",
            ["reports.textSize.tooltip"] = "Text size (Ctrl+Plus, Ctrl+Minus, Ctrl+0)",
            ["reports.textSize.value"] = "{percent}%",
            ["reports.time.today"] = "Today {time}",
            ["reports.time.updated"] = "Updated {time}",
            ["reports.time.yesterday"] = "Yesterday {time}",
            ["reports.window.close"] = "Close",
            ["reports.window.maximize"] = "Maximize",
            ["reports.window.minimize"] = "Minimize",
            ["reports.window.restore"] = "Restore down",
            ["reports.window.title"] = "Agent report",
            ["toast.status.enabled"] = "Toast notifications enabled",
            ["toast.status.enabled.summary"] = "New activity will appear here.",
            ["toast.status.disabled"] = "Toast notifications disabled",
            ["toast.status.disabled.summary"] = "New activity is hidden until toast notifications are enabled.",
            ["toast.status.saveFailed"] = "Preference could not be saved; this session is still using the new state.",
            ["settings.toast.snooze"] = "Pause for today",
            ["settings.toast.snooze.help"] = "Hides activity notifications in every Inventor on this computer until midnight. Turn off to show them again now.",
            ["toast.snooze.today"] = "Pause for today",
            ["toast.snooze.today.help"] = "Hide activity notifications in every Inventor until midnight. Turn them back on in Status or with the toast button.",
            ["toast.snooze.resume"] = "Resume",
            ["toast.snooze.resume.help"] = "Notifications are paused in every Inventor until midnight. Click to show them again now.",
            ["toast.category.query"] = "MCP · Query",
            ["toast.category.modified"] = "MCP · Modified",
            ["toast.category.script"] = "MCP · Script",
            ["toast.category.export"] = "MCP · Export",
            ["toast.category.snapshot"] = "MCP · Snapshot",
            ["toast.category.connected"] = "MCP · Connected",
            ["toast.category.failed"] = "MCP · Failed",
            ["toast.activity.header"] = "MCP · Activity",
            ["toast.activity.latest"] = "Latest",
            ["toast.activity.counts.tooltip"] = "Success / failed / images",
            ["toast.activity.recent"] = "Activity · {count:n} calls",
            ["toast.activity.recent.one"] = "Activity · 1 call",
            ["toast.generic.fields"] = "Fields: {count:n}",
            ["toast.survey.partial"] = "Survey: coverage incomplete",
            ["toast.survey.complete"] = "Survey: supported checks complete",
            ["toast.survey.review"] = "Review scope and blind spots before changes",
            ["toast.failed.default"] = "Tool call failed",
            ["toast.capture.saved"] = "Saved {fileName}",
            ["toast.capture.savedPx"] = "Saved {fileName} · {pixelSize}px {format}",
            ["toast.capture.viewId"] = "View id {viewId}",
            ["toast.capture.clickToOpen"] = "Click to open",
            ["toast.capture.imageFallback"] = "image",
            ["toast.currentView.active"] = "Active view",
            ["toast.currentView.scale"] = "Scale 1:{scale}",
            ["toast.rooms.none"] = "No rooms in model",
            ["toast.rooms.found"] = "Rooms found: {count:n}",
            ["toast.rooms.complete"] = "Room query complete",
            ["toast.rooms.placedStats"] = "Placed {placed:n}, unplaced {unplaced:n}",
            ["toast.filters.allLevelsPhases"] = "All levels · all phases",
            ["toast.filters.allLevels"] = "All levels",
            ["toast.filters.level"] = "Level: {level}",
            ["toast.filters.allPhases"] = "All phases",
            ["toast.filters.phase"] = "Phase: {phase}",
            ["toast.filters.status"] = "Status: {status}",
            ["toast.sheets.none"] = "No sheets in project",
            ["toast.sheets.found"] = "Drawing sheets: {count:n}",
            ["toast.sheets.ready"] = "Sheet list ready",
            ["toast.sheets.first"] = "First: {number} {name}",
            ["toast.sheets.more"] = "(+{count:n} more)",
            ["toast.sheets.fallback"] = "Sheets",
            ["toast.worksets.notWorkshared"] = "Model is not workshared",
            ["toast.worksets.none"] = "No worksets to list",
            ["toast.worksets.found"] = "Worksets: {count:n}",
            ["toast.worksets.complete"] = "Workset query complete",
            ["toast.worksets.active"] = "Active: {name}",
            ["toast.filter.matched"] = "Matched {count:n} {category}",
            ["toast.filter.elementsFallback"] = "elements",
            ["toast.filter.complete"] = "Element filter complete",
            ["toast.selected.count"] = "Elements selected: {count:n}",
            ["toast.selected.done"] = "Selection read",
            ["toast.sendCode.finished"] = "Script finished",
            ["toast.sendCode.detail"] = "Custom C# executed in Revit",
            ["toast.generic.completed"] = "Completed successfully",
            ["toast.generic.results"] = "Results: {count:n}",
            ["toast.generic.items"] = "Items: {count:n}",
            ["toast.generic.rows"] = "Rows: {count:n}",
            ["toast.generic.fileFallback"] = "file",
            // History Activities window (rvt-mcp parity; wording adapted for Inventor).
            ["history.window.title"] = "{brand} · MCP Command History",
            ["history.col.time"] = "Time",
            ["history.col.tool"] = "Tool",
            ["history.col.kind"] = "Kind",
            ["history.col.seconds"] = "s",
            ["history.col.status"] = "Status",
            ["history.search.placeholder"] = "Search tool, summary, or error",
            ["history.group.detail"] = "Detail",
            ["history.group.commands"] = "Commands ({count:n})",
            ["history.group.commandsFiltered"] = "Commands ({shown:n} / {total:n})",
            ["history.burst.header"] = "{range} · {count:n} commands",
            ["history.burst.headerSingle"] = "{range} · 1 command",
            ["history.toolbar.openLogs"] = "Open logs",
            ["history.toolbar.loadPast"] = "Load Latest",
            ["history.toolbar.noPastEntries"] = "No recent commands",
            ["history.toolbar.loadedPast"] = "Showing {count:n} latest commands",
            ["history.toolbar.newSession"] = "New Session",
            ["history.filter.all"] = "All",
            ["history.filter.success"] = "Success",
            ["history.filter.failed"] = "Failed",
            ["history.kind.read"] = "Read",
            ["history.kind.write"] = "Write",
            ["history.newSession.title"] = "New Session",
            ["history.newSession.confirm"] = "Clear all entries from this table? The log files will be kept.\nUse \"Load Latest\" to reload up to 200 recent commands.",
            ["history.detail.selectPrompt"] = "Select a command to view details",
            ["history.detail.historicalNote"] = "From a previous session — view only",
            ["history.section.what"] = "WHAT",
            ["history.section.input"] = "INPUT",
            ["history.section.run"] = "RUN",
            ["history.section.output"] = "OUTPUT",
            ["history.what.mode.server"] = "Server",
            ["history.what.mode.tooltip"] = "Click to show or hide the MCP server description that the LLM sees when loaded into context",
            ["history.what.serverUnavailable"] = "Server description is unavailable (no connected MCP server catalog for this tool).",
            ["history.what.serverTooltip"] = "MCP server description: this is the text the LLM sees when the MCP tool is loaded into context.",
            ["history.input.codeLines"] = "Code ({lines:n} lines)",
            ["history.input.noParams"] = "(no parameters)",
            ["history.input.noInputNeeded"] = "No input needed — this tool takes no parameters.",
            ["history.input.summaryPassed"] = "{count:n} passed",
            ["history.input.summaryDefault"] = "{count:n} default",
            ["history.input.summaryOmitted"] = "{count:n} optional",
            ["history.input.noInputShort"] = "no input",
            ["history.input.defaultsDivider"] = "defaults & optional (not passed)",
            ["history.run.status"] = "Status",
            ["history.run.kind"] = "Kind",
            ["history.run.duration"] = "Duration",
            ["history.run.inputSize"] = "Input size",
            ["history.run.outputSize"] = "Output size",
            ["history.run.tokens"] = "Est. tokens",
            ["history.run.tokensTooltip"] = "Approximate LLM token count (~4 UTF-8 bytes per token for JSON/code). When output spills to a file, only the inline summary enters the agent context.",
            ["history.run.mode"] = "Mode",
            ["history.run.origin"] = "Origin",
            ["history.run.truncated"] = "truncated",
            ["history.run.spilled"] = "spilled to file",
            ["history.batch.summary"] = "Batch · {count:n} commands",
            ["history.batch.inspectSubcommands"] = "Jump to sub-command detail:",
            ["history.batch.backToParent"] = "Back to batch_execute",
            ["history.batch.childTag"] = "sub-command {index}",
            ["history.batch.childNote"] = "Part of a batch_execute call — select the parent batch to re-run.",
            ["history.batch.skipped"] = "Skipped",
            ["history.batch.skippedReason"] = "Not executed (stopped after an earlier failure in the batch).",
            ["history.batch.outcomeUnknown"] = "Unknown",
            ["history.batch.outcomeUnknownNote"] = "Per-command result unavailable because the parent batch output was spilled or truncated.",
            ["history.batch.rolledBack"] = "rolled back",
            ["history.output.noOutput"] = "(no output)",
            ["history.output.unknownError"] = "Unknown error",
            ["history.output.showingRows"] = "Showing {shown:n} of {total:n} rows",
            ["history.output.errorPayload"] = "Response payload",
            ["history.output.truncatedNote"] = "Output truncated at 10 KiB in history view",
            ["history.output.spilledBanner"] = "Saved to local spill file",
            ["history.output.copyPath"] = "Copy path",
            ["history.output.openFolder"] = "Open folder",
            ["history.output.viewTable"] = "Table",
            ["history.output.viewJson"] = "JSON",
            ["history.output.fieldsCount"] = "{count:n} fields",
            ["history.output.itemsCount"] = "{count:n} items",
            ["history.footer.ok"] = "OK",
            ["history.footer.fail"] = "FAIL",
            ["history.footer.rerunOf"] = " · re-run of #{index}",
            ["history.footer.session"] = " · session {tag}",
            ["history.rerun.button"] = "▶ Re-run",
            ["history.rerun.running"] = "Running...",
            ["history.rerun.resultHeader"] = "Re-run result ({time})",
            ["history.rerun.failed"] = "Re-run failed: {message}",
            ["history.rerun.diffLine"] = "  {name}: {value} (was {old} — {delta})",
            ["failure.copy"] = "Copy",
            ["failure.group.record"] = "Expand",
            ["failure.group.collapse"] = "Collapse",
            ["settings.footer.copied"] = "Copied",
            ["update.close"] = "Close",
            ["security.send_code.source_redacted_no_rerun"] = "⚠ Source body redacted from history — re-run unavailable",
            ["security.send_code.journal_redacted_rerun"] = "⚠ send_code body recovered from journal is bake-redacted (paths/secrets → placeholders) — verify before re-run",
            ["security.send_code.redacted_no_rerun"] = "⚠ send_code body redacted from history (code_hash only) — re-run unavailable",
            ["security.send_code.params_truncated"] = "⚠ Params truncated in history (large payload) — re-run unavailable",
            ["security.send_code.execute_warning"] = "⚠ Compile + execute C# inside Inventor (dangerous)",
            ["security.send_code.ilogic_warning"] = "⚠ Execute iLogic VB.NET inside Inventor (dangerous)",
            ["security.send_code.rerunConfirmTitle"] = "Re-run Confirmation",
            ["security.send_code.rerunConfirmRedacted"] = "Body recovered from the send-code journal is redacted (paths/secrets → placeholders) — it may behave differently than the original. Execute anyway?",
            ["security.send_code.rerunConfirm"] = "This will execute C# code in Inventor. Continue?",
            ["script.history.freshInputs"] = "Inputs and module identity are not cached for replay. Run again through the MCP tool with fresh data and module selection.",
            // Ribbon (built once per session, in the language active when Inventor started).
            ["ribbon.toasts.text"] = "Toasts",
            ["ribbon.toasts.description"] = "Show or hide Bimwright MCP activity toasts",
            ["ribbon.toasts.tooltip"] = "One activity card counts Success, Failed, Capture and Report results. A report row opens that report.",
            ["ribbon.brand.text"] = "Toast Brand",
            ["ribbon.brand.description"] = "Show the toast wordmark on hover",
            ["ribbon.brand.tooltip"] = "Off by default; the choice is remembered after Inventor restarts. Disabled while toasts are off. A real hover reveals the BIMwright wordmark; the card title (ipt-mcp, the Inventor year, and the latest agent; PID on hover) stays visible either way.",
            ["ribbon.status.description"] = "Bimwright MCP status",
            ["ribbon.status.tooltip"] = "Connection, language, send_code and read-only switches, toast settings, privacy notes and version.",
            ["ribbon.reports.text"] = "Reports",
            ["ribbon.reports.description"] = "Saved agent reports",
            ["ribbon.reports.tooltip"] = "The reports agents saved with inventor_report_task_result, newest first: outcome, summary, detail and the writes recorded for each.",
            ["ribbon.history.text"] = "History",
            ["ribbon.history.text.count"] = "History ({count})",
            ["ribbon.history.description"] = "MCP command history",
            ["ribbon.history.tooltip"] = "Every MCP command run in this Inventor session — tool, parameters, result, status, duration.",
            // Status window.
            ["settings.language"] = "Language",
            ["settings.language.auto"] = "Automatic (Inventor)",
            ["settings.language.restart"] = "The Inventor ribbon buttons change language the next time you start Inventor.",
            ["settings.language.label"] = "Interface language",
            ["settings.position.left"] = "Left",
            ["settings.position.right"] = "Right",
            ["settings.position.top"] = "Top",
            ["settings.position.bottom"] = "Bottom",
            ["settings.position.horizontal"] = "Horizontal position",
            ["settings.position.vertical"] = "Vertical position",
            ["settings.position.help"] = "Changing a corner clears the position you dragged the card to.",
            ["settings.position.drag"] = "Allow dragging the card by its title row",
            ["settings.position.reset"] = "Reset position",
            ["settings.position.reset.button"] = "Reset",
            ["settings.position.reset.help"] = "Moves a dragged card back to its corner.",
            ["settings.duration"] = "Toast duration",
            ["settings.duration.help"] = "The card closes after this long without a new result. Point at it to keep it open. Applies from the next result.",
            ["status.on"] = "On",
            ["status.off"] = "Off",
            ["status.connection"] = "Connection",
            ["status.state"] = "State",
            ["status.state.ready"] = "Ready",
            ["status.state.stopped"] = "Listener stopped",
            ["status.lastCall"] = "Last MCP call",
            ["status.lastCall.none"] = "None since Inventor started",
            ["status.transport"] = "Transport",
            ["status.target"] = "Target",
            ["status.transport.pipe"] = "Named Pipe",
            ["status.transport.pipeName"] = "Pipe",
            ["status.transport.port"] = "Port",
            ["status.safety"] = "Safety",
            ["status.sendCode"] = "send_code",
            ["status.sendCode.help"] = "Lets the agent run C# in this Inventor. On by default. BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE=1 turns it off the next time Inventor starts.",
            ["status.readOnly"] = "Read-only lock",
            ["status.readOnly.help"] = "Refuses every command that changes Inventor or its documents. Off by default. BIMWRIGHT_INVENTOR_PLUGIN_READ_ONLY=1 turns it on the next time Inventor starts.",
            ["status.envOverride"] = "{name} is set: it wins over this choice the next time Inventor starts.",
            ["status.configFile"] = "Config file",
            ["status.privacy"] = "Privacy",
            ["status.privacy.toasts"] = "They show command names and short results on this screen only. Nothing is sent anywhere.",
            ["status.callLog"] = "Call log files",
            ["status.callLog.help"] = "Off by default. An MCP client turns them on with --enable-call-log; the redacted records stay on this computer.",
            ["settings.about.version"] = "Version",
            ["settings.about.description"] = "MCP gateway for Autodesk Inventor.",
            ["settings.about.author"] = "Author",
            ["settings.about.license"] = "License",
            ["settings.about.viewLicense"] = "View license",
            ["settings.about.copyright"] = "Copyright",
            ["settings.about.github"] = "GitHub",
            ["settings.about.issues"] = "Report a bug",
            // Toast card copy built from a command result.
            ["toast.category.task"] = "MCP · Task",
            ["toast.task.completed"] = "Task completed",
            ["toast.task.cancelled"] = "Task cancelled",
            ["toast.task.failed"] = "Task failed",
            ["toast.task.noSummary"] = "Agent reported a result",
            ["toast.task.detail"] = "Agent reported · {task}",
            ["toast.unknownCommand"] = "Unknown command",
            ["toast.error.command"] = "Command failed",
            ["toast.error.script"] = "Script error",
            ["toast.error.tool"] = "The tool reported a failure",
            ["toast.error.batch"] = "Batch rolled back after a failed step",
            ["toast.document"] = "Document {name}",
            ["toast.document.unsaved"] = "Unsaved changes",
            ["toast.opened"] = "Opened {name}",
            ["toast.created"] = "Created {name}",
            ["toast.reused"] = "Reused {name}",
            ["toast.updated"] = "Updated {name}",
            ["toast.saved"] = "Saved {name}",
            ["toast.material"] = "Material {name}",
            ["toast.units"] = "Units {name}",
            ["toast.unit.Millimeter"] = "Millimeter",
            ["toast.unit.Centimeter"] = "Centimeter",
            ["toast.unit.Meter"] = "Meter",
            ["toast.unit.Micron"] = "Micron",
            ["toast.unit.Inch"] = "Inch",
            ["toast.unit.Foot"] = "Foot",
            ["toast.drawing"] = "Drawing {name} · {count} sheets",
            ["toast.drawing.fallback"] = "drawing",
            ["toast.drawing.unsaved"] = "Unsaved drawing",
            ["toast.sheet.added"] = "Added sheet {name}",
            ["toast.sheet.reused"] = "Reused sheet {name}",
            ["toast.titleBlock.fallback"] = "title block",
            ["toast.view.added"] = "Added view {name}",
            ["toast.view.reused"] = "Reused view {name}",
            ["toast.view.updated"] = "Updated view {name}",
            ["toast.view.scale"] = "Scale {scale}",
            ["toast.balloons"] = "{created} created · {count} balloons",
            ["toast.dimensions"] = "{created} created · {count} dimensions",
            ["toast.filesExported"] = "{count} files exported",
            ["toast.note.added"] = "Added note {name}",
            ["toast.note.reused"] = "Reused note {name}",
            ["toast.table.added"] = "Added table {name}",
            ["toast.table.reused"] = "Reused table {name}",
            ["toast.script.finished"] = "Script finished",
            ["toast.script.detail"] = "C# script ran in Inventor",
            ["toast.baked.finished"] = "Baked tool finished",
            ["toast.baked.detail"] = "Baked tool ran in Inventor",
            ["toast.batch"] = "{count} commands ran",
            ["toast.batch.one"] = "{count} command ran",
            ["toast.interference.none"] = "No interference",
            ["toast.interference"] = "{count} interfering pairs",
            ["toast.interference.one"] = "{count} interfering pair",
            ["toast.interference.total"] = "Total {volume} mm³",
            ["toast.mass"] = "Mass {mass}",
            ["toast.mass.volume"] = "Volume {volume} mm³",
            ["toast.items"] = "{count} items",
            ["toast.items.one"] = "{count} item",
            ["toast.captured"] = "Captured {count} images",
            ["toast.captured.one"] = "Captured {count} image",
            ["toast.captured.inline"] = "Captured image",
            ["toast.captured.inline.detail"] = "Returned inline",
            ["toast.captured.open"] = "Click to open History",
            ["toast.result.items"] = "Result: {count} items",
            ["toast.result.items.one"] = "Result: {count} item",
            ["toast.result.fields"] = "Result: {count} fields",
            ["toast.result.fields.one"] = "Result: {count} field",
            // Result lists named by their JSON key; a key without an entry is shown as it is.
            ["toast.noun.bodies"] = "bodies",
            ["toast.noun.faces"] = "faces",
            ["toast.noun.edges"] = "edges",
            ["toast.noun.features"] = "features",
            ["toast.noun.parameters"] = "parameters",
            ["toast.noun.properties"] = "properties",
            ["toast.noun.documents"] = "documents",
            ["toast.noun.occurrences"] = "occurrences",
            ["toast.noun.constraints"] = "constraints",
            ["toast.noun.sketches"] = "sketches",
            ["toast.noun.sheets"] = "sheets",
            ["toast.noun.views"] = "views",
            ["toast.noun.materials"] = "materials",
            ["toast.noun.warnings"] = "warnings",
            ["toast.noun.rules"] = "rules",
            ["toast.noun.commands"] = "commands",
            ["toast.noun.tools"] = "tools",
            ["toast.noun.results"] = "results",
            ["toast.noun.items"] = "items",
            ["toast.noun.rows"] = "rows",
            ["toast.noun.members"] = "members",
            ["toast.noun.points"] = "points",
            ["toast.noun.curves"] = "curves",
            ["toast.noun.tables"] = "tables",
            ["toast.noun.modules"] = "modules",
            ["toast.noun.reports"] = "reports",
            ["toast.noun.suggestions"] = "suggestions",
            ["toast.noun.components"] = "components",
            ["toast.noun.interfaces"] = "interfaces",
            ["toast.noun.count"] = "count",
            ["toast.noun.total"] = "total",
            ["toast.noun.affected_count"] = "affected count",
            ["toast.noun.created_count"] = "created count",
            ["toast.noun.updated_count"] = "updated count",
            ["toast.noun.deleted_count"] = "deleted count",
            // Command History details.
            ["history.batch.unknownCommand"] = "(unknown)",
            ["history.input.baked"] = "Baked",
            ["history.output.fileFormat"] = "file",
            ["history.output.text"] = "Text",
            ["history.run.tokensValue"] = "~{input} in / ~{output} out",
            ["history.run.tokensSpilled"] = "~{input} in / ~{output} inline (~{full} spilled)",
            ["history.code.baked"] = "baked tool via run_baked_tool",
            ["history.code.commands"] = "{count} commands",
            ["history.code.unknown"] = "unknown",
            ["history.code.skipped"] = "skipped",
            ["history.code.unparsed"] = "raw payload truncated / unparsed",
            ["history.code.schema"] = "schema signature",
            ["history.code.required"] = "required",
            ["history.code.extra"] = "extra",
            ["history.code.default"] = "default",
            ["history.code.defaultValue"] = "default: {value}",
            ["history.code.optional"] = "optional · not passed",
            // Update notice.
            ["update.title"] = "{product} update available",
            ["update.message"] = "A new version of {product} is available ({version}). Copy the prompt below and paste it to your AI agent to update.",
            ["update.whatsNew"] = "What's new ↗",
            ["update.preview"] = "Preview agent update prompt",
            ["update.skip"] = "Skip this version",
            ["update.copy"] = "Copy prompt",
            ["update.copied"] = "Copied ✓",
        };

        /// <summary>One language: its two-letter code, its own name for the selector, the culture used when Windows
        /// has no regional format in that language, and its texts.</summary>
        private sealed class Catalog
        {
            public Catalog(string code, string name, string culture, Dictionary<string, string> texts)
            {
                Code = code;
                Name = name;
                Culture = culture;
                Texts = texts;
            }
            public string Code { get; }
            public string Name { get; }
            public string Culture { get; }
            public Dictionary<string, string> Texts { get; }
        }

        /// <summary>Every UI language, in selector order. English comes first: it is the fallback.</summary>
        private static readonly Catalog[] Catalogs =
        {
            new Catalog(English, "English", "en-US", En),
            new Catalog("es", "Español", "es-419", EsTexts.Table),
        };

        /// <summary>Values of the "uiLanguage" config key: "auto" or the code of a catalog.</summary>
        public const string Auto = "auto";
        public const string English = "en";

        /// <summary>Codes and own names of the languages, in selector order.</summary>
        public static IReadOnlyList<(string Code, string Name)> Languages { get; } =
            Array.ConvertAll(Catalogs, catalog => (catalog.Code, catalog.Name));

        private static Catalog Find(string code) =>
            Array.Find(Catalogs, catalog => string.Equals(catalog.Code, code, StringComparison.OrdinalIgnoreCase));

        /// <summary>One consistent language choice; replaced as a whole, never edited.</summary>
        private sealed class LanguageState
        {
            public LanguageState(string preference, string language, int version)
            {
                Preference = preference;
                Language = language;
                Version = version;
                Culture = CultureOf(language);
            }
            public string Preference { get; }
            public string Language { get; }
            public int Version { get; }
            public CultureInfo Culture { get; }
        }

        private static readonly object Gate = new object();
        private static volatile LanguageState _state;
        private static volatile string _hostLanguage;

        private static LanguageState State
        {
            get
            {
                var state = _state;
                if (state != null) return state;
                lock (Gate)
                    return _state ?? (_state = new LanguageState(Auto, Resolve(Auto), 1));
            }
        }

        /// <summary>
        /// The language on screen changed. Raised on the thread that called <see cref="SetPreference"/>: a
        /// subscriber that owns a window posts to its own dispatcher.
        /// </summary>
        public static event EventHandler Changed;

        /// <summary>"auto" or a language code, as chosen by the user.</summary>
        public static string Preference => State.Preference;

        /// <summary>Code of the language in use.</summary>
        public static string Language => State.Language;

        /// <summary>Grows by one with every change of <see cref="Language"/>.</summary>
        public static int Version => State.Version;

        /// <summary>Formatting culture for dates.</summary>
        internal static CultureInfo Culture => State.Culture;

        /// <summary>Formatting culture for numbers; English keeps the invariant format it always had.</summary>
        internal static CultureInfo NumberCulture => NumbersOf(State.Language, State.Culture);

        /// <summary>"auto" or a known language code (case-insensitive); anything else reads as "auto".</summary>
        public static string NormalizePreference(string value) => Find((value ?? string.Empty).Trim())?.Code ?? Auto;

        /// <summary>
        /// Inventor's own UI language as an IETF code ("es-ES"), which "auto" follows. Call it before
        /// <see cref="SetPreference"/>; until then "auto" means English.
        /// </summary>
        public static void SetHostLanguage(string languageCode) => _hostLanguage = languageCode;

        /// <summary>The language a preference means now: "auto" follows Inventor when there is a catalog for it.</summary>
        public static string Resolve(string preference)
        {
            var normalized = NormalizePreference(preference);
            return normalized != Auto ? normalized : ResolveAuto(_hostLanguage);
        }

        internal static string ResolveAuto(string hostLanguage) =>
            Find((hostLanguage ?? string.Empty).Split('-')[0].Trim())?.Code ?? English;

        /// <summary>Applies a preference now, in this process. Saving it is the caller's job.</summary>
        public static void SetPreference(string preference)
        {
            var normalized = NormalizePreference(preference);
            var language = Resolve(normalized);
            bool changed;
            lock (Gate)
            {
                var current = State;
                changed = current.Language != language;
                _state = new LanguageState(normalized, language, changed ? current.Version + 1 : current.Version);
            }
            if (!changed) return;
            var handlers = Changed;
            if (handlers == null) return;
            foreach (EventHandler handler in handlers.GetInvocationList())
            {
                try { handler(null, EventArgs.Empty); }
                catch { /* one closing window must not keep the others in the old language */ }
            }
        }

        [DllImport("kernel32.dll")]
        private static extern int GetUserDefaultLCID();

        /// <summary>The Windows regional format. Tests replace it.</summary>
        internal static Func<CultureInfo> RegionalFormat = WindowsRegionalFormat;
        internal static CultureInfo WindowsRegionalFormat() => new CultureInfo(GetUserDefaultLCID(), true);

        /// <summary>
        /// English keeps en-US. Another language uses the Windows regional format when that is in the same language
        /// (es-CO, es-MX...), else the culture of its catalog.
        /// </summary>
        private static CultureInfo CultureOf(string language)
        {
            var catalog = Find(language) ?? Catalogs[0];
            if (catalog.Code != English)
            {
                try
                {
                    var regional = RegionalFormat();
                    if (!regional.IsNeutralCulture && regional.TwoLetterISOLanguageName == catalog.Code)
                        return CultureInfo.ReadOnly(regional);
                }
                catch { }
            }
            try { return CultureInfo.GetCultureInfo(catalog.Culture); }
            catch { return CultureInfo.InvariantCulture; }
        }

        private static CultureInfo NumbersOf(string language, CultureInfo culture) =>
            language == English ? CultureInfo.InvariantCulture : culture;

        /// <summary>Short date: ISO in English, else in the order of <see cref="Culture"/>, like the Reports day headings.</summary>
        internal static string Date(DateTime value)
        {
            var state = State;
            return state.Language == English
                ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : value.ToString("d", state.Culture);
        }

        /// <summary>Day and month without the year, in the same order as <see cref="Date"/>.</summary>
        internal static string MonthDay(DateTime value)
        {
            var state = State;
            if (state.Language == English) return value.ToString("MM-dd", CultureInfo.InvariantCulture);
            var order = state.Culture.DateTimeFormat.ShortDatePattern;
            return value.ToString(order.IndexOf('d') < order.IndexOf('M') ? "dd/MM" : "MM/dd", state.Culture);
        }

        /// <summary>Text for <paramref name="key"/> in the current language.</summary>
        public static string T(string key, params (string Name, object Value)[] args)
        {
            var state = State;
            return Format(state.Language, state.Culture, key, args);
        }

        /// <summary>Text in a fixed language: the ribbon keeps the one it was built in until Inventor restarts.</summary>
        public static string TIn(string language, string key, params (string Name, object Value)[] args)
        {
            var state = State;
            return Format(language, language == state.Language ? state.Culture : CultureOf(language), key, args);
        }

        /// <summary><paramref name="key"/> with {count}; one item takes the "<paramref name="key"/>.one" text.</summary>
        internal static string Count(string key, int count) => T(count == 1 ? key + ".one" : key, ("count", count));

        /// <summary>The text for <paramref name="key"/>, or <paramref name="fallback"/> when the catalog has none.</summary>
        internal static string TOr(string key, string fallback) =>
            key != null && En.ContainsKey(key) ? T(key) : fallback;

        private static string Format(string language, CultureInfo culture, string key, (string Name, object Value)[] args)
        {
            if (key == null)
                return string.Empty;
            string template = null;
            Find(language)?.Texts.TryGetValue(key, out template);
            if (string.IsNullOrEmpty(template) && !En.TryGetValue(key, out template))
                return key;
            if (args == null || args.Length == 0 || template.IndexOf('{') < 0)
                return template;

            // One pass, so a value that holds braces (a file name) is never read as a placeholder.
            var text = new StringBuilder(template.Length + 32);
            var position = 0;
            while (position < template.Length)
            {
                var open = template.IndexOf('{', position);
                var close = open < 0 ? -1 : template.IndexOf('}', open);
                if (close < 0) break;
                var name = template.Substring(open + 1, close - open - 1);
                var grouped = name.EndsWith(":n", StringComparison.Ordinal);
                if (grouped) name = name.Substring(0, name.Length - 2);
                var index = Array.FindIndex(args, a => a.Name == name);
                text.Append(template, position, open - position);
                if (index < 0) text.Append(template, open, close - open + 1);
                else text.Append(FormatValue(args[index].Value, grouped, NumbersOf(language, culture)));
                position = close + 1;
            }
            return text.Append(template, position, template.Length - position).ToString();
        }

        private static string FormatValue(object value, bool grouped, CultureInfo numbers)
        {
            if (value == null)
                return string.Empty;
            if (grouped && value is IConvertible c)
            {
                try { return c.ToDouble(CultureInfo.InvariantCulture).ToString("n0", numbers); }
                catch { }
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        /// <summary>For tests: the raw table of a language.</summary>
        internal static IReadOnlyDictionary<string, string> Table(string language) => Find(language).Texts;
    }
}
