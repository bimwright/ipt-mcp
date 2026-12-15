#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Inventor;
using Newtonsoft.Json.Linq;
using Path = System.IO.Path;
using File = System.IO.File;

namespace Bimwright.Ipt.Shared.Handlers.Export;

/// <summary>
/// <c>export_bodies_stl</c> — writes solid bodies of part documents already in memory to STL with a name per body,
/// for CFD meshers such as OpenFOAM's snappyHexMesh. <c>layout=combined</c> writes one ASCII file with a named
/// <c>solid</c> per body; <c>per_body</c> writes <c>&lt;solid&gt;.stl</c> per body (ASCII or binary). Facets come
/// from <see cref="SurfaceBody.CalculateFacets"/>; <see cref="StlMesh"/> merges the copies of shared edge points,
/// turns the triangles outward and checks the surface is closed. Coordinates are written in <c>units</c> (m or mm),
/// in each part's own coordinates. Everything is validated before the first write, as in <c>export_bodies_sat</c>;
/// <c>verify</c> reads every file back (<see cref="StlCheck"/>). Does not change the documents.
/// </summary>
public sealed class ExportBodiesStlHandler : HandlerBase, IInventorCommand
{
    public string Name => "export_bodies_stl";
    public bool IsReadOnly => false;

    /// <summary>Points of one body closer than this (cm, = 0.1 µm) are one vertex.</summary>
    private const double WeldToleranceCm = 1e-5;

    private sealed class Target
    {
        public string Document = "";
        public string Key = "";
        public int Index;
        public SurfaceBody Body = null!;
        public string Solid = "";
        public string File = "";
        public JObject Row = new();
        public int Triangles;
        public double VolumeMm3;
        public double[] BoxMm = new double[6];
        public bool Written;
    }

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        var app = (Application)ctx.Application!;
        if (p["items"] is not JArray items || items.Count == 0)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "items must be a non-empty array of {document, bodies?, key?, names?}");
        if (items.Count > ExportBodiesSatHandler.MaxItems)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"at most {ExportBodiesSatHandler.MaxItems} items per call");
        var options = StlExportOptions.Parse(p, out var optionError);
        if (options == null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, optionError!);
        var outDir = p["out_dir"]?.Type == JTokenType.String ? (string)p["out_dir"]! : "";
        var outDirError = ExportPathPolicy.ValidateWriteFolderPath(outDir, "out_dir", requireExists: false);
        if (outDirError != null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, outDirError);
        var verify = p["verify"]?.Type != JTokenType.Boolean || (bool)p["verify"]!;
        var overwrite = p["overwrite"]?.Type == JTokenType.Boolean && (bool)p["overwrite"]!;
        var detail = p["detail"]?.Type == JTokenType.Boolean && (bool)p["detail"]!;

        // ---- preflight: resolve everything before writing anything ----
        var targets = new List<Target>();
        var solids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not JObject item)
                return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"items[{i}] must be an object");
            if (StlExportOptions.ValidateNames(item["names"], $"items[{i}]") is { } namesError)
                return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, namesError);
            if (!ActiveDocumentSupport.TryGetPart(ctx, item, Name, out _, out var part, out var failure))
                return failure!;
            var def = part.ComponentDefinition;
            var bodies = def.SurfaceBodies;
            string docPath = "";
            try { docPath = part.FullFileName; } catch { }
            var key = item["key"]?.Type == JTokenType.String ? (string)item["key"]! : Path.GetFileNameWithoutExtension(docPath);
            if (string.IsNullOrWhiteSpace(key)) key = part.DisplayName;

            var indices = new List<int>();
            try
            {
                if (item["bodies"] is JArray refs && refs.Count > 0)
                    foreach (var r in refs) indices.Add(ExportBodiesSatHandler.BodyIndex(def, (string?)r ?? ""));
                else for (var b = 1; b <= bodies.Count; b++) indices.Add(b);
            }
            catch (ArgumentException ex) { return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"items[{i}]: {ex.Message}"); }
            indices = indices.Distinct().ToList();
            if (indices.Count == 0)
                return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"items[{i}] ({key}) has no solid bodies");

            var given = new Dictionary<int, string>();
            if (item["names"] is JObject names)
            {
                foreach (var pair in names.Properties())
                {
                    int index;
                    try { index = ExportBodiesSatHandler.BodyIndex(def, pair.Name); }
                    catch (ArgumentException ex) { return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"items[{i}].names: {ex.Message}"); }
                    if (!indices.Contains(index))
                        return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"items[{i}].names['{pair.Name}'] names body:{index}, which is not exported");
                    given[index] = (string)pair.Value!;
                }
            }

            var document = string.IsNullOrEmpty(docPath) ? part.DisplayName : docPath;
            foreach (var index in indices)
            {
                var body = bodies[index];
                var solid = given.TryGetValue(index, out var name) ? name : StlExportOptions.DefaultSolidName(key, body.Name);
                if (!solids.Add(solid))
                    return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT,
                        $"solid name '{solid}' is used twice (names ignore case) — give items distinct keys or pass names");
                var file = options.Combined ? Path.Combine(outDir, options.FileName) : Path.Combine(outDir, solid + ".stl");
                if (ExportPathPolicy.TryRejectPath(file, out var rejection))
                    return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, rejection);
                targets.Add(new Target { Document = document, Key = key, Index = index, Body = body, Solid = solid, File = file });
            }
            if (targets.Count > ExportBodiesSatHandler.MaxBodies)
                return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, $"at most {ExportBodiesSatHandler.MaxBodies} bodies per call; split the items");
        }
        if (!overwrite)
        {
            var existing = targets.Select(t => t.File).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(File.Exists).Select(Path.GetFileName).ToArray();
            if (existing.Length > 0)
                return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT,
                    $"{existing.Length} output file(s) already exist (e.g. {string.Join(", ", existing.Take(3))}); pass overwrite=true or another out_dir");
        }
        try { Directory.CreateDirectory(outDir); }
        catch (Exception ex) { return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "cannot create out_dir: " + ex.Message); }

        // ---- facet and write; per_body: one failure does not stop the rest; combined: all or nothing ----
        var tolCm = UnitConvert.MmToCm(options.ToleranceMm);
        var combinedFile = options.Combined ? Path.Combine(outDir, options.FileName) : null;
        string? combinedNote = null;
        if (combinedFile != null)
        {
            var temp = TempPath(combinedFile);
            try
            {
                using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
                    foreach (var t in targets)
                        if (Facet(t, tolCm, out var mesh))
                            StlFile.WriteAsciiSolid(writer, t.Solid, mesh!, options.ScaleFromCm);
                if (targets.Any(t => t.Row["error"] != null))
                {
                    combinedNote = "no file written: the combined file needs every body; fix or leave out the failed bodies";
                    File.Delete(temp);
                }
                else
                {
                    Replace(temp, combinedFile);
                    foreach (var t in targets) t.Written = true;
                }
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                combinedNote = "no file written: " + ex.GetBaseException().Message;
                foreach (var t in targets) t.Row["error"] ??= "the combined file was not written";
            }
        }
        else
        {
            foreach (var t in targets)
            {
                if (!Facet(t, tolCm, out var mesh)) continue;
                var temp = TempPath(t.File);
                try
                {
                    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write))
                    {
                        if (options.Ascii)
                        {
                            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                            StlFile.WriteAsciiSolid(writer, t.Solid, mesh!, options.ScaleFromCm);
                        }
                        else StlFile.WriteBinary(stream, t.Solid, mesh!, options.ScaleFromCm);
                    }
                    Replace(temp, t.File);
                    t.Written = true;
                }
                catch (Exception ex)
                {
                    TryDelete(temp);
                    t.Row["error"] = ex.GetBaseException().Message;
                }
            }
        }

        // ---- read back ----
        int verified = 0;
        double maxVolumeError = 0, maxBBoxError = 0;
        if (verify)
        {
            var readBack = new Dictionary<string, List<StlFile.Solid>>(StringComparer.OrdinalIgnoreCase);
            for (var n = 0; n < targets.Count; n++)
            {
                var t = targets[n];
                if (!t.Written) continue;
                try
                {
                    if (!readBack.TryGetValue(t.File, out var read)) readBack[t.File] = read = StlFile.Read(t.File);
                    var position = options.Combined ? n : 0;
                    if (position >= read.Count)
                        throw new InvalidDataException($"the file holds {read.Count} solid(s); solid {position + 1} is missing");
                    var solid = read[position];
                    var check = StlCheck.Compare(solid, t.Triangles, t.VolumeMm3, t.BoxMm, options.ToleranceMm, 10.0 / options.ScaleFromCm);
                    if (check.Ok && options.Ascii && solid.Name != t.Solid)
                    {
                        check.Ok = false;
                        check.Reason = $"read solid '{solid.Name}', wrote '{t.Solid}'";
                    }
                    t.Row["verify"] = ToJson(check);
                    maxVolumeError = Math.Max(maxVolumeError, check.VolumeRelError);
                    maxBBoxError = Math.Max(maxBBoxError, check.BBoxErrorMm);
                    if (check.Ok) verified++;
                }
                catch (Exception ex)
                {
                    t.Row["verify"] = new JObject { ["ok"] = false, ["reason"] = "read-back failed: " + ex.GetBaseException().Message };
                }
            }
        }

        var failures = new JArray();
        var rows = new JArray();
        var failed = 0;
        foreach (var t in targets)
        {
            var bad = t.Row["error"] != null || (verify && t.Written && t.Row["verify"]?["ok"]?.Value<bool>() != true);
            if (bad) { failed++; failures.Add(t.Row); }
            if (detail) rows.Add(t.Row);
        }

        var result = new JObject
        {
            ["ok"] = failed == 0,
            ["out_dir"] = outDir,
            ["layout"] = options.Layout,
            ["format"] = options.Format,
            ["units"] = options.Units,
            ["tolerance_mm"] = options.ToleranceMm,
        };
        if (combinedFile != null)
        {
            result["file"] = combinedFile;
            result["file_written"] = targets.All(t => t.Written);
            if (combinedNote != null) result["note"] = combinedNote;
        }
        else result["file_pattern"] = "<solid>.stl";
        result["requested"] = targets.Count;
        result["exported"] = targets.Count(t => t.Written);
        result["verified"] = verify ? verified : JValue.CreateNull();
        result["failed"] = failed;
        result["triangles"] = targets.Where(t => t.Written).Sum(t => (long)t.Triangles);
        result["solids"] = new JArray(targets.Select(t => t.Solid));
        result["failures"] = failures;
        if (verify)
        {
            result["max_volume_rel_error"] = maxVolumeError;
            result["max_bbox_error_mm"] = maxBBoxError;
        }
        if (detail) result["bodies"] = rows;
        return Ok(ctx, result);
    }

    /// <summary>Facets one body into its row; false with <c>error</c> set when it cannot.</summary>
    private static bool Facet(Target t, double tolCm, out StlMesh? mesh)
    {
        mesh = null;
        var row = t.Row;
        row["document"] = t.Document;
        row["key"] = t.Key;
        row["id"] = $"body:{t.Index}";
        row["solid"] = t.Solid;
        row["file"] = t.File;
        try
        {
            row["name"] = t.Body.Name;
            Box box;
            try { box = t.Body.PreciseRangeBox; } catch { box = t.Body.RangeBox; }
            t.BoxMm = new[]
            {
                UnitConvert.CmToMm(box.MinPoint.X), UnitConvert.CmToMm(box.MinPoint.Y), UnitConvert.CmToMm(box.MinPoint.Z),
                UnitConvert.CmToMm(box.MaxPoint.X), UnitConvert.CmToMm(box.MaxPoint.Y), UnitConvert.CmToMm(box.MaxPoint.Z),
            };
            t.VolumeMm3 = UnitConvert.Cm3ToMm3(t.Body.get_Volume(StlCheck.BodyVolumeAccuracy));
            t.Body.CalculateFacets(tolCm, out _, out _, out var coordinates, out _, out var indices);
            mesh = StlMesh.FromFacets(coordinates, indices, WeldToleranceCm);
            t.Triangles = mesh.TriangleCount;
            row["triangles"] = mesh.TriangleCount;
            row["volume_mm3"] = t.VolumeMm3;
            row["bbox_mm"] = new JObject
            {
                ["min"] = new JArray(t.BoxMm[0], t.BoxMm[1], t.BoxMm[2]),
                ["max"] = new JArray(t.BoxMm[3], t.BoxMm[4], t.BoxMm[5]),
            };
            if (mesh.Flipped) row["flipped"] = true;
            if (mesh.TriangleCount == 0)
            {
                row["error"] = "the body has no facets";
                mesh = null;
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            row["error"] = ex.GetBaseException().Message;
            mesh = null;
            return false;
        }
    }

    private static JObject ToJson(StlCheck.Result c)
    {
        var o = new JObject
        {
            ["ok"] = c.Ok,
            ["triangles"] = c.Triangles,
            ["closed"] = c.Closed,
            ["volume_rel_error"] = c.VolumeRelError,
            ["volume_rel_tolerance"] = c.VolumeRelTolerance,
            ["bbox_error_mm"] = c.BBoxErrorMm,
            ["bbox_tolerance_mm"] = c.BBoxToleranceMm,
        };
        if (!c.Closed)
        {
            o["open_edges"] = c.OpenEdges;
            o["nonmanifold_edges"] = c.NonManifoldEdges;
            o["inconsistent_edges"] = c.InconsistentEdges;
        }
        if (c.Reason != null) o["reason"] = c.Reason;
        return o;
    }

    private static string TempPath(string file) => file + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    private static void Replace(string temp, string file)
    {
        if (File.Exists(file)) File.Delete(file);
        File.Move(temp, file);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
#endif
