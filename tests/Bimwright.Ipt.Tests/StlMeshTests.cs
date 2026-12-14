using Bimwright.Ipt.Shared.Handlers.Export;

namespace Bimwright.Ipt.Tests;

/// <summary>export_bodies_stl mesh building: Inventor's per-face facets become one closed, outward surface.</summary>
public sealed class StlMeshTests
{
    private const double Weld = 1e-5;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cube_faceted_per_face_welds_into_one_closed_outward_surface(bool oneBased)
    {
        var (c, i) = StlTestMeshes.Cube(2, oneBased: oneBased);
        var mesh = StlMesh.FromFacets(c, i, Weld);

        Assert.Equal(24, c.Length / 3);              // 4 vertices per face before welding
        Assert.Equal(8, mesh.VertexCount);
        Assert.Equal(12, mesh.TriangleCount);
        Assert.True(mesh.IsClosed);
        Assert.False(mesh.Flipped);
        Assert.Equal(0, mesh.DegenerateDropped);
        Assert.Equal(8, mesh.Volume, 12);
        Assert.Equal(24, mesh.Area, 12);
        Assert.Equal(new double[] { 0, 0, 0, 2, 2, 2 }, mesh.Box);
    }

    [Fact]
    public void An_inward_wound_body_is_turned_outward()
    {
        var (c, i) = StlTestMeshes.Cube(3, inward: true);
        var mesh = StlMesh.FromFacets(c, i, Weld);
        Assert.True(mesh.Flipped);
        Assert.True(mesh.IsClosed);
        Assert.Equal(27, mesh.Volume, 12);
    }

    [Fact]
    public void A_missing_triangle_leaves_three_open_edges()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var mesh = StlMesh.FromFacets(c, i.Take(i.Length - 3).ToArray(), Weld);
        Assert.Equal(3, mesh.OpenEdges);
        Assert.False(mesh.IsClosed);
    }

    [Fact]
    public void One_triangle_wound_the_wrong_way_is_an_inconsistent_surface()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        (i[1], i[2]) = (i[2], i[1]);
        var mesh = StlMesh.FromFacets(c, i, Weld);
        Assert.Equal(0, mesh.OpenEdges);
        Assert.Equal(3, mesh.InconsistentEdges);
        Assert.False(mesh.IsClosed);
    }

    [Fact]
    public void A_third_triangle_on_an_edge_is_non_manifold()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var extra = c.Concat(new double[] { 0.5, 0.5, 5 }).ToArray();
        var fin = i.Concat(new[] { i[0], i[1], extra.Length / 3 }).ToArray();   // a fin on the first edge
        var mesh = StlMesh.FromFacets(extra, fin, Weld);
        Assert.True(mesh.NonManifoldEdges >= 1);
        Assert.False(mesh.IsClosed);
    }

    [Fact]
    public void Points_within_the_weld_tolerance_merge_even_across_a_grid_cell_boundary()
    {
        // the +X face is moved by 0.4 tolerance; its corners land in the next grid cell of the shared points
        var (c, i) = StlTestMeshes.Cube(1);
        for (var v = 20; v < 24; v++) c[3 * v] += 0.4 * Weld;
        var mesh = StlMesh.FromFacets(c, i, Weld);
        Assert.Equal(8, mesh.VertexCount);
        Assert.True(mesh.IsClosed);
    }

    [Fact]
    public void A_gap_wider_than_the_weld_tolerance_stays_open()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        for (var v = 20; v < 24; v++) c[3 * v] += 3 * Weld;
        var mesh = StlMesh.FromFacets(c, i, Weld);
        Assert.True(mesh.OpenEdges > 0);
        Assert.False(mesh.IsClosed);
    }

    [Fact]
    public void Triangles_that_collapse_when_welding_are_dropped()
    {
        var (c, i) = StlTestMeshes.Cube(1);
        var sliver = c.Concat(new double[] { 0, 0, 0, 1e-7, 0, 0, 0, 1, 0 }).ToArray();
        var n = c.Length / 3;
        var mesh = StlMesh.FromFacets(sliver, i.Concat(new[] { n + 1, n + 2, n + 3 }).ToArray(), Weld);
        Assert.Equal(1, mesh.DegenerateDropped);
        Assert.Equal(12, mesh.TriangleCount);
        Assert.True(mesh.IsClosed);
    }

    [Fact]
    public void A_body_with_a_void_encloses_the_outer_volume_minus_the_void()
    {
        var (outer, oi) = StlTestMeshes.Cube(4);
        var (inner, ii) = StlTestMeshes.Cube(2, at: new double[] { 1, 1, 1 }, inward: true);
        var shift = outer.Length / 3;
        var mesh = StlMesh.FromFacets(outer.Concat(inner).ToArray(), oi.Concat(ii.Select(k => k + shift)).ToArray(), Weld);
        Assert.True(mesh.IsClosed);
        Assert.False(mesh.Flipped);
        Assert.Equal(64 - 8, mesh.Volume, 9);
        Assert.Equal(16, mesh.VertexCount);
    }

    [Fact]
    public void A_sphere_tessellation_is_closed_and_slightly_smaller_than_the_sphere()
    {
        var (c, i, gap) = StlTestMeshes.Sphere(5, 24, 48);
        var mesh = StlMesh.FromFacets(c, i, Weld);
        var exact = 4.0 / 3 * Math.PI * 125;
        Assert.True(mesh.IsClosed);
        Assert.InRange(mesh.Volume, exact - mesh.Area * gap, exact);
    }

    [Theory]
    [InlineData(new[] { 1, 2, 9 }, 8)]      // 1-based, 9 does not exist
    [InlineData(new[] { 0, 1, 8 }, 8)]      // 0-based, 8 does not exist
    [InlineData(new[] { -1, 1, 2 }, 8)]
    public void Indices_that_name_no_vertex_are_refused(int[] indices, int vertices)
    {
        Assert.Throws<ArgumentException>(() => StlMesh.FromFacets(new double[3 * vertices], indices, Weld));
    }

    [Fact]
    public void Malformed_facet_arrays_are_refused()
    {
        Assert.Throws<ArgumentException>(() => StlMesh.FromFacets(new double[4], new[] { 1, 1, 1 }, Weld));
        Assert.Throws<ArgumentException>(() => StlMesh.FromFacets(new double[9], new[] { 1, 2 }, Weld));
        Assert.Throws<ArgumentException>(() => StlMesh.FromFacets(new double[9], new[] { 1, 2, 3 }, double.NaN));
    }

    [Fact]
    public void An_empty_facet_list_is_an_empty_mesh_that_is_not_closed()
    {
        var mesh = StlMesh.FromFacets(Array.Empty<double>(), Array.Empty<int>(), Weld);
        Assert.Equal(0, mesh.TriangleCount);
        Assert.False(mesh.IsClosed);
    }
}
