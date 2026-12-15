#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Bimwright.Ipt.Shared.Localization
{
    /// <summary>
    /// English-only string table for plugin UI strings. Keeps the same call
    /// signature as rvt-mcp's L.T (key + named placeholders, "{name}" or
    /// "{name:n}" for thousands-separated numbers) so a future catalog port
    /// does not touch call sites. Missing keys return the key, never throw.
    /// </summary>
    public static class L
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
            // Footer gear of the expanded card: it opens the Status dialog, where the toast settings live.
            ["ribbon.settings.text"] = "Status",
            ["settings.tab.toast"] = "Toast",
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
        };

        /// <summary>Formatting culture for dates in the Reports window (dwg-mcp's L.Culture; English only here).</summary>
        internal static CultureInfo Culture => CultureInfo.GetCultureInfo("en-US");

        public static string T(string key, params (string Name, object Value)[] args)
        {
            if (key == null)
                return string.Empty;
            if (!En.TryGetValue(key, out var template))
                return key;
            if (args == null || args.Length == 0)
                return template;

            var text = template;
            foreach (var (name, value) in args)
            {
                var formatted = FormatValue(value, text, name);
                text = text.Replace("{" + name + ":n}", formatted)
                           .Replace("{" + name + "}", formatted);
            }
            return text;
        }

        private static string FormatValue(object value, string template, string name)
        {
            if (value == null)
                return string.Empty;
            if (template != null && template.Contains("{" + name + ":n}")
                && value is IConvertible c)
            {
                try { return c.ToDouble(CultureInfo.InvariantCulture).ToString("n0", CultureInfo.InvariantCulture); }
                catch { }
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }
}
