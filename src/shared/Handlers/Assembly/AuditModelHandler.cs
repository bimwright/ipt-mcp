#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.IO;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Inventor;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Handlers.Assembly;

/// <summary>
/// <c>audit_model</c> — read-only single-call health audit for an open or loaded assembly or part.
/// Checks document state (unsaved/requires_update), missing or outside-root references, sick assembly
/// constraints across root and loaded subassemblies, unconstrained top-level occurrences (DOF),
/// sick part features (deduplicated per part), optional 2D sketch constraint status, and optional
/// total mass without mutating, updating, opening, or saving any document.
/// </summary>
public sealed class AuditModelHandler : HandlerBase, IInventorCommand
{
    private const string DesignTrackingPropertiesGuid = "{32853F0F-3444-11d1-9E93-0060B03C1CA6}";

    public string Name => "audit_model";
    public bool IsReadOnly => true;

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        if (!ModelAuditPolicy.TryParse(p, out var options, out var parseError))
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, parseError!);

        var targetDoc = ActiveDocumentSupport.ResolveTarget(ctx, p, out var targetFailure);
        if (targetFailure != null) return targetFailure;
        if (targetDoc is null)
            return Fail(ctx, InventorErrorCodes.NO_DOCUMENT, "no active Inventor document");

        if (targetDoc is DrawingDocument)
            return Fail(ctx, InventorErrorCodes.WRONG_DOCUMENT_TYPE,
                "audit_model supports part and assembly documents, not drawings; use inventor_get_drawing_info for drawings.");

        var rootAsm = targetDoc as AssemblyDocument;
        var rootPart = targetDoc as PartDocument;
        if (rootAsm is null && rootPart is null)
            return Fail(ctx, InventorErrorCodes.WRONG_DOCUMENT_TYPE,
                "audit_model requires a part or assembly document.");

        var isAssembly = rootAsm is not null;
        var startedUtc = DateTime.UtcNow;
        var stopDeadlineUtc = ModelAuditPolicy.ComputeStopDeadline(ctx.DeadlineUtc, startedUtc);

        ModelAuditPolicy.PartitionApplicableChecks(options.Checks, isAssembly, out var applicable, out var notApplicable);

        // Collect unique loaded referenced documents without opening or activating anything.
        var allDocs = new List<global::Inventor.Document> { targetDoc };
        var assemblies = new List<AssemblyDocument>();
        var parts = new List<PartDocument>();
        if (rootAsm is not null) assemblies.Add(rootAsm);
        if (rootPart is not null) parts.Add(rootPart);

        var referencedCount = 0;
        var referenceWalkFailed = false;
        var seenDocKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        seenDocKeys.Add(DocKey(targetDoc));

        try
        {
            foreach (global::Inventor.Document r in targetDoc.AllReferencedDocuments)
            {
                var key = DocKey(r);
                if (!seenDocKeys.Add(key)) continue;
                referencedCount++;
                allDocs.Add(r);
                if (r is AssemblyDocument subAsm) assemblies.Add(subAsm);
                else if (r is PartDocument subPart) parts.Add(subPart);
            }
        }
        catch
        {
            referenceWalkFailed = true;
        }

        var occurrencesCount = 0;
        if (rootAsm is not null)
        {
            try { occurrencesCount = CountOccurrences(rootAsm.ComponentDefinition.Occurrences, stopDeadlineUtc); }
            catch { occurrencesCount = 0; }
        }

        var constraintsTotal = 0;
        var constraintsSuppressed = 0;
        var anyRequiresUpdate = false;

        var checks = new Dictionary<string, AuditCheckAccumulator>(StringComparer.Ordinal);
        var notFinished = new List<string>();
        var timedOut = false;

        for (var i = 0; i < applicable.Count; i++)
        {
            var checkName = applicable[i];
            if (timedOut || ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
            {
                timedOut = true;
                notFinished.Add(checkName);
                continue;
            }

            var acc = new AuditCheckAccumulator(options.MaxItems);
            checks[checkName] = acc;

            var completed = checkName switch
            {
                ModelAuditPolicy.CheckDocuments => RunDocumentsCheck(allDocs, referenceWalkFailed, acc, stopDeadlineUtc, ref anyRequiresUpdate),
                ModelAuditPolicy.CheckReferences => RunReferencesCheck(targetDoc, isAssembly, assemblies, options.RootDir, referenceWalkFailed, acc, stopDeadlineUtc),
                ModelAuditPolicy.CheckConstraints => RunConstraintsCheck(assemblies, referenceWalkFailed, acc, stopDeadlineUtc, ref constraintsTotal, ref constraintsSuppressed),
                ModelAuditPolicy.CheckDof => RunDofCheck(rootAsm!, acc, stopDeadlineUtc),
                ModelAuditPolicy.CheckFeatures => RunFeaturesCheck(parts, referenceWalkFailed, acc, stopDeadlineUtc),
                ModelAuditPolicy.CheckSketches => RunSketchesCheck(parts, referenceWalkFailed, acc, stopDeadlineUtc),
                _ => true,
            };

            if (!completed)
            {
                timedOut = true;
                notFinished.Add(checkName);
            }
        }

        // Fill constraint totals cheaply if the constraints check was not requested on an assembly.
        if (rootAsm is not null && !checks.ContainsKey(ModelAuditPolicy.CheckConstraints) && !timedOut)
        {
            foreach (var asm in assemblies)
            {
                try { constraintsTotal += asm.ComponentDefinition.Constraints.Count; } catch { }
            }
        }

        double? massG = null;
        if (options.IncludeMass)
        {
            if (timedOut || ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
            {
                notFinished.Add("mass");
            }
            else if (TryReadMassGrams(rootAsm, rootPart, out var computedMass))
            {
                massG = computedMass;
            }
            else
            {
                notFinished.Add("mass");
            }
        }

        var totalErrors = 0;
        var totalWarnings = 0;
        var totalUnreadable = 0;
        foreach (var acc in checks.Values)
        {
            totalErrors += acc.Errors;
            totalWarnings += acc.Warnings;
            totalUnreadable += acc.Unreadable;
        }

        var (status, complete) = ModelAuditPolicy.ComputeStatus(
            totalErrors, totalWarnings, totalUnreadable, notFinished.Count);
        var summary = ModelAuditPolicy.BuildSummary(status, checks, notFinished, anyRequiresUpdate);

        var checksJson = new JObject();
        foreach (var kv in checks)
            checksJson[kv.Key] = kv.Value.ToJson();

        var data = new JObject
        {
            ["status"] = status,
            ["complete"] = complete,
            ["summary"] = summary,
            ["document"] = BuildDocumentInfo(targetDoc, isAssembly),
            ["counts"] = new JObject
            {
                ["occurrences"] = occurrencesCount,
                ["referenced_documents"] = referencedCount,
                ["assemblies"] = assemblies.Count,
                ["parts"] = parts.Count,
                ["constraints"] = constraintsTotal,
                ["constraints_suppressed"] = constraintsSuppressed,
            },
            ["checks"] = checksJson,
            ["not_applicable"] = new JArray(notApplicable),
            ["not_finished"] = new JArray(notFinished),
        };

        if (options.IncludeMass)
            data["mass_g"] = massG.HasValue ? (JToken)massG.Value : JValue.CreateNull();

        return Ok(ctx, data);
    }

    private static bool RunDocumentsCheck(
        IReadOnlyList<global::Inventor.Document> docs,
        bool referenceWalkFailed,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc,
        ref bool anyRequiresUpdate)
    {
        if (referenceWalkFailed)
            acc.RecordUnreadable();

        foreach (var d in docs)
        {
            if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                return false;

            var title = SafeTitle(d);
            var path = SafePath(d);

            try
            {
                if (d.Dirty)
                {
                    acc.AddWarning(new JObject
                    {
                        ["level"] = "warning",
                        ["document"] = title,
                        ["path"] = path,
                        ["issue"] = "unsaved",
                    });
                }
            }
            catch
            {
                acc.RecordUnreadable();
            }

            try
            {
                if (d.RequiresUpdate)
                {
                    anyRequiresUpdate = true;
                    acc.AddWarning(new JObject
                    {
                        ["level"] = "warning",
                        ["document"] = title,
                        ["path"] = path,
                        ["issue"] = "requires_update",
                    });
                }
            }
            catch
            {
                acc.RecordUnreadable();
            }
        }

        return true;
    }

    private static bool RunReferencesCheck(
        global::Inventor.Document rootDoc,
        bool isAssembly,
        IReadOnlyList<AssemblyDocument> assemblies,
        string? rootDir,
        bool referenceWalkFailed,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc)
    {
        if (referenceWalkFailed)
            acc.RecordUnreadable();

        var rootDirs = rootDir is not null ? new string?[] { rootDir } : null;
        var seenIssues = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (isAssembly)
        {
            foreach (var asm in assemblies)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                if (!CheckAssemblyReferences(asm, rootDirs, seenIssues, acc, stopDeadlineUtc))
                    return false;
            }
        }
        else
        {
            if (!CheckFileDescriptors(rootDoc, rootDirs, seenIssues, acc, stopDeadlineUtc))
                return false;
        }

        return true;
    }

    private static bool CheckAssemblyReferences(
        AssemblyDocument asm,
        string?[]? rootDirs,
        HashSet<string> seenIssues,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc)
    {
        var asmTitle = SafeTitle(asm);

        // Distinguish references that only appear on suppressed occurrences from active ones,
        // because Inventor's ReferenceMissing flag can report true for suppressed references too.
        var activeRefPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var suppressedRefPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (ComponentOccurrence occ in asm.ComponentDefinition.Occurrences)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                var occSuppressed = false;
                try { occSuppressed = occ.Suppressed; } catch { }
                string? occRefPath = null;
                try { occRefPath = occ.ReferencedDocumentDescriptor?.FullDocumentName; } catch { }
                if (string.IsNullOrEmpty(occRefPath)) continue;
                var normalized = NormalizeKeyPath(occRefPath!);
                if (occSuppressed) suppressedRefPaths.Add(normalized);
                else activeRefPaths.Add(normalized);
            }
        }
        catch
        {
            // Keep going; DocumentDescriptor.ReferenceSuppressed still filters suppressed refs.
        }

        try
        {
            foreach (DocumentDescriptor dd in asm.ReferencedDocumentDescriptors)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                string? refPath = null;
                string? refDisplay = null;
                try { refPath = dd.FullDocumentName; } catch { }
                try { refDisplay = dd.DisplayName; } catch { }

                var normPath = string.IsNullOrEmpty(refPath) ? "" : NormalizeKeyPath(refPath!);

                var isSuppressed = false;
                try { isSuppressed = dd.ReferenceSuppressed; } catch { }
                if (!isSuppressed && normPath.Length > 0
                    && suppressedRefPaths.Contains(normPath)
                    && !activeRefPaths.Contains(normPath))
                {
                    isSuppressed = true;
                }

                if (isSuppressed)
                    continue;

                bool missing;
                try { missing = dd.ReferenceMissing; }
                catch
                {
                    acc.RecordUnreadable();
                    continue;
                }

                if (missing)
                {
                    var reportedPath = string.IsNullOrEmpty(refPath) ? refDisplay : refPath;
                    if (seenIssues.Add(asmTitle + "|missing|" + (reportedPath ?? "")))
                    {
                        acc.AddError(new JObject
                        {
                            ["level"] = "error",
                            ["document"] = asmTitle,
                            ["path"] = reportedPath,
                            ["issue"] = "missing_reference",
                        });
                    }
                    continue;
                }

                if (rootDirs is not null && !string.IsNullOrEmpty(refPath)
                    && !DocumentStatePolicy.IsUnder(refPath!, rootDirs))
                {
                    if (seenIssues.Add(asmTitle + "|outside|" + normPath))
                    {
                        acc.AddWarning(new JObject
                        {
                            ["level"] = "warning",
                            ["document"] = asmTitle,
                            ["path"] = refPath,
                            ["issue"] = "outside_root_dir",
                        });
                    }
                }
            }

            return true;
        }
        catch
        {
            acc.RecordUnreadable();
            return true;
        }
    }

    private static bool CheckFileDescriptors(
        global::Inventor.Document doc,
        string?[]? rootDirs,
        HashSet<string> seenIssues,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc)
    {
        var docTitle = SafeTitle(doc);
        try
        {
            foreach (FileDescriptor fd in doc.File.ReferencedFileDescriptors)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                string? refPath = null;
                try { refPath = fd.FullFileName; } catch { }

                bool missing;
                try { missing = fd.ReferenceMissing; }
                catch
                {
                    acc.RecordUnreadable();
                    continue;
                }

                if (missing)
                {
                    if (seenIssues.Add(docTitle + "|missing|" + (refPath ?? "")))
                    {
                        acc.AddError(new JObject
                        {
                            ["level"] = "error",
                            ["document"] = docTitle,
                            ["path"] = refPath,
                            ["issue"] = "missing_reference",
                        });
                    }
                    continue;
                }

                if (rootDirs is not null && !string.IsNullOrEmpty(refPath)
                    && !DocumentStatePolicy.IsUnder(refPath!, rootDirs))
                {
                    var normPath = NormalizeKeyPath(refPath!);
                    if (seenIssues.Add(docTitle + "|outside|" + normPath))
                    {
                        acc.AddWarning(new JObject
                        {
                            ["level"] = "warning",
                            ["document"] = docTitle,
                            ["path"] = refPath,
                            ["issue"] = "outside_root_dir",
                        });
                    }
                }
            }
        }
        catch
        {
            acc.RecordUnreadable();
        }
        return true;
    }

    private static bool RunConstraintsCheck(
        IReadOnlyList<AssemblyDocument> assemblies,
        bool referenceWalkFailed,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc,
        ref int constraintsTotal,
        ref int constraintsSuppressed)
    {
        if (referenceWalkFailed)
            acc.RecordUnreadable();

        foreach (var asm in assemblies)
        {
            if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                return false;

            var asmTitle = SafeTitle(asm);
            AssemblyConstraints constraints;
            try { constraints = asm.ComponentDefinition.Constraints; }
            catch
            {
                acc.RecordUnreadable();
                continue;
            }

            foreach (AssemblyConstraint c in constraints)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                constraintsTotal++;
                try
                {
                    if (c.Suppressed)
                    {
                        constraintsSuppressed++;
                        continue;
                    }

                    var h = c.HealthStatus;
                    var cls = ModelAuditPolicy.ClassifyHealth(h.ToString(), (int)h);
                    if (cls.Severity == AuditSeverity.Ignore)
                        continue;

                    var name = "";
                    try { name = c.Name ?? ""; } catch { }
                    var occs = new JArray();
                    try { if (c.OccurrenceOne is { Name: { Length: > 0 } n1 }) occs.Add(n1); } catch { }
                    try { if (c.OccurrenceTwo is { Name: { Length: > 0 } n2 }) occs.Add(n2); } catch { }

                    var item = new JObject
                    {
                        ["level"] = cls.Severity == AuditSeverity.Error ? "error" : "warning",
                        ["document"] = asmTitle,
                        ["name"] = name,
                        ["health"] = cls.Label,
                        ["occurrences"] = occs,
                    };

                    if (cls.Severity == AuditSeverity.Error) acc.AddError(item);
                    else acc.AddWarning(item);
                }
                catch
                {
                    acc.RecordUnreadable();
                }
            }
        }

        return true;
    }

    private static bool RunDofCheck(
        AssemblyDocument rootAsm,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc)
    {
        ComponentOccurrences occs;
        try { occs = rootAsm.ComponentDefinition.Occurrences; }
        catch
        {
            acc.RecordUnreadable();
            return true;
        }

        foreach (ComponentOccurrence occ in occs)
        {
            if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                return false;

            try
            {
                if (occ.Suppressed) continue;
                if (occ.Grounded) continue;

                occ.GetDegreesOfFreedom(out var transCount, out _, out var rotCount, out _, out _);
                if (transCount > 0 || rotCount > 0)
                {
                    acc.AddWarning(new JObject
                    {
                        ["level"] = "warning",
                        ["occurrence"] = occ.Name,
                        ["translation"] = transCount,
                        ["rotation"] = rotCount,
                    });
                }
            }
            catch
            {
                acc.RecordUnreadable();
            }
        }

        return true;
    }

    private static bool RunFeaturesCheck(
        IReadOnlyList<PartDocument> parts,
        bool referenceWalkFailed,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc)
    {
        if (referenceWalkFailed)
            acc.RecordUnreadable();

        foreach (var part in parts)
        {
            if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                return false;

            var partTitle = SafeTitle(part);
            PartFeatures features;
            try { features = part.ComponentDefinition.Features; }
            catch
            {
                acc.RecordUnreadable();
                continue;
            }

            foreach (PartFeature f in features)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                try
                {
                    if (f.Suppressed) continue;

                    var h = f.HealthStatus;
                    var cls = ModelAuditPolicy.ClassifyHealth(h.ToString(), (int)h);
                    if (cls.Severity == AuditSeverity.Ignore)
                        continue;

                    var name = "";
                    string? type = null;
                    try { name = f.Name ?? ""; } catch { }
                    try { type = EnumText.Friendly(f.Type.ToString()); } catch { }

                    var item = new JObject
                    {
                        ["level"] = cls.Severity == AuditSeverity.Error ? "error" : "warning",
                        ["document"] = partTitle,
                        ["name"] = name,
                        ["type"] = type,
                        ["health"] = cls.Label,
                    };

                    if (cls.Severity == AuditSeverity.Error) acc.AddError(item);
                    else acc.AddWarning(item);
                }
                catch
                {
                    acc.RecordUnreadable();
                }
            }
        }

        return true;
    }

    private static bool RunSketchesCheck(
        IReadOnlyList<PartDocument> parts,
        bool referenceWalkFailed,
        AuditCheckAccumulator acc,
        DateTime? stopDeadlineUtc)
    {
        if (referenceWalkFailed)
            acc.RecordUnreadable();

        foreach (var part in parts)
        {
            if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                return false;

            var partTitle = SafeTitle(part);
            PlanarSketches sketches;
            try { sketches = part.ComponentDefinition.Sketches; }
            catch
            {
                acc.RecordUnreadable();
                continue;
            }

            foreach (PlanarSketch sk in sketches)
            {
                if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                    return false;

                try
                {
                    try
                    {
                        var skHealth = ModelAuditPolicy.ClassifyHealth(sk.HealthStatus.ToString(), (int)sk.HealthStatus);
                        if (skHealth.Label == "suppressed" || skHealth.Label == "beyond_stop_node")
                            continue;
                    }
                    catch { }

                    var cs = sk.ConstraintStatus;
                    var cls = ModelAuditPolicy.ClassifySketchConstraintStatus(cs.ToString(), (int)cs);
                    if (cls.Severity == AuditSeverity.Ignore)
                        continue;

                    var name = "";
                    try { name = sk.Name ?? ""; } catch { }

                    acc.AddWarning(new JObject
                    {
                        ["level"] = "warning",
                        ["document"] = partTitle,
                        ["name"] = name,
                        ["issue"] = cls.Label,
                    });
                }
                catch
                {
                    acc.RecordUnreadable();
                }
            }
        }

        return true;
    }

    private static bool TryReadMassGrams(AssemblyDocument? asm, PartDocument? part, out double massGrams)
    {
        massGrams = 0;
        try
        {
            var mp = asm is not null
                ? asm.ComponentDefinition.MassProperties
                : part!.ComponentDefinition.MassProperties;

            // Computing an uncached mass property can mark a clean document dirty unless caching is disabled.
            var prevCache = mp.CacheResultsOnCompute;
            try
            {
                mp.CacheResultsOnCompute = false;
                massGrams = Math.Round(UnitConvert.KgToG(mp.Mass), 3);
                return true;
            }
            finally
            {
                try { mp.CacheResultsOnCompute = prevCache; } catch { }
            }
        }
        catch
        {
            return false;
        }
    }

    private static JObject BuildDocumentInfo(global::Inventor.Document doc, bool isAssembly)
    {
        var title = SafeTitle(doc);
        var path = SafePath(doc);
        string? partNumber = null;
        string? description = null;
        try
        {
            var propSet = doc.PropertySets[DesignTrackingPropertiesGuid];
            try
            {
                var pn = propSet["Part Number"]?.Value?.ToString();
                if (!string.IsNullOrEmpty(pn)) partNumber = pn;
            }
            catch { }
            try
            {
                var desc = propSet["Description"]?.Value?.ToString();
                if (!string.IsNullOrEmpty(desc)) description = desc;
            }
            catch { }
        }
        catch { }

        return new JObject
        {
            ["title"] = title,
            ["path"] = path,
            ["type"] = isAssembly ? "assembly" : "part",
            ["part_number"] = partNumber,
            ["description"] = description,
        };
    }

    private static int CountOccurrences(System.Collections.IEnumerable occurrences, DateTime? stopDeadlineUtc)
    {
        var total = 0;
        foreach (ComponentOccurrence occ in occurrences)
        {
            if (ModelAuditPolicy.IsPastDeadline(stopDeadlineUtc, DateTime.UtcNow))
                break;
            total++;
            try
            {
                if (occ.SubOccurrences != null && occ.SubOccurrences.Count > 0)
                    total += CountOccurrences(occ.SubOccurrences, stopDeadlineUtc);
            }
            catch { }
        }
        return total;
    }

    private static string DocKey(global::Inventor.Document doc)
    {
        string? path = null;
        string? internalName = null;
        try { path = doc.FullFileName; } catch { }
        try { internalName = doc.InternalName; } catch { }
        if (!string.IsNullOrEmpty(path)) return "P:" + NormalizeKeyPath(path!);
        if (!string.IsNullOrEmpty(internalName)) return "I:" + internalName;
        return "T:" + SafeTitle(doc);
    }

    private static string NormalizeKeyPath(string path)
    {
        try { return System.IO.Path.GetFullPath(path); }
        catch { return path; }
    }

    private static string SafeTitle(object doc)
    {
        try { return ((global::Inventor.Document)doc).DisplayName ?? ""; }
        catch { return ""; }
    }

    private static string? SafePath(global::Inventor.Document doc)
    {
        try
        {
            var full = doc.FullFileName;
            return string.IsNullOrEmpty(full) ? null : full;
        }
        catch
        {
            return null;
        }
    }
}
#endif
