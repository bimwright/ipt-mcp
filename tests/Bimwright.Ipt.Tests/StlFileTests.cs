using System.Globalization;
using System.Text;
using Bimwright.Ipt.Shared.Handlers.Export;

namespace Bimwright.Ipt.Tests;

/// <summary>export_bodies_stl files: named ASCII solids (one or several per file) and binary files, read back.</summary>
public sealed class StlFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ipt-stl-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static StlMesh Cube(double s, double[]? at = null)
    {
        var (c, i) = StlTestMeshes.Cube(s, at);
        return StlMesh.FromFacets(c, i, 1e-5);
    }

    private string WriteAscii(string file, params (string Name, StlMesh Mesh, double Scale)[] solids)
    {
        var path = Path.Combine(_dir, file);
        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            foreach (var s in solids) StlFile.WriteAsciiSolid(writer, s.Name, s.Mesh, s.Scale);
        return path;
    }

    [Fact]
    public void An_ascii_solid_round_trips_its_name_triangles_and_scaled_coordinates()
    {
        // 2 cm cube at (1, 2, 3) cm written in metres (scale 0.01)
        var path = WriteAscii("one.stl", ("inlet", Cube(2, new double[] { 1, 2, 3 }), 0.01));
        var text = File.ReadAllText(path);
        Assert.StartsWith("solid inlet\n", text);
        Assert.EndsWith("endsolid inlet\n", text);

        var solid = Assert.Single(StlFile.Read(path));
        Assert.Equal("inlet", solid.Name);
        Assert.Equal(12, solid.TriangleCount);
        var xs = Enumerable.Range(0, solid.Soup.Count / 3).Select(k => solid.Soup[3 * k]).ToArray();
        Assert.Equal(0.01, xs.Min(), 12);
        Assert.Equal(0.03, xs.Max(), 12);
    }

    [Fact]
    public void A_combined_file_holds_each_named_solid_in_order()
    {
        var path = WriteAscii("bodies.stl", ("fluid", Cube(1), 10), ("heater", Cube(0.5, new double[] { 2, 0, 0 }), 10));
        var solids = StlFile.Read(path);
        Assert.Equal(new[] { "fluid", "heater" }, solids.Select(s => s.Name));
        Assert.All(solids, s => Assert.Equal(12, s.TriangleCount));
    }

    [Fact]
    public void Facet_normals_are_unit_length_and_point_out_of_the_body()
    {
        var path = WriteAscii("normals.stl", ("box", Cube(2), 1));
        var lines = File.ReadAllLines(path);
        var vertexRows = lines.Where(l => l.TrimStart().StartsWith("vertex")).Select(Numbers).ToArray();
        var normals = lines.Where(l => l.TrimStart().StartsWith("facet normal")).Select(Numbers).ToArray();
        Assert.Equal(12, normals.Length);
        for (var f = 0; f < normals.Length; f++)
        {
            var n = normals[f];
            Assert.Equal(1, Math.Sqrt(n.Sum(x => x * x)), 9);
            var centroid = Enumerable.Range(0, 3).Select(k => vertexRows.Skip(3 * f).Take(3).Average(v => v[k])).ToArray();
            var outward = Enumerable.Range(0, 3).Sum(k => n[k] * (centroid[k] - 1));   // cube centre (1, 1, 1)
            Assert.True(outward > 0, $"facet {f} normal points inward");
        }

        static double[] Numbers(string line) => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Skip(line.TrimStart().StartsWith("facet") ? 2 : 1)
            .Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray();
    }

    [Fact]
    public void Numbers_use_a_dot_whatever_the_culture_and_negative_zero_is_written_as_zero()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");   // decimal comma
            var path = WriteAscii("culture.stl", ("c", Cube(1.5, new double[] { -0.25, 0, 0 }), 1));
            var text = File.ReadAllText(path);
            Assert.DoesNotContain(",", text);
            Assert.DoesNotContain("-0 ", text);
            Assert.Contains("1.25", text);
            Assert.Equal(12, StlFile.Read(path)[0].TriangleCount);
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void A_binary_file_has_the_standard_size_a_header_that_is_not_ascii_and_round_trips()
    {
        var path = Path.Combine(_dir, "b.stl");
        using (var stream = File.Create(path)) StlFile.WriteBinary(stream, "outlet", Cube(2, new double[] { 1, 0, 0 }), 0.01);
        var bytes = File.ReadAllBytes(path);
        Assert.Equal(84 + 50 * 12, bytes.Length);
        Assert.False(Encoding.ASCII.GetString(bytes, 0, 5) == "solid");
        Assert.Equal(12u, BitConverter.ToUInt32(bytes, 80));

        var solid = Assert.Single(StlFile.Read(path));
        Assert.Equal("outlet", solid.Name);
        Assert.Equal(12, solid.TriangleCount);
        Assert.Equal(0.03, solid.Soup.Where((_, k) => k % 3 == 0).Max(), 6);
    }

    [Fact]
    public void A_binary_file_whose_header_starts_with_solid_is_still_read_as_binary()
    {
        var path = Path.Combine(_dir, "other.stl");
        using (var stream = File.Create(path)) StlFile.WriteBinary(stream, "x", Cube(1), 1);
        var bytes = File.ReadAllBytes(path);
        Encoding.ASCII.GetBytes("solid made elsewhere").CopyTo(bytes, 0);
        File.WriteAllBytes(path, bytes);
        Assert.Equal(12, Assert.Single(StlFile.Read(path)).TriangleCount);
    }

    [Theory]
    [InlineData("vertex 0 0 0\n", "outside a solid")]
    [InlineData("solid a\n  facet normal 0 0 1\n    outer loop\n      vertex 0 0 0\n", "has no endsolid")]
    [InlineData("solid a\n      vertex 0 0 x\nendsolid a\n", "not a number")]
    [InlineData("solid a\n      vertex 0 0 0\n      vertex 1 0 0\nendsolid a\n", "three vertices")]
    [InlineData("solid a\n      vertex 0 0\nendsolid a\n", "three coordinates")]
    [InlineData("solid a\nsolid b\n", "solid inside solid")]
    [InlineData("endsolid a\n", "endsolid without solid")]
    [InlineData("solid a\n  bogus line\nendsolid a\n", "unexpected")]
    public void Malformed_ascii_files_are_refused_with_the_line(string text, string message)
    {
        var path = Path.Combine(_dir, "bad.stl");
        File.WriteAllText(path, text);
        var ex = Assert.Throws<InvalidDataException>(() => StlFile.Read(path));
        Assert.Contains(message, ex.Message);
    }
}
