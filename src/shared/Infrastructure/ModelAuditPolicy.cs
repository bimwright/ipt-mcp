using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Infrastructure;

public enum AuditSeverity
{
    Ignore = 0,
    Warning = 1,
    Error = 2,
}

public readonly struct HealthClassification
{
    public AuditSeverity Severity { get; }
    public string Label { get; }

    public HealthClassification(AuditSeverity severity, string label)
    {
        Severity = severity;
        Label = label;
    }
}

public sealed class ModelAuditOptions
{
    public string? Document { get; init; }
    public IReadOnlyList<string> Checks { get; init; } = Array.Empty<string>();
    public string? RootDir { get; init; }
    public bool IncludeMass { get; init; }
    public int MaxItems { get; init; } = ModelAuditPolicy.DefaultMaxItems;
}

public sealed class AuditCheckAccumulator
{
    private readonly int _maxItems;
    private readonly JArray _items = new JArray();

    public AuditCheckAccumulator(int maxItems)
    {
        _maxItems = maxItems;
    }

    public int Errors { get; private set; }
    public int Warnings { get; private set; }
    public int Unreadable { get; private set; }
    public bool Truncated { get; private set; }
    public int ItemCount => _items.Count;

    public void AddError(JObject item)
    {
        Errors++;
        AddItem(item);
    }

    public void AddWarning(JObject item)
    {
        Warnings++;
        AddItem(item);
    }

    public void RecordUnreadable()
    {
        Unreadable++;
    }

    private void AddItem(JObject item)
    {
        if (_items.Count < _maxItems)
            _items.Add(item);
        else
            Truncated = true;
    }

    public JObject ToJson()
    {
        var obj = new JObject
        {
            ["errors"] = Errors,
            ["warnings"] = Warnings,
            ["unreadable"] = Unreadable,
            ["items"] = _items,
        };
        if (Truncated)
            obj["truncated"] = true;
        return obj;
    }
}

/// <summary>
/// Host-free validation, health classification, status/summary calculation, and deadline budgeting
/// for <c>inventor_audit_model</c> (<c>audit_model</c>). Compiled into all six Inventor add-ins
/// (including net48) and the host-free test project.
/// </summary>
public static class ModelAuditPolicy
{
    public const string CheckDocuments = "documents";
    public const string CheckReferences = "references";
    public const string CheckConstraints = "constraints";
    public const string CheckDof = "dof";
    public const string CheckFeatures = "features";
    public const string CheckSketches = "sketches";

    public const int MinMaxItems = 1;
    public const int MaxMaxItems = 500;
    public const int DefaultMaxItems = 50;

    /// <summary>All valid check names in cheap-to-expensive execution order.</summary>
    public static readonly IReadOnlyList<string> AllChecks = new[]
    {
        CheckDocuments,
        CheckReferences,
        CheckConstraints,
        CheckDof,
        CheckFeatures,
        CheckSketches,
    };

    /// <summary>Default checks run when <c>checks</c> is omitted, in cheap-to-expensive order.</summary>
    public static readonly IReadOnlyList<string> DefaultChecks = new[]
    {
        CheckDocuments,
        CheckReferences,
        CheckConstraints,
        CheckDof,
        CheckFeatures,
    };

    private static readonly HashSet<string> ValidCheckSet =
        new HashSet<string>(AllChecks, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> AssemblyOnlyCheckSet =
        new HashSet<string>(new[] { CheckConstraints, CheckDof }, StringComparer.OrdinalIgnoreCase);

    public static bool TryParse(JObject? parameters, out ModelAuditOptions options, out string? error)
    {
        options = new ModelAuditOptions();
        error = null;
        var p = parameters ?? new JObject();

        string? document = null;
        if (p["document"] is { Type: not JTokenType.Null } docTok)
        {
            if (docTok.Type != JTokenType.String)
            {
                error = "document must be a string.";
                return false;
            }
            var trimmed = ((string?)docTok)?.Trim();
            document = string.IsNullOrEmpty(trimmed) ? null : trimmed;
        }

        IReadOnlyList<string> checks;
        if (p["checks"] is null || p["checks"]!.Type == JTokenType.Null)
        {
            checks = DefaultChecks;
        }
        else if (p["checks"] is JArray arr)
        {
            if (arr.Count == 0)
            {
                error = $"checks must be a non-empty array. Valid values: {string.Join(", ", AllChecks)}.";
                return false;
            }

            var requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var invalid = new List<string>();
            foreach (var token in arr)
            {
                if (token.Type != JTokenType.String)
                {
                    error = $"checks must contain only strings. Valid values: {string.Join(", ", AllChecks)}.";
                    return false;
                }
                var name = ((string?)token)?.Trim() ?? "";
                if (!ValidCheckSet.Contains(name))
                    invalid.Add(string.IsNullOrEmpty(name) ? "<empty>" : name);
                else
                    requested.Add(name.ToLowerInvariant());
            }

            if (invalid.Count > 0)
            {
                error = $"unknown check(s): {string.Join(", ", invalid)}. Valid values: {string.Join(", ", AllChecks)}.";
                return false;
            }

            // Preserve canonical cheap-to-expensive execution order.
            var ordered = new List<string>(requested.Count);
            foreach (var c in AllChecks)
            {
                if (requested.Contains(c))
                    ordered.Add(c);
            }
            checks = ordered;
        }
        else
        {
            error = $"checks must be an array of check names. Valid values: {string.Join(", ", AllChecks)}.";
            return false;
        }

        string? rootDir = null;
        if (p["root_dir"] is { Type: not JTokenType.Null } rootTok)
        {
            if (rootTok.Type != JTokenType.String)
            {
                error = "root_dir must be an absolute directory path string.";
                return false;
            }
            var rawRoot = ((string?)rootTok)?.Trim() ?? "";
            if (!TryNormalizeAbsolutePath(rawRoot, out rootDir))
            {
                error = "root_dir must be an absolute directory path (e.g. C:\\project or \\\\server\\share).";
                return false;
            }
            if (!checks.Contains(CheckReferences, StringComparer.OrdinalIgnoreCase))
            {
                error = "root_dir requires the 'references' check to be enabled in checks.";
                return false;
            }
        }

        var includeMass = false;
        if (p["include_mass"] is { Type: not JTokenType.Null } massTok)
        {
            if (massTok.Type != JTokenType.Boolean)
            {
                error = "include_mass must be a boolean.";
                return false;
            }
            includeMass = massTok.Value<bool>();
        }

        var maxItems = DefaultMaxItems;
        if (p["max_items"] is { Type: not JTokenType.Null } maxTok)
        {
            if (maxTok.Type != JTokenType.Integer)
            {
                error = $"max_items must be an integer between {MinMaxItems} and {MaxMaxItems}.";
                return false;
            }
            var parsed = maxTok.Value<long>();
            if (parsed < MinMaxItems || parsed > MaxMaxItems)
            {
                error = $"max_items must be between {MinMaxItems} and {MaxMaxItems}.";
                return false;
            }
            maxItems = (int)parsed;
        }

        options = new ModelAuditOptions
        {
            Document = document,
            Checks = checks,
            RootDir = rootDir,
            IncludeMass = includeMass,
            MaxItems = maxItems,
        };
        return true;
    }

    /// <summary>
    /// Validates an absolute Windows drive or UNC path without using <c>Path.IsPathFullyQualified</c>
    /// (unavailable on net48). Rejects drive-relative (<c>C:foo</c>) and root-relative (<c>\foo</c>) paths.
    /// </summary>
    public static bool TryNormalizeAbsolutePath(string? raw, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var t = raw!.Trim();
        foreach (var ch in t)
        {
            if (char.IsControl(ch) || ch == '*' || ch == '?')
                return false;
        }

        var isDriveAbsolute = t.Length >= 3 && char.IsLetter(t[0]) && t[1] == ':' && (t[2] == '\\' || t[2] == '/');
        var isUnc = false;
        if (t.StartsWith(@"\\", StringComparison.Ordinal) || t.StartsWith("//", StringComparison.Ordinal))
        {
            // Require at least \\server\share (no bare \\ or \\server, and no \\?\ device prefix).
            if (t.Length > 3 && t[2] != '?' && t[2] != '.')
            {
                var rest = t.Substring(2).Replace('/', '\\');
                var parts = rest.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                isUnc = parts.Length >= 2;
            }
        }

        if (!isDriveAbsolute && !isUnc)
            return false;

        try
        {
            normalized = Path.GetFullPath(t);
            return !string.IsNullOrEmpty(normalized);
        }
        catch
        {
            return false;
        }
    }

    public static void PartitionApplicableChecks(
        IReadOnlyList<string> requestedChecks,
        bool isAssembly,
        out List<string> applicable,
        out List<string> notApplicable)
    {
        applicable = new List<string>(requestedChecks.Count);
        notApplicable = new List<string>();
        foreach (var check in requestedChecks)
        {
            if (!isAssembly && AssemblyOnlyCheckSet.Contains(check))
                notApplicable.Add(check);
            else
                applicable.Add(check);
        }
    }

    /// <summary>
    /// Classifies all 14 Inventor <c>HealthStatusEnum</c> values (plus any unknown enum value)
    /// into Ignore / Error / Warning with a stable snake_case wire label.
    /// </summary>
    public static HealthClassification ClassifyHealth(string? enumName, int? rawValue = null)
    {
        var key = NormalizeHealthKey(enumName);
        switch (key)
        {
            // Ignore
            case "uptodate": return new HealthClassification(AuditSeverity.Ignore, "up_to_date");
            case "suppressed": return new HealthClassification(AuditSeverity.Ignore, "suppressed");
            case "beyondstopnode": return new HealthClassification(AuditSeverity.Ignore, "beyond_stop_node");

            // Errors
            case "driverlost": return new HealthClassification(AuditSeverity.Error, "driver_lost");
            case "inerror": return new HealthClassification(AuditSeverity.Error, "in_error");
            case "inconsistent": return new HealthClassification(AuditSeverity.Error, "inconsistent");
            case "invalidlimits": return new HealthClassification(AuditSeverity.Error, "invalid_limits");
            case "cannotcompute": return new HealthClassification(AuditSeverity.Error, "cannot_compute");
            case "deleted": return new HealthClassification(AuditSeverity.Error, "deleted");

            // Warnings
            case "outofdate": return new HealthClassification(AuditSeverity.Warning, "out_of_date");
            case "redundant": return new HealthClassification(AuditSeverity.Warning, "redundant");
            case "jointdoflocked": return new HealthClassification(AuditSeverity.Warning, "joint_dof_locked");
            case "newlyadded": return new HealthClassification(AuditSeverity.Warning, "newly_added");
            case "unknown": return new HealthClassification(AuditSeverity.Warning, "unknown");
        }

        if (rawValue is int v)
        {
            return v switch
            {
                11778 => new HealthClassification(AuditSeverity.Ignore, "up_to_date"),
                11784 => new HealthClassification(AuditSeverity.Ignore, "suppressed"),
                11785 => new HealthClassification(AuditSeverity.Ignore, "beyond_stop_node"),
                11780 => new HealthClassification(AuditSeverity.Error, "driver_lost"),
                11781 => new HealthClassification(AuditSeverity.Error, "in_error"),
                11786 => new HealthClassification(AuditSeverity.Error, "inconsistent"),
                11789 => new HealthClassification(AuditSeverity.Error, "invalid_limits"),
                11783 => new HealthClassification(AuditSeverity.Error, "cannot_compute"),
                11782 => new HealthClassification(AuditSeverity.Error, "deleted"),
                11779 => new HealthClassification(AuditSeverity.Warning, "out_of_date"),
                11787 => new HealthClassification(AuditSeverity.Warning, "redundant"),
                11790 => new HealthClassification(AuditSeverity.Warning, "joint_dof_locked"),
                11788 => new HealthClassification(AuditSeverity.Warning, "newly_added"),
                11777 => new HealthClassification(AuditSeverity.Warning, "unknown"),
                _ => new HealthClassification(AuditSeverity.Warning, "unknown_" + v),
            };
        }

        return new HealthClassification(AuditSeverity.Warning, "unknown");
    }

    /// <summary>
    /// Classifies Inventor <c>ConstraintStatusEnum</c> values for 2D sketches.
    /// Fully constrained is ignored; under/over/unknown are reported as warnings.
    /// </summary>
    public static HealthClassification ClassifySketchConstraintStatus(string? enumName, int? rawValue = null)
    {
        var key = NormalizeSketchStatusKey(enumName);
        switch (key)
        {
            case "fullyconstrained": return new HealthClassification(AuditSeverity.Ignore, "fully_constrained");
            case "underconstrained": return new HealthClassification(AuditSeverity.Warning, "under_constrained");
            case "overconstrained": return new HealthClassification(AuditSeverity.Warning, "over_constrained");
            case "unknown": return new HealthClassification(AuditSeverity.Warning, "unknown");
        }

        if (rawValue is int v)
        {
            return v switch
            {
                51713 => new HealthClassification(AuditSeverity.Ignore, "fully_constrained"),
                51714 => new HealthClassification(AuditSeverity.Warning, "under_constrained"),
                51715 => new HealthClassification(AuditSeverity.Warning, "over_constrained"),
                51716 => new HealthClassification(AuditSeverity.Warning, "unknown"),
                _ => new HealthClassification(AuditSeverity.Warning, "unknown_" + v),
            };
        }

        return new HealthClassification(AuditSeverity.Warning, "unknown");
    }

    /// <summary>
    /// Computes the overall audit status strictly in priority order:
    /// errors &gt; incomplete (unreadable or not_finished) &gt; warnings &gt; clean.
    /// Never returns <c>clean</c> when any check did not finish or any object was unreadable.
    /// </summary>
    public static (string Status, bool Complete) ComputeStatus(
        int totalErrors,
        int totalWarnings,
        int totalUnreadable,
        int notFinishedCount)
    {
        var complete = notFinishedCount == 0 && totalUnreadable == 0;
        if (totalErrors > 0) return ("errors", complete);
        if (notFinishedCount > 0 || totalUnreadable > 0) return ("incomplete", false);
        if (totalWarnings > 0) return ("warnings", true);
        return ("clean", true);
    }

    /// <summary>
    /// Computes a soft stop deadline before <paramref name="deadlineUtc"/>, reserving 15% of the budget
    /// (clamped to 150 ms..1500 ms) so the handler returns a partial <c>incomplete</c> report instead
    /// of letting the request hit TIMEOUT.
    /// </summary>
    public static DateTime? ComputeStopDeadline(DateTime? deadlineUtc, DateTime startedUtc)
    {
        if (deadlineUtc is null) return null;
        var remaining = deadlineUtc.Value - startedUtc;
        if (remaining <= TimeSpan.FromMilliseconds(150))
            return startedUtc;
        var reserveMs = Math.Min(1500.0, Math.Max(150.0, remaining.TotalMilliseconds * 0.15));
        return deadlineUtc.Value - TimeSpan.FromMilliseconds(reserveMs);
    }

    public static bool IsPastDeadline(DateTime? stopDeadlineUtc, DateTime utcNow)
        => stopDeadlineUtc is DateTime stop && utcNow >= stop;

    public static string BuildSummary(
        string status,
        IReadOnlyDictionary<string, AuditCheckAccumulator> checks,
        IReadOnlyList<string> notFinished,
        bool requiresUpdate)
    {
        var totalErrors = 0;
        var totalWarnings = 0;
        var totalUnreadable = 0;
        foreach (var acc in checks.Values)
        {
            totalErrors += acc.Errors;
            totalWarnings += acc.Warnings;
            totalUnreadable += acc.Unreadable;
        }

        if (status == "clean")
            return "Clean: no errors or warnings";

        var headerParts = new List<string>();
        if (totalErrors > 0) headerParts.Add(Plural(totalErrors, "error", "errors"));
        if (totalWarnings > 0) headerParts.Add(Plural(totalWarnings, "warning", "warnings"));
        if (totalUnreadable > 0) headerParts.Add(Plural(totalUnreadable, "unreadable item", "unreadable items"));
        if (notFinished.Count > 0) headerParts.Add(Plural(notFinished.Count, "check not finished", "checks not finished"));

        var details = new List<string>();
        AppendCheckDetail(checks, CheckReferences, "missing reference", "missing references", "outside-root reference", "outside-root references", details);
        AppendCheckDetail(checks, CheckConstraints, "sick constraint", "sick constraints", "constraint warning", "constraint warnings", details);
        AppendCheckDetail(checks, CheckFeatures, "sick feature", "sick features", "feature warning", "feature warnings", details);
        AppendCheckDetail(checks, CheckDof, "DOF error", "DOF errors", "free occurrence", "free occurrences", details);
        AppendCheckDetail(checks, CheckDocuments, "document error", "document errors", "document warning", "document warnings", details);
        AppendCheckDetail(checks, CheckSketches, "sketch error", "sketch errors", "unconstrained/overconstrained sketch", "unconstrained/overconstrained sketches", details);

        if (notFinished.Count > 0)
            details.Add("not finished: " + string.Join(", ", notFinished));
        if (requiresUpdate)
            details.Add("model requires update (health may not reflect latest edits)");

        var header = string.Join(", ", headerParts);
        return details.Count > 0 ? header + ": " + string.Join("; ", details) : header;
    }

    private static void AppendCheckDetail(
        IReadOnlyDictionary<string, AuditCheckAccumulator> checks,
        string key,
        string errSingular,
        string errPlural,
        string warnSingular,
        string warnPlural,
        List<string> details)
    {
        if (!checks.TryGetValue(key, out var acc)) return;
        if (acc.Errors > 0) details.Add(Plural(acc.Errors, errSingular, errPlural));
        if (acc.Warnings > 0) details.Add(Plural(acc.Warnings, warnSingular, warnPlural));
    }

    private static string Plural(int count, string singular, string plural)
        => count == 1 ? "1 " + singular : count + " " + plural;

    private static string NormalizeHealthKey(string? enumName)
    {
        if (string.IsNullOrWhiteSpace(enumName)) return "";
        var s = enumName!.Trim();
        if (s.Length > 1 && s[0] == 'k' && char.IsUpper(s[1]))
            s = s.Substring(1);
        if (s.EndsWith("Health", StringComparison.OrdinalIgnoreCase) && s.Length > 6)
            s = s.Substring(0, s.Length - 6);
        return s.Replace("_", "").ToLowerInvariant();
    }

    private static string NormalizeSketchStatusKey(string? enumName)
    {
        if (string.IsNullOrWhiteSpace(enumName)) return "";
        var s = enumName!.Trim();
        if (s.Length > 1 && s[0] == 'k' && char.IsUpper(s[1]))
            s = s.Substring(1);
        if (s.EndsWith("ConstraintStatus", StringComparison.OrdinalIgnoreCase) && s.Length > 16)
            s = s.Substring(0, s.Length - 16);
        return s.Replace("_", "").ToLowerInvariant();
    }
}
