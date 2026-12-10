using System.Text;
using Bimwright.Ipt.Shared.Handlers.Export;

namespace Bimwright.Ipt.Tests;

/// <summary>export_bodies_stl read-back: closed, outward, and the body's volume and box within the facet tolerance.</summary>
public sealed class StlCheckTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ipt-stlcheck-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>Writes the facets the way the handler does (cm source → file units) and reads the solid back.</summary>
    private StlFile.Solid RoundTrip(double[] c, int[] i, double scaleFromCm, bool binary = false)
    {
        var mesh = StlMesh.FromFacets(c, i, 1e-5);
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".stl");
        if (binary) using (var s = File.Create(path)) StlFile.WriteBinary(s, "b", mesh, scaleFromCm);
        else using (var w = new StreamWriter(path, false, new UTF8Encoding(false))) StlFile.WriteAsciiSolid(w, "b", mesh, scaleFromCm);
        return StlFile.Read(path)[0];
    }

    [Theory]
    [InlineData(0.01, 1000.0, false)]   // metres
    [InlineData(10.0, 1.0, false)]      // mm
    [InlineData(0.01, 1000.0, true)]
    public void A_box_body_passes_in_metres_and_mm_ascii_and_binary(double scaleFromCm, double mmPerFileUnit, bool binary)
    {
        // 30 x 30 x 30 mm box at (100, 200, 300) mm, in Inventor centimetres
        var (c, i) = StlTestMeshes.Cube(3, new double[] { 10, 20, 30 });
        var solid = RoundTrip(c, i, scaleFromCm, binary);
        var check = StlCheck.Compare(solid, 12, 27000, new double[] { 100, 200, 300, 130, 230, 330 }, 0.1, mmPerFileUnit);
        Assert.True(check.Ok, check.Reason);
        Assert.True(check.Closed);
        Assert.InRange(check.VolumeRelError, 0, 1e-6);
        Assert.InRange(check.BBoxErrorMm, 0, 1e-3);
    }

    [Fact]
    public void A_sphere_faceted_within_the_tolerance_passes_against_the_true_sphere()
    {
        var (c, i, gapCm) = StlTestMeshes.Sphere(5, 24, 48);
        var solid = RoundTrip(c, i, 10);
        var r = 50.0;
        var check = StlCheck.Compare(solid, solid.TriangleCount, 4.0 / 3 * Math.PI * r * r * r,
            new[] { -r, -r, -r, r, r, r }, toleranceMm: gapCm * 10, mmPerFileUnit: 1);
        Assert.True(check.Ok, check.Reason);
        Assert.True(check.VolumeRelError > 1e-3, "a coarse sphere loses measurable volume");
    }

    [Fact]
    public void A_tolerance_far_below_the_real_facet_gap_fails_the_volume_check()
    {
        var (c, i, gapCm) = StlTestMeshes.Sphere(5, 24, 48);
        var solid = RoundTrip(c, i, 10);
        var r = 50.0;
        var check = StlCheck.Compare(solid, solid.TriangleCount, 4.0 / 3 * Math.PI * r * r * r,
            new[] { -r, -r, -r, r, r, r }, toleranceMm: gapCm * 10 / 50, mmPerFileUnit: 1);
        Assert.False(check.Ok);
        Assert.Contains("volume", check.Reason);
    }

    [Fact]
    public void A_missing_triangle_is_reported_as_a_count_and_as_an_open_surface()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var full = RoundTrip(c, i, 10);
        var cut = new StlFile.Solid("b", full.Soup.Take(full.Soup.Count - 9).ToList());
        var box = new double[] { 0, 0, 0, 10, 10, 10 };

        var count = StlCheck.Compare(cut, 12, 1000, box, 0.1, 1);
        Assert.False(count.Ok);
        Assert.Contains("read 11 triangles, wrote 12", count.Reason);

        var open = StlCheck.Compare(cut, 11, 1000, box, 0.1, 1);
        Assert.False(open.Ok);
        Assert.False(open.Closed);
        Assert.Equal(3, open.OpenEdges);
        Assert.Contains("not closed", open.Reason);
    }

    [Fact]
    public void A_solid_written_inside_out_is_refused()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var solid = RoundTrip(c, i, 10);
        var soup = solid.Soup.ToList();
        for (var t = 0; t < soup.Count; t += 9)
            for (var k = 0; k < 3; k++) (soup[t + 3 + k], soup[t + 6 + k]) = (soup[t + 6 + k], soup[t + 3 + k]);
        var check = StlCheck.Compare(new StlFile.Solid("b", soup), 12, 1000, new double[] { 0, 0, 0, 10, 10, 10 }, 0.1, 1);
        Assert.False(check.Ok);
        Assert.Contains("inward", check.Reason);
    }

    [Theory]
    [InlineData(1100, new double[] { 0, 0, 0, 10, 10, 10 }, "volume")]     // 10 % more than the file encloses
    [InlineData(1000, new double[] { 0, 0, 0, 10, 10, 10.5 }, "bounding box")]
    [InlineData(1000, new double[] { 5, 0, 0, 15, 10, 10 }, "bounding box")] // same size, moved: wrong units or coordinates
    public void A_file_that_does_not_match_the_body_is_refused(double volume, double[] box, string reason)
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var check = StlCheck.Compare(RoundTrip(c, i, 10), 12, volume, box, 0.1, 1);
        Assert.False(check.Ok);
        Assert.Contains(reason, check.Reason);
    }

    [Fact]
    public void Reading_a_metre_file_as_mm_is_caught_by_the_size_checks()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var check = StlCheck.Compare(RoundTrip(c, i, 0.01), 12, 1000, new double[] { 0, 0, 0, 10, 10, 10 }, 0.1, mmPerFileUnit: 1);
        Assert.False(check.Ok);
    }
}
