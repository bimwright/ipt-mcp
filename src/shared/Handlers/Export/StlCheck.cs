using System;
using System.Collections.Generic;
using System.Linq;

namespace Bimwright.Ipt.Shared.Handlers.Export;

/// <summary>
/// Read-back check of one exported solid against its source body: the triangles written are all there, the surface
/// is closed (every edge shared by two triangles running it in opposite directions) and encloses a positive volume,
/// and that volume and the bounding box match the body within what the facet tolerance allows. Host-free; source
/// values are in mm, the solid's coordinates in file units.
/// </summary>
public static class StlCheck
{
    /// <summary>Relative accuracy asked of the body's own volume; the allowance includes it.</summary>
    public const double BodyVolumeAccuracy = 1e-4;

    /// <summary>Relative rounding of a written coordinate (a binary STL keeps a float).</summary>
    private const double CoordinateRounding = 1e-6;

    public sealed class Result
    {
        public bool Ok { get; set; }
        public string? Reason { get; set; }
        public int Triangles { get; set; }
        public bool Closed { get; set; }
        public int OpenEdges { get; set; }
        public int NonManifoldEdges { get; set; }
        public int InconsistentEdges { get; set; }
        public double VolumeRelError { get; set; }
        public double VolumeRelTolerance { get; set; }
        public double BBoxErrorMm { get; set; }
        public double BBoxToleranceMm { get; set; }
    }

    /// <param name="solid">The solid read back from the file.</param>
    /// <param name="expectedTriangles">Triangles written for it.</param>
    /// <param name="bodyVolumeMm3">The source body's volume.</param>
    /// <param name="bodyBoxMm">The source body's precise box: min x, y, z, max x, y, z.</param>
    /// <param name="toleranceMm">The facet tolerance: the largest gap between a facet and the surface.</param>
    /// <param name="mmPerFileUnit">1000 for a file in metres, 1 in mm.</param>
    public static Result Compare(StlFile.Solid solid, int expectedTriangles, double bodyVolumeMm3, double[] bodyBoxMm,
        double toleranceMm, double mmPerFileUnit)
    {
        var soup = new List<double>(solid.Soup.Count);
        foreach (var c in solid.Soup) soup.Add(c * mmPerFileUnit);
        var extent = bodyBoxMm.Select(Math.Abs).DefaultIfEmpty(0).Max();
        var rounding = Math.Max(extent, 1) * CoordinateRounding;
        var mesh = StlMesh.FromSoup(soup, 0);   // the writer repeats a shared vertex's exact value

        var result = new Result
        {
            Triangles = solid.TriangleCount,
            OpenEdges = mesh.OpenEdges,
            NonManifoldEdges = mesh.NonManifoldEdges,
            InconsistentEdges = mesh.InconsistentEdges,
            Closed = mesh.IsClosed,
        };

        // The facets stay within the tolerance of the surface, so the enclosed volume moves by at most area x
        // tolerance; add the body volume's own accuracy and the rounding of written coordinates.
        var volume = Math.Abs(bodyVolumeMm3);
        var allowed = mesh.Area * (toleranceMm + rounding) + BodyVolumeAccuracy * volume;
        result.VolumeRelError = Math.Abs(mesh.Volume - bodyVolumeMm3) / Math.Max(volume, 1e-9);
        result.VolumeRelTolerance = allowed / Math.Max(volume, 1e-9);
        result.BBoxErrorMm = mesh.TriangleCount == 0 ? double.PositiveInfinity
            : bodyBoxMm.Zip(mesh.Box, (a, b) => Math.Abs(a - b)).Max();
        result.BBoxToleranceMm = toleranceMm + rounding;

        if (solid.TriangleCount != expectedTriangles)
            result.Reason = $"read {solid.TriangleCount} triangles, wrote {expectedTriangles}";
        else if (mesh.OpenEdges > 0 || mesh.NonManifoldEdges > 0)
            result.Reason = $"surface is not closed: {mesh.OpenEdges} open and {mesh.NonManifoldEdges} non-manifold edges";
        else if (mesh.InconsistentEdges > 0)
            result.Reason = $"{mesh.InconsistentEdges} edges join triangles facing opposite ways";
        else if (!(mesh.Volume > 0))
            result.Reason = "triangles face inward (the enclosed volume is not positive)";
        else if (result.VolumeRelError > result.VolumeRelTolerance)
            result.Reason = "enclosed volume differs from the body's beyond the facet tolerance";
        else if (result.BBoxErrorMm > result.BBoxToleranceMm)
            result.Reason = "bounding box differs from the body's beyond the facet tolerance";
        result.Ok = result.Reason == null;
        return result;
    }
}
