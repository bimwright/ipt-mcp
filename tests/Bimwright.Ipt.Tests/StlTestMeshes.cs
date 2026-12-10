namespace Bimwright.Ipt.Tests;

/// <summary>Synthetic facet lists shaped like Inventor's SurfaceBody.CalculateFacets output.</summary>
internal static class StlTestMeshes
{
    /// <summary>A cube of side <paramref name="s"/> from <paramref name="at"/>, as Inventor facets it: each face
    /// carries its own four vertices (so shared edges are duplicated), two outward triangles per face.</summary>
    public static (double[] Coordinates, int[] Indices) Cube(double s, double[]? at = null, bool oneBased = true, bool inward = false)
    {
        var o = at ?? new double[3];
        double[][][] faces =
        {
            new[] { P(0, 0, 0), P(0, s, 0), P(s, s, 0), P(s, 0, 0) },   // -Z
            new[] { P(0, 0, s), P(s, 0, s), P(s, s, s), P(0, s, s) },   // +Z
            new[] { P(0, 0, 0), P(s, 0, 0), P(s, 0, s), P(0, 0, s) },   // -Y
            new[] { P(0, s, 0), P(0, s, s), P(s, s, s), P(s, s, 0) },   // +Y
            new[] { P(0, 0, 0), P(0, 0, s), P(0, s, s), P(0, s, 0) },   // -X
            new[] { P(s, 0, 0), P(s, s, 0), P(s, s, s), P(s, 0, s) },   // +X
        };
        var coordinates = new List<double>();
        var indices = new List<int>();
        var origin = oneBased ? 1 : 0;
        foreach (var face in faces)
        {
            var first = coordinates.Count / 3;
            foreach (var p in face) coordinates.AddRange(new[] { p[0] + o[0], p[1] + o[1], p[2] + o[2] });
            foreach (var t in new[] { new[] { 0, 1, 2 }, new[] { 0, 2, 3 } })
            {
                var tri = inward ? new[] { t[0], t[2], t[1] } : t;
                foreach (var k in tri) indices.Add(first + k + origin);
            }
        }
        return (coordinates.ToArray(), indices.ToArray());

        static double[] P(double x, double y, double z) => new[] { x, y, z };
    }

    /// <summary>A UV sphere of radius <paramref name="r"/> with its vertices on the sphere, wound outward, 1-based,
    /// and the largest gap between a facet and the sphere.</summary>
    public static (double[] Coordinates, int[] Indices, double MaxGap) Sphere(double r, int rings, int segments)
    {
        var points = new List<double[]> { new[] { 0.0, 0, r } };
        for (var i = 1; i < rings; i++)
        {
            var phi = Math.PI * i / rings;
            for (var j = 0; j < segments; j++)
            {
                var theta = 2 * Math.PI * j / segments;
                points.Add(new[] { r * Math.Sin(phi) * Math.Cos(theta), r * Math.Sin(phi) * Math.Sin(theta), r * Math.Cos(phi) });
            }
        }
        points.Add(new[] { 0.0, 0, -r });
        var bottom = points.Count - 1;
        int Ring(int i, int j) => 1 + (i - 1) * segments + ((j % segments) + segments) % segments;

        var triangles = new List<int[]>();
        for (var j = 0; j < segments; j++)
        {
            triangles.Add(new[] { 0, Ring(1, j), Ring(1, j + 1) });
            triangles.Add(new[] { bottom, Ring(rings - 1, j + 1), Ring(rings - 1, j) });
            for (var i = 1; i < rings - 1; i++)
            {
                triangles.Add(new[] { Ring(i, j), Ring(i + 1, j), Ring(i + 1, j + 1) });
                triangles.Add(new[] { Ring(i, j), Ring(i + 1, j + 1), Ring(i, j + 1) });
            }
        }

        var indices = new List<int>();
        var maxGap = 0.0;
        foreach (var t in triangles)
        {
            double[] a = points[t[0]], b = points[t[1]], c = points[t[2]];
            var n = Cross(Sub(b, a), Sub(c, a));
            var length = Math.Sqrt(Dot(n, n));
            var tri = Dot(n, a) >= 0 ? t : new[] { t[0], t[2], t[1] };   // outward for a convex body
            maxGap = Math.Max(maxGap, r - Math.Abs(Dot(n, a)) / length);
            foreach (var k in tri) indices.Add(k + 1);
        }
        return (points.SelectMany(p => p).ToArray(), indices.ToArray(), maxGap);

        static double[] Sub(double[] p, double[] q) => new[] { p[0] - q[0], p[1] - q[1], p[2] - q[2] };
        static double[] Cross(double[] u, double[] w) => new[] { u[1] * w[2] - u[2] * w[1], u[2] * w[0] - u[0] * w[2], u[0] * w[1] - u[1] * w[0] };
        static double Dot(double[] u, double[] w) => u[0] * w[0] + u[1] * w[1] + u[2] * w[2];
    }
}
