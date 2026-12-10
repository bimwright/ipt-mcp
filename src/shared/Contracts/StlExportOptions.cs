using System;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Contracts;

/// <summary>
/// <c>export_bodies_stl</c> options and solid names, validated the same way by the MCP server and the add-in.
/// Host-free. The file holds lengths in <see cref="Units"/> (OpenFOAM reads metres); every other length on the
/// tool stays in mm.
/// </summary>
public sealed class StlExportOptions
{
    public const double DefaultToleranceMm = 0.1;
    public const double MinToleranceMm = 0.001;
    public const double MaxToleranceMm = 10;
    public const string DefaultFileName = "bodies.stl";
    public const int MaxNameLength = 100;

    public string Layout { get; private set; } = "combined";
    public string Format { get; private set; } = "ascii";
    public string Units { get; private set; } = "m";
    public string FileName { get; private set; } = DefaultFileName;
    public double ToleranceMm { get; private set; } = DefaultToleranceMm;

    public bool Combined => Layout == "combined";
    public bool Ascii => Format == "ascii";

    /// <summary>Scale from Inventor's internal centimetres to the file's units.</summary>
    public double ScaleFromCm => Units == "m" ? 0.01 : 10.0;

    /// <summary>Reads <c>layout</c>, <c>format</c>, <c>units</c>, <c>file_name</c> and <c>tolerance_mm</c>;
    /// returns null with <paramref name="error"/> set when one is not valid.</summary>
    public static StlExportOptions? Parse(JObject p, out string? error)
    {
        var o = new StlExportOptions();
        error = null;
        if (!TryChoice(p, "layout", new[] { "combined", "per_body" }, o.Layout, out var layout, ref error)
            || !TryChoice(p, "format", new[] { "ascii", "binary" }, o.Format, out var format, ref error)
            || !TryChoice(p, "units", new[] { "m", "mm" }, o.Units, out var units, ref error))
            return null;
        o.Layout = layout;
        o.Format = format;
        o.Units = units;

        if (o.Combined && !o.Ascii)
        {
            error = "layout=combined needs format=ascii: a binary STL holds one unnamed solid. Use layout=per_body for binary files.";
            return null;
        }

        var fileToken = p["file_name"];
        if (fileToken != null && fileToken.Type != JTokenType.Null)
        {
            if (!o.Combined)
            {
                error = "file_name applies to layout=combined only; per_body files are named <solid>.stl";
                return null;
            }
            var name = fileToken.Type == JTokenType.String ? (string)fileToken! : "";
            if (!IsSafeFileName(name) || !name.EndsWith(".stl", StringComparison.OrdinalIgnoreCase))
            {
                error = $"file_name '{name}' must be a plain file name ending in .stl (no folders)";
                return null;
            }
            o.FileName = name;
        }

        var tolToken = p["tolerance_mm"];
        if (tolToken != null && tolToken.Type != JTokenType.Null)
        {
            if (tolToken.Type != JTokenType.Float && tolToken.Type != JTokenType.Integer)
            {
                error = "tolerance_mm must be a number";
                return null;
            }
            var tol = (double)tolToken;
            if (double.IsNaN(tol) || tol < MinToleranceMm || tol > MaxToleranceMm)
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "tolerance_mm must be between {0} and {1} mm (the largest gap allowed between a facet and the surface)",
                    MinToleranceMm, MaxToleranceMm);
                return null;
            }
            o.ToleranceMm = tol;
        }
        return o;
    }

    /// <summary>Checks the optional <c>names</c> object of an item: body reference → solid name.</summary>
    public static string? ValidateNames(JToken? names, string where)
    {
        if (names == null || names.Type == JTokenType.Null) return null;
        if (names is not JObject map)
            return $"{where}.names must be an object mapping a body (index, body:N or name) to a solid name";
        foreach (var pair in map.Properties())
        {
            if (pair.Value.Type != JTokenType.String)
                return $"{where}.names['{pair.Name}'] must be a string";
            if (ValidateSolidName((string)pair.Value!) is { } error)
                return $"{where}.names['{pair.Name}']: {error}";
        }
        return null;
    }

    /// <summary>A solid name is used as the STL solid name (OpenFOAM patch name) and, per body, as the file
    /// name: letters, digits, '_', '-' and '.', starting with a letter, digit or '_'.</summary>
    public static string? ValidateSolidName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "solid name is empty";
        if (name.Length > MaxNameLength) return $"solid name '{name}' is longer than {MaxNameLength} characters";
        if (!(IsAsciiLetterOrDigit(name[0]) || name[0] == '_'))
            return $"solid name '{name}' must start with a letter, digit or '_'";
        foreach (var c in name)
            if (!IsNameChar(c))
                return $"solid name '{name}' may use only letters, digits, '_', '-' and '.'";
        if (name.EndsWith(".", StringComparison.Ordinal) || ExportPathPolicy.IsDosReservedName(name))
            return $"solid name '{name}' is not a usable file name";
        return null;
    }

    /// <summary>Default solid name <c>&lt;key&gt;_&lt;body name&gt;</c>: accents dropped, other characters
    /// outside the allowed set become '_'.</summary>
    public static string DefaultSolidName(string key, string bodyName)
    {
        var name = Sanitize(key + "_" + bodyName);
        if (name.Length == 0 || ValidateSolidName(name) != null) name = "_" + name;
        if (name.Length > MaxNameLength) name = name.Substring(0, MaxNameLength).TrimEnd('_', '.', '-');
        return name;
    }

    internal static string Sanitize(string raw)
    {
        var decomposed = (raw ?? "").Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            var c = ch == 'đ' ? 'd' : ch == 'Đ' ? 'D' : ch;
            var mapped = IsNameChar(c) ? c : '_';
            if (mapped == '_' && sb.Length > 0 && sb[sb.Length - 1] == '_') continue;
            sb.Append(mapped);
        }
        return sb.ToString().Trim('_', '.', '-');
    }

    private static bool IsSafeFileName(string name) =>
        name.Length > 0
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOf('/') < 0 && name.IndexOf('\\') < 0
        && !name.StartsWith(" ", StringComparison.Ordinal)
        && !name.EndsWith(" ", StringComparison.Ordinal)
        && !name.EndsWith(".", StringComparison.Ordinal)
        && !ExportPathPolicy.IsDosReservedName(Path.GetFileNameWithoutExtension(name));

    private static bool IsAsciiLetterOrDigit(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');

    private static bool IsNameChar(char c) => IsAsciiLetterOrDigit(c) || c == '_' || c == '-' || c == '.';

    private static bool TryChoice(JObject p, string key, string[] allowed, string fallback, out string value, ref string? error)
    {
        value = fallback;
        var token = p[key];
        if (token == null || token.Type == JTokenType.Null) return true;
        var text = token.Type == JTokenType.String ? ((string)token!).Trim().ToLowerInvariant() : "";
        if (Array.IndexOf(allowed, text) < 0)
        {
            error = $"{key} must be {string.Join(" or ", allowed)}";
            return false;
        }
        value = text;
        return true;
    }
}
