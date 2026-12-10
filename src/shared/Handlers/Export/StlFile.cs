using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Bimwright.Ipt.Shared.Handlers.Export;

/// <summary>
/// Writes and reads STL. ASCII files carry one named <c>solid</c> per body (several in a combined file, the form
/// OpenFOAM's snappyHexMesh reads as regions); a binary file holds one solid and keeps the name in its header.
/// Facet normals are computed from the winding. Host-free.
/// </summary>
public static class StlFile
{
    /// <summary>A solid as read back: its name and nine coordinates per triangle.</summary>
    public sealed class Solid
    {
        public Solid(string name, List<double> soup)
        {
            Name = name;
            Soup = soup;
        }

        public string Name { get; }
        public List<double> Soup { get; }
        public int TriangleCount => Soup.Count / 9;
    }

    /// <summary>Writes one ASCII <c>solid</c> block, coordinates multiplied by <paramref name="scale"/>.</summary>
    public static void WriteAsciiSolid(TextWriter writer, string name, StlMesh mesh, double scale)
    {
        writer.Write("solid ");
        writer.Write(name);
        writer.Write('\n');
        var v = mesh.Vertices;
        var t = mesh.Triangles;
        var n = new double[3];
        for (var i = 0; i < t.Length; i += 3)
        {
            Normal(v, t[i], t[i + 1], t[i + 2], n);
            writer.Write("  facet normal ");
            WriteTriple(writer, n[0], n[1], n[2]);
            writer.Write("\n    outer loop\n");
            for (var k = 0; k < 3; k++)
            {
                var p = 3 * t[i + k];
                writer.Write("      vertex ");
                WriteTriple(writer, v[p] * scale, v[p + 1] * scale, v[p + 2] * scale);
                writer.Write('\n');
            }
            writer.Write("    endloop\n  endfacet\n");
        }
        writer.Write("endsolid ");
        writer.Write(name);
        writer.Write('\n');
    }

    /// <summary>Writes a binary STL of one solid. The 80-byte header names it but never starts with "solid",
    /// which readers take for an ASCII file.</summary>
    public static void WriteBinary(Stream stream, string name, StlMesh mesh, double scale)
    {
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        var header = new byte[80];
        var text = Encoding.ASCII.GetBytes("bimwright ipt-mcp " + name);
        Array.Copy(text, header, Math.Min(text.Length, header.Length));
        writer.Write(header);
        writer.Write((uint)mesh.TriangleCount);
        var v = mesh.Vertices;
        var t = mesh.Triangles;
        var n = new double[3];
        for (var i = 0; i < t.Length; i += 3)
        {
            Normal(v, t[i], t[i + 1], t[i + 2], n);
            writer.Write((float)n[0]);
            writer.Write((float)n[1]);
            writer.Write((float)n[2]);
            for (var k = 0; k < 3; k++)
            {
                var p = 3 * t[i + k];
                writer.Write((float)(v[p] * scale));
                writer.Write((float)(v[p + 1] * scale));
                writer.Write((float)(v[p + 2] * scale));
            }
            writer.Write((ushort)0);
        }
    }

    /// <summary>Reads every solid of an ASCII or binary STL file.</summary>
    public static List<Solid> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (IsBinary(bytes)) return new List<Solid> { ReadBinary(bytes) };
        return ReadAscii(Encoding.ASCII.GetString(bytes));
    }

    /// <summary>Binary when the size matches the triangle count in the header (an ASCII file may start with
    /// "solid" yet be binary, so the size decides).</summary>
    internal static bool IsBinary(byte[] bytes)
    {
        if (bytes.Length < 84) return false;
        var count = BitConverter.ToUInt32(bytes, 80);
        return bytes.Length == 84 + 50L * count;
    }

    private static Solid ReadBinary(byte[] bytes)
    {
        var header = Encoding.ASCII.GetString(bytes, 0, 80).TrimEnd('\0', ' ');
        const string prefix = "bimwright ipt-mcp ";
        var name = header.StartsWith(prefix, StringComparison.Ordinal) ? header.Substring(prefix.Length) : header;
        var count = (int)BitConverter.ToUInt32(bytes, 80);
        var soup = new List<double>(count * 9);
        for (var i = 0; i < count; i++)
        {
            var at = 84 + 50 * i + 12;           // skip the normal
            for (var k = 0; k < 9; k++) soup.Add(BitConverter.ToSingle(bytes, at + 4 * k));
        }
        return new Solid(name, soup);
    }

    private static List<Solid> ReadAscii(string text)
    {
        var solids = new List<Solid>();
        Solid? current = null;
        var lineNumber = 0;
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            lineNumber++;
            var s = line.Trim();
            if (s.Length == 0) continue;
            if (s.StartsWith("solid", StringComparison.Ordinal) && (s.Length == 5 || s[5] == ' '))
            {
                if (current != null) throw new InvalidDataException($"line {lineNumber}: solid inside solid '{current.Name}'");
                current = new Solid(s.Length > 5 ? s.Substring(6).Trim() : "", new List<double>());
            }
            else if (s.StartsWith("endsolid", StringComparison.Ordinal))
            {
                if (current == null) throw new InvalidDataException($"line {lineNumber}: endsolid without solid");
                if (current.Soup.Count % 9 != 0) throw new InvalidDataException($"line {lineNumber}: a facet of '{current.Name}' does not have three vertices");
                solids.Add(current);
                current = null;
            }
            else if (s.StartsWith("vertex", StringComparison.Ordinal))
            {
                if (current == null) throw new InvalidDataException($"line {lineNumber}: vertex outside a solid");
                var parts = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 4) throw new InvalidDataException($"line {lineNumber}: a vertex needs three coordinates");
                for (var k = 1; k <= 3; k++)
                {
                    if (!double.TryParse(parts[k], NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                        || double.IsNaN(value) || double.IsInfinity(value))
                        throw new InvalidDataException($"line {lineNumber}: '{parts[k]}' is not a number");
                    current.Soup.Add(value);
                }
            }
            else if (!(s.StartsWith("facet", StringComparison.Ordinal) || s.StartsWith("endfacet", StringComparison.Ordinal)
                       || s == "outer loop" || s == "endloop"))
                throw new InvalidDataException($"line {lineNumber}: unexpected '{(s.Length > 40 ? s.Substring(0, 40) : s)}'");
        }
        if (current != null) throw new InvalidDataException($"solid '{current.Name}' has no endsolid");
        return solids;
    }

    private static void Normal(double[] v, int a, int b, int c, double[] n)
    {
        double ux = v[3 * b] - v[3 * a], uy = v[3 * b + 1] - v[3 * a + 1], uz = v[3 * b + 2] - v[3 * a + 2];
        double wx = v[3 * c] - v[3 * a], wy = v[3 * c + 1] - v[3 * a + 1], wz = v[3 * c + 2] - v[3 * a + 2];
        double nx = uy * wz - uz * wy, ny = uz * wx - ux * wz, nz = ux * wy - uy * wx;
        var length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (length > 0) { n[0] = nx / length; n[1] = ny / length; n[2] = nz / length; }
        else { n[0] = 0; n[1] = 0; n[2] = 0; }
    }

    private static void WriteTriple(TextWriter writer, double x, double y, double z)
    {
        writer.Write(Format(x));
        writer.Write(' ');
        writer.Write(Format(y));
        writer.Write(' ');
        writer.Write(Format(z));
    }

    /// <summary>Nine significant digits (more than a binary STL's float keeps); "-0" written as "0".</summary>
    private static string Format(double value) =>
        value == 0 ? "0" : value.ToString("G9", CultureInfo.InvariantCulture);
}
