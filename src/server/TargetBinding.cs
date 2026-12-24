using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Which Inventor session this gateway talks to (rvt-mcp #19 parity). A selected session is never
/// replaced implicitly: when its process exits or its pid is reused, calls fail with TARGET_LOST until
/// the agent selects again. Without a selection, a call binds only when exactly one live target
/// matches; several matches fail with AMBIGUOUS_TARGET instead of guessing.
/// </summary>
internal sealed class TargetBinding
{
    internal readonly record struct ProcessProbe(bool Running, DateTime? StartUtc);

    private sealed record Selection(string TargetId, int ProcessId, DateTime? StartUtc, string SelectedBy,
        string? DocumentId = null, string? DocumentTitle = null, string? DocumentPath = null);

    private readonly object _gate = new();
    private readonly string? _configSelector;
    private readonly Func<int, ProcessProbe> _probe;
    private Selection? _current;
    private Selection? _lost;

    internal TargetBinding(string? configSelector, Func<int, ProcessProbe>? probe = null)
    {
        _configSelector = string.IsNullOrWhiteSpace(configSelector) ? null : configSelector.Trim();
        _probe = probe ?? ProbeProcess;
    }

    /// <summary>The process probe this binding uses (injectable for tests).</summary>
    internal Func<int, ProcessProbe> Probe => _probe;

    /// <summary>Target id of the live selection, without probing or binding.</summary>
    internal string? SelectedTargetId { get { lock (_gate) return _current?.TargetId; } }

    internal string? SelectedBy { get { lock (_gate) return _current?.SelectedBy; } }

    /// <summary>The confirmed document of <paramref name="target"/> (document_target_v1), or null when not confirmed.</summary>
    internal (string Id, string? Title, string? Path)? PinnedDocument(TargetDescriptor target)
    {
        lock (_gate)
            return _current is { DocumentId: { } id } cur && IsSelection(cur, target) ? (id, cur.DocumentTitle, cur.DocumentPath) : null;
    }

    /// <summary>Pins the document writes must run on; ignored unless <paramref name="target"/> is still the selection.</summary>
    internal bool PinDocument(TargetDescriptor target, string documentId, string? title, string? path = null)
    {
        lock (_gate)
        {
            if (_current is not { } cur || !IsSelection(cur, target)) return false;
            _current = cur with { DocumentId = documentId, DocumentTitle = title, DocumentPath = path };
            return true;
        }
    }

    private static bool IsSelection(Selection s, TargetDescriptor t) =>
        s.ProcessId == t.ProcessId && string.Equals(s.TargetId, t.TargetId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The selection as inventor_get_current_target reports it (FC-TGT-05): never binds. Null when nothing is
    /// selected yet; a selection that exited or is unavailable throws as <see cref="Resolve"/> does.
    /// </summary>
    internal TargetDescriptor? Current(IReadOnlyList<TargetDescriptor> live)
    {
        lock (_gate)
        {
            if (_current is null && _lost is { } lost) throw Lost(lost, live);
            if (_current is null) return null;
        }
        return Resolve(live);
    }

    /// <summary>The descriptor for this call; binds on first use only when the choice is unambiguous.</summary>
    internal TargetDescriptor Resolve(IReadOnlyList<TargetDescriptor> live)
    {
        lock (_gate)
        {
            if (_current is { } cur)
            {
                if (!SameProcess(cur))
                {
                    _lost = cur;
                    _current = null;
                    throw Lost(cur, live);
                }
                return Find(cur, live) ?? throw Fail(InventorErrorCodes.TARGET_UNAVAILABLE,
                    $"Selected Inventor target {cur.TargetId} is still running, but its add-in is not advertising a live endpoint. " +
                    "The selection is kept and no other Inventor will be used; retry after the add-in restarts, or call inventor_switch_target.",
                    cur.TargetId, live);
            }
            if (_lost is { } lost) throw Lost(lost, live);

            var matches = _configSelector is null ? live.ToList() : live.Where(t => Matches(_configSelector, t)).ToList();
            if (matches.Count == 0)
                throw Fail(InventorErrorCodes.NO_TARGET, _configSelector is null
                    ? "No live Inventor target. Start Inventor with the bimwright add-in loaded."
                    : $"No live Inventor target matches --target {_configSelector}. Call inventor_list_available_targets, then inventor_switch_target.",
                    null, live);
            if (matches.Count > 1)
                throw Fail(InventorErrorCodes.AMBIGUOUS_TARGET,
                    $"{matches.Count} Inventor sessions match{(_configSelector is null ? "" : " --target " + _configSelector)}; the gateway will not guess. " +
                    "Ask the user which model to use if unclear, then call inventor_switch_target with pid:<n> or id:<target_id>.",
                    null, matches);
            return Bind(matches[0], _configSelector is null ? "auto" : "config");
        }
    }

    /// <summary>
    /// Explicit selection. A failed switch leaves the current selection unchanged. Moving to another Inventor
    /// process needs pid:/id: (auto and a year never move a binding), and leaving a live session that was
    /// selected with switch_target or has a confirmed document needs <paramref name="rebind"/> (FC-TGT-03).
    /// switch_target(verify=true) first calls with <paramref name="dryRun"/>, which only checks the switch and returns
    /// the target it would select, reads that target's active document, then calls again with it as
    /// <paramref name="verified"/>: the selection and its confirmed document change together, so a failed
    /// verification leaves the previous selection exactly as it was (FC-TGT-01, owner decision Q2).
    /// </summary>
    internal TargetDescriptor Switch(string selector, IReadOnlyList<TargetDescriptor> live, bool rebind = false,
        bool dryRun = false, (TargetDescriptor Target, string DocumentId, string? DocumentTitle)? verified = null,
        string? verifiedPath = null)
    {
        var key = (selector ?? "").Trim();
        if (!IsValidSelector(key))
            throw new InventorGatewayException(InventorErrorCodes.INVALID_TARGET_SELECTOR,
                $"Invalid target selector '{key}'. Use pid:<n> or id:<target_id> (preferred), auto, or a year 2022..2027; call inventor_list_available_targets to see running sessions. The current selection is unchanged.",
                new JObject { ["selected_target_id"] = SelectedTargetId, ["candidates"] = JArray.FromObject(live.Select(Summary)) });
        lock (_gate)
        {
            var matches = live.Where(t => Matches(key, t)).ToList();
            if (matches.Count == 0)
                throw Fail(InventorErrorCodes.NO_TARGET, $"No live Inventor target matches '{key}'. The current selection is unchanged.",
                    _current?.TargetId, live);
            if (matches.Count > 1)
                throw Fail(InventorErrorCodes.AMBIGUOUS_TARGET,
                    $"{matches.Count} Inventor sessions match '{key}'. Use pid:<n> or id:<target_id>. The current selection is unchanged.",
                    _current?.TargetId, matches);
            if (verified is { } v && (v.Target.ProcessId != matches[0].ProcessId
                    || !string.Equals(v.Target.TargetId, matches[0].TargetId, StringComparison.OrdinalIgnoreCase)))
                throw Fail(InventorErrorCodes.TARGET_UNAVAILABLE,
                    $"'{key}' no longer names {v.Target.TargetId}, which was just verified. The current selection is unchanged; call inventor_switch_target again.",
                    _current?.TargetId, matches);
            // Selecting the same live process again keeps its confirmed document.
            if (_current is { } cur && IsSelection(cur, matches[0]) && SameProcess(cur))
            {
                if (!dryRun)
                    _current = verified is { } same
                        ? cur with { SelectedBy = "switch_target", DocumentId = same.DocumentId, DocumentTitle = same.DocumentTitle, DocumentPath = verifiedPath }
                        : cur with { SelectedBy = "switch_target" };
                return matches[0];
            }
            // Leaving the Inventor process this gateway is on (FC-TGT-03); another add-in endpoint of the same process is not leaving it.
            // A lost selection counts too: after TARGET_LOST the next session is chosen by pid:/id:, never by auto/year.
            if ((_current ?? _lost) is { } previous && !rebind && previous.ProcessId != matches[0].ProcessId)
            {
                var explicitSelector = key.StartsWith("pid:", StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith("id:", StringComparison.OrdinalIgnoreCase)
                    || LegacyTargetId.IsMatch(key) || LegacyPipeName.IsMatch(key);
                var leavesLiveConfirmed = (previous.SelectedBy == "switch_target" || previous.DocumentId is not null) && SameProcess(previous);
                if (!explicitSelector || leavesLiveConfirmed)
                    throw Fail(InventorErrorCodes.TARGET_REBIND_REQUIRED, leavesLiveConfirmed
                        ? $"The target was not changed. Inventor pid {previous.ProcessId} is still running and was selected for this session" +
                          (previous.DocumentTitle is { } title ? $" (confirmed document '{title}')" : "") +
                          $". Check with the user, then call inventor_switch_target(target=\"pid:{matches[0].ProcessId}\", rebind=true) only if this session should leave it."
                        : $"The target was not changed. '{key}' would move this session from pid {previous.ProcessId} to pid {matches[0].ProcessId}; auto and year selectors never move a binding. " +
                          $"Check that session, then select it with inventor_switch_target(target=\"pid:{matches[0].ProcessId}\") if intended.",
                        previous.TargetId, matches);
            }
            if (dryRun) return matches[0];
            Bind(matches[0], "switch_target");
            if (verified is { } doc) _current = _current! with { DocumentId = doc.DocumentId, DocumentTitle = doc.DocumentTitle, DocumentPath = verifiedPath };
            return matches[0];
        }
    }

    /// <summary>The selected target's live descriptor for best-effort side traffic; never binds or changes state.</summary>
    internal TargetDescriptor? Peek(IReadOnlyList<TargetDescriptor> live)
    {
        lock (_gate) return _current is { } cur ? Find(cur, live) : null;
    }

    private static readonly System.Text.RegularExpressions.Regex LegacyTargetId = new(@"^inventor-\d{4}-\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex LegacyPipeName = new(@"^BimwrightInventor-\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// switch_target selector syntax (FC-TGT-06): auto, a year 2022..2027, pid:&lt;n&gt;, id:&lt;target_id&gt;; a bare
    /// target id or pipe name is still accepted for older clients.
    /// </summary>
    internal static bool IsValidSelector(string selector)
    {
        var s = (selector ?? "").Trim();
        if (string.Equals(s, "auto", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.Length == 4 && int.TryParse(s, System.Globalization.NumberStyles.None, null, out var year)) return year is >= 2022 and <= 2027;
        if (s.StartsWith("pid:", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.Substring(4).Trim(), System.Globalization.NumberStyles.None, null, out var pid) && pid > 0;
        if (s.StartsWith("id:", StringComparison.OrdinalIgnoreCase)) return s.Substring(3).Trim().Length > 0;
        return LegacyTargetId.IsMatch(s) || LegacyPipeName.IsMatch(s);
    }

    internal static bool Matches(string selector, TargetDescriptor t)
    {
        var s = selector.Trim();
        if (string.Equals(s, "auto", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.StartsWith("pid:", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(s.Substring(4).Trim(), out var pid) && t.ProcessId == pid;
        if (s.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
            return string.Equals(t.TargetId, s.Substring(3).Trim(), StringComparison.OrdinalIgnoreCase);
        if (string.Equals(t.TargetId, s, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.PipeName, s, StringComparison.OrdinalIgnoreCase)) return true;
        if (int.TryParse(s, out var n))
            return n is >= 2022 and <= 2027 ? t.InventorYear == n : t.ProcessId == n;
        return false;
    }

    internal static object Summary(TargetDescriptor t) => new
    {
        target_id = t.TargetId,
        inventor_year = t.InventorYear,
        process_id = t.ProcessId,
        document_title = t.DocumentTitle,
    };

    private TargetDescriptor Bind(TargetDescriptor t, string selectedBy)
    {
        var probe = _probe(t.ProcessId);
        if (!probe.Running)
            throw Fail(InventorErrorCodes.TARGET_UNAVAILABLE, $"Inventor target {t.TargetId} exited while it was being selected.", null, Array.Empty<TargetDescriptor>());
        _current = new Selection(t.TargetId, t.ProcessId, probe.StartUtc ?? t.ProcessStartUtc?.UtcDateTime, selectedBy);
        _lost = null;
        return t;
    }

    // Same pid alone is not enough: Windows reuses pids, so compare the start time when both are known.
    private bool SameProcess(Selection s)
    {
        var probe = _probe(s.ProcessId);
        if (!probe.Running) return false;
        return s.StartUtc is not { } then || probe.StartUtc is not { } now || Math.Abs((then - now).TotalSeconds) < 1;
    }

    private static TargetDescriptor? Find(Selection s, IReadOnlyList<TargetDescriptor> live) =>
        live.FirstOrDefault(t => t.ProcessId == s.ProcessId && string.Equals(t.TargetId, s.TargetId, StringComparison.OrdinalIgnoreCase));

    private static InventorGatewayException Lost(Selection s, IReadOnlyList<TargetDescriptor> live) =>
        Fail(InventorErrorCodes.TARGET_LOST,
            $"Selected Inventor target {s.TargetId} has exited or been replaced. No other Inventor is used automatically; " +
            "confirm which model to use, then call inventor_switch_target.",
            s.TargetId, live);

    private static InventorGatewayException Fail(string code, string message, string? selected, IReadOnlyList<TargetDescriptor> candidates) =>
        new(code, message, new JObject
        {
            ["selected_target_id"] = selected,
            ["candidates"] = JArray.FromObject(candidates.Select(Summary)),
        });

    private static ProcessProbe ProbeProcess(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (p.HasExited) return new ProcessProbe(false, null);
            try { return new ProcessProbe(true, p.StartTime.ToUniversalTime()); }
            catch { return new ProcessProbe(true, null); }
        }
        catch { return new ProcessProbe(false, null); }
    }
}
