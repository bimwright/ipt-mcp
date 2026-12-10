using System;
using System.Collections.Generic;

namespace Bimwright.Ipt.Shared.Handlers.Export;

/// <summary>
/// A triangle mesh for STL export: the facets of one body with coincident vertices merged, index-degenerate
/// triangles dropped and the triangles turned outward, plus the checks a CFD mesher needs (every edge shared by
/// exactly two triangles, consistent winding, positive enclosed volume). Host-free; lengths are in whatever
/// unit the coordinates use.
/// </summary>
public sealed class StlMesh
{
    private StlMesh(double[] vertices, int[] triangles)
    {
        Vertices = vertices;
        Triangles = triangles;
    }

    /// <summary>x, y, z per vertex.</summary>
    public double[] Vertices { get; }

    /// <summary>Three 0-based vertex indices per triangle, counter-clockwise seen from outside.</summary>
    public int[] Triangles { get; private set; }

    public int TriangleCount => Triangles.Length / 3;
    public int VertexCount => Vertices.Length / 3;
    public int DegenerateDropped { get; private set; }
    public bool Flipped { get; private set; }
    public int OpenEdges { get; private set; }
    public int NonManifoldEdges { get; private set; }
    public int InconsistentEdges { get; private set; }
    public double Volume { get; private set; }
    public double Area { get; private set; }
    public double[] Box { get; private set; } = new double[6];

    /// <summary>Closed, manifold, consistently wound and enclosing a positive volume.</summary>
    public bool IsClosed => TriangleCount > 0 && OpenEdges == 0 && NonManifoldEdges == 0 && InconsistentEdges == 0 && Volume > 0;

    /// <summary>
    /// Builds the mesh from Inventor's <c>SurfaceBody.CalculateFacets</c> output: <paramref name="coordinates"/>
    /// (x, y, z per vertex) and <paramref name="indices"/> (three per facet, 1-based in Inventor; a 0-based list is
    /// recognised by its 0). Vertices closer than <paramref name="weldTolerance"/> are merged, so faces that each
    /// carry their own copy of a shared edge's points close up.
    /// </summary>
    public static StlMesh FromFacets(double[] coordinates, int[] indices, double weldTolerance)
    {
        if (coordinates == null || coordinates.Length % 3 != 0)
            throw new ArgumentException("vertex coordinates must hold x, y, z per vertex");
        if (indices == null || indices.Length % 3 != 0)
            throw new ArgumentException("vertex indices must hold three per facet");
        if (!(weldTolerance >= 0))
            throw new ArgumentException("weld tolerance must be zero or more");

        var count = coordinates.Length / 3;
        var origin = IndexBase(indices, count);
        var welder = new Welder(weldTolerance);
        var map = new int[count];
        for (var i = 0; i < count; i++)
            map[i] = welder.Add(coordinates[3 * i], coordinates[3 * i + 1], coordinates[3 * i + 2]);

        var triangles = new List<int>(indices.Length);
        var dropped = 0;
        for (var t = 0; t < indices.Length; t += 3)
        {
            var a = map[indices[t] - origin];
            var b = map[indices[t + 1] - origin];
            var c = map[indices[t + 2] - origin];
            if (a == b || b == c || a == c) { dropped++; continue; }
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }

        var mesh = new StlMesh(welder.Coordinates(), triangles.ToArray()) { DegenerateDropped = dropped };
        mesh.Measure();
        if (mesh.Volume < 0)
        {
            mesh.Flip();
            mesh.Flipped = true;
            mesh.Measure();
        }
        return mesh;
    }

    /// <summary>Builds the mesh from a triangle soup (nine coordinates per triangle, as an STL file holds them),
    /// without turning it outward, so a read-back shows the file exactly as written.</summary>
    public static StlMesh FromSoup(IReadOnlyList<double> soup, double weldTolerance)
    {
        if (soup.Count % 9 != 0) throw new ArgumentException("a triangle soup holds nine coordinates per triangle");
        var welder = new Welder(weldTolerance);
        var triangles = new List<int>(soup.Count / 3);
        var dropped = 0;
        for (var t = 0; t < soup.Count; t += 9)
        {
            var a = welder.Add(soup[t], soup[t + 1], soup[t + 2]);
            var b = welder.Add(soup[t + 3], soup[t + 4], soup[t + 5]);
            var c = welder.Add(soup[t + 6], soup[t + 7], soup[t + 8]);
            if (a == b || b == c || a == c) { dropped++; continue; }
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
        var mesh = new StlMesh(welder.Coordinates(), triangles.ToArray()) { DegenerateDropped = dropped };
        mesh.Measure();
        return mesh;
    }

    /// <summary>Inventor's facet indices are 1-based; a list holding 0 is 0-based. Every index must then name a vertex.</summary>
    internal static int IndexBase(int[] indices, int vertexCount)
    {
        if (indices.Length == 0) return 1;
        int min = int.MaxValue, max = int.MinValue;
        foreach (var i in indices) { if (i < min) min = i; if (i > max) max = i; }
        var origin = min == 0 ? 0 : 1;
        if (min < 0 || max - origin >= vertexCount)
            throw new ArgumentException($"facet indices {min}..{max} do not fit {vertexCount} vertices");
        return origin;
    }

    private void Flip()
    {
        var t = (int[])Triangles.Clone();
        for (var i = 0; i < t.Length; i += 3) { var b = t[i + 1]; t[i + 1] = t[i + 2]; t[i + 2] = b; }
        Triangles = t;
    }

    private void Measure()
    {
        double volume = 0, area = 0;
        var box = new[] { double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue };
        var edges = new Dictionary<long, int[]>(Triangles.Length);
        var v = Vertices;
        for (var t = 0; t < Triangles.Length; t += 3)
        {
            int a = Triangles[t], b = Triangles[t + 1], c = Triangles[t + 2];
            double ax = v[3 * a], ay = v[3 * a + 1], az = v[3 * a + 2];
            double bx = v[3 * b], by = v[3 * b + 1], bz = v[3 * b + 2];
            double cx = v[3 * c], cy = v[3 * c + 1], cz = v[3 * c + 2];
            // signed volume of the tetrahedron (origin, a, b, c) and the triangle's area
            volume += (ax * (by * cz - bz * cy) - ay * (bx * cz - bz * cx) + az * (bx * cy - by * cx)) / 6.0;
            double ux = bx - ax, uy = by - ay, uz = bz - az, wx = cx - ax, wy = cy - ay, wz = cz - az;
            double nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
            area += Math.Sqrt(nx * nx + ny * ny + nz * nz) / 2.0;
            Extend(box, v, a);
            Extend(box, v, b);
            Extend(box, v, c);
            Count(edges, a, b);
            Count(edges, b, c);
            Count(edges, c, a);
        }

        int open = 0, nonManifold = 0, inconsistent = 0;
        foreach (var use in edges.Values)
        {
            var total = use[0] + use[1];
            if (total == 1) open++;
            else if (total > 2) nonManifold++;
            else if (use[0] != 1) inconsistent++;   // both triangles run the edge the same way
        }
        Volume = volume;
        Area = area;
        Box = Triangles.Length == 0 ? new double[6] : box;
        OpenEdges = open;
        NonManifoldEdges = nonManifold;
        InconsistentEdges = inconsistent;
    }

    private static void Extend(double[] box, double[] v, int i)
    {
        for (var k = 0; k < 3; k++)
        {
            box[k] = Math.Min(box[k], v[3 * i + k]);
            box[k + 3] = Math.Max(box[k + 3], v[3 * i + k]);
        }
    }

    /// <summary>Counts an edge's uses per direction: [0] low→high, [1] high→low.</summary>
    private static void Count(Dictionary<long, int[]> edges, int from, int to)
    {
        var low = Math.Min(from, to);
        var high = Math.Max(from, to);
        var key = ((long)low << 32) | (uint)high;
        if (!edges.TryGetValue(key, out var use)) edges[key] = use = new int[2];
        use[from < to ? 0 : 1]++;
    }

    /// <summary>Merges points within a tolerance through a uniform grid (a point is compared with the 27 cells around it).</summary>
    private sealed class Welder
    {
        private readonly double _tolerance;
        private readonly double _cell;
        private readonly Dictionary<(long, long, long), List<int>> _grid = new();
        private readonly List<double> _points = new();

        public Welder(double tolerance)
        {
            _tolerance = tolerance;
            _cell = tolerance > 0 ? tolerance : 1;
        }

        public int Add(double x, double y, double z)
        {
            long ix = Cell(x), iy = Cell(y), iz = Cell(z);
            var range = _tolerance > 0 ? 1 : 0;
            var limit = _tolerance * _tolerance;
            for (var dx = -range; dx <= range; dx++)
                for (var dy = -range; dy <= range; dy++)
                    for (var dz = -range; dz <= range; dz++)
                    {
                        if (!_grid.TryGetValue((ix + dx, iy + dy, iz + dz), out var bucket)) continue;
                        foreach (var p in bucket)
                        {
                            double ex = _points[3 * p] - x, ey = _points[3 * p + 1] - y, ez = _points[3 * p + 2] - z;
                            if (ex * ex + ey * ey + ez * ez <= limit) return p;
                        }
                    }
            var index = _points.Count / 3;
            _points.Add(x);
            _points.Add(y);
            _points.Add(z);
            if (!_grid.TryGetValue((ix, iy, iz), out var cell)) _grid[(ix, iy, iz)] = cell = new List<int>(1);
            cell.Add(index);
            return index;
        }

        public double[] Coordinates() => _points.ToArray();

        private long Cell(double value) => (long)Math.Floor(value / _cell);
    }
}
