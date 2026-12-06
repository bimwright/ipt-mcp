using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json.Linq;
#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using Inventor;
#endif

namespace Bimwright.Ipt.Shared.Handlers.Parameters;

internal static class ParameterValueDto
{
    public const string UnitKindLength = "length";
    public const string UnitKindAngle = "angle";
    public const string UnitKindArea = "area";
    public const string UnitKindVolume = "volume";
    public const string UnitKindUnitless = "unitless";
    public const string UnitKindOtherPhysical = "other_physical";

    private static readonly HashSet<string> UnitlessUnits = new HashSet<string>(StringComparer.Ordinal)
    {
        "ul",
        "unitless",
        "none",
    };

    private static readonly HashSet<string> PureLengthUnits = new HashSet<string>(StringComparer.Ordinal)
    {
        "mm", "millimeter", "millimeters", "millimetre", "millimetres",
        "cm", "centimeter", "centimeters", "centimetre", "centimetres",
        "m", "meter", "meters", "metre", "metres",
        "micron", "microns", "um", "\u00B5m", "\u03BCm",
        "in", "inch", "inches",
        "ft", "foot", "feet",
        "yd", "yard", "yards",
        "mile", "miles",
        "nautical mile", "nautical miles",
        "mil", "mils", "thou",
        "km", "kilometer", "kilometers", "kilometre", "kilometres",
    };

    private static readonly HashSet<string> PureAngleUnits = new HashSet<string>(StringComparer.Ordinal)
    {
        "deg", "degree", "degrees", "\u00B0",
        "rad", "radian", "radians",
        "grad", "gradian", "gradians", "gon",
    };

    private static readonly HashSet<string> NamedAreaUnits = new HashSet<string>(StringComparer.Ordinal)
    {
        "acre", "acres",
        "circular mil", "circular mils",
        "hectare", "hectares", "ha",
    };

    private static readonly HashSet<string> NamedVolumeUnits = new HashSet<string>(StringComparer.Ordinal)
    {
        "l", "liter", "liters", "litre", "litres",
        "ml", "milliliter", "milliliters", "millilitre", "millilitres",
        "gal", "gallon", "gallons",
        "qt", "quart", "quarts",
        "pt", "pint", "pints",
        "cup", "cups",
        "fl oz", "ounce", "fluid ounce", "fluid ounces",
    };

#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
    public static JObject From(Parameter prm, bool includeKind = true)
    {
        return FromCore(
            prm.Name,
            prm.Expression,
            prm.get_Units(),
            includeKind ? prm.ParameterType.ToString() : null,
            () => prm.Value);
    }

    public static JObject From(UserParameter prm, bool includeKind = true)
    {
        return FromCore(
            prm.Name,
            prm.Expression,
            prm.get_Units(),
            includeKind ? prm.ParameterType.ToString() : null,
            () => prm.Value);
    }

    private static JObject FromCore(string name, string expression, string unit, string? kind, Func<object?> value)
    {
        object? raw = null;
        try { raw = value(); } catch { }
        return FromValues(name, expression, unit, kind, raw);
    }
#endif

    public static JObject FromValues(string name, string expression, string? unit, string? kind, object? rawValue)
    {
        var unitKind = ClassifyUnit(unit);
        var o = new JObject
        {
            ["name"] = name,
            ["expression"] = expression,
            ["unit"] = unit,
            ["unit_kind"] = unitKind,
        };
        if (!string.IsNullOrEmpty(kind))
            o["kind"] = kind;

        if (rawValue is not double d)
        {
            o["evaluated"] = JValue.CreateNull();
            return o;
        }

        AddConvertedValue(o, d, unitKind);
        return o;
    }

    public static string ClassifyUnit(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
            return UnitKindUnitless;

        var u = Normalize(unit!);
        if (u.Length == 0 || UnitlessUnits.Contains(u))
            return UnitKindUnitless;

        // Compound quotients (e.g. N/mm^2, g/cm^3, m/s^2, deg/s) are never pure length/angle/area/volume.
        if (u.IndexOf('/') >= 0)
            return UnitKindOtherPhysical;

        if (PureLengthUnits.Contains(u))
            return UnitKindLength;

        if (PureAngleUnits.Contains(u))
            return UnitKindAngle;

        if (IsArea(u))
            return UnitKindArea;

        if (IsVolume(u))
            return UnitKindVolume;

        return UnitKindOtherPhysical;
    }

    private static void AddConvertedValue(JObject o, double internalValue, string unitKind)
    {
        switch (unitKind)
        {
            case UnitKindLength:
                o["value_mm"] = UnitConvert.CmToMm(internalValue);
                return;
            case UnitKindAngle:
                o["value_deg"] = UnitConvert.RadToDeg(internalValue);
                return;
            case UnitKindArea:
                o["value_mm2"] = UnitConvert.Cm2ToMm2(internalValue);
                return;
            case UnitKindVolume:
                o["value_mm3"] = UnitConvert.Cm3ToMm3(internalValue);
                return;
            case UnitKindUnitless:
                o["value_unitless"] = internalValue;
                return;
            default:
                o["value_database"] = internalValue;
                return;
        }
    }

    private static bool IsArea(string u)
    {
        if (NamedAreaUnits.Contains(u)) return true;
        if (u.EndsWith("^2", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(0, u.Length - 2).TrimEnd());
        if (u.EndsWith("**2", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(0, u.Length - 3).TrimEnd());
        if (u.EndsWith("\u00B2", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(0, u.Length - 1).TrimEnd());
        if (u.StartsWith("sq ", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(3));
        if (u.StartsWith("sq.", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(3).TrimStart());
        if (u.StartsWith("square ", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(7));
        return false;
    }

    private static bool IsVolume(string u)
    {
        if (NamedVolumeUnits.Contains(u)) return true;
        if (u.EndsWith("^3", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(0, u.Length - 2).TrimEnd());
        if (u.EndsWith("**3", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(0, u.Length - 3).TrimEnd());
        if (u.EndsWith("\u00B3", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(0, u.Length - 1).TrimEnd());
        if (u.StartsWith("cu ", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(3));
        if (u.StartsWith("cu.", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(3).TrimStart());
        if (u.StartsWith("cubic ", StringComparison.Ordinal))
            return PureLengthUnits.Contains(u.Substring(6));
        return false;
    }

    private static string Normalize(string unit)
    {
        var trimmed = unit.Trim();
        if (trimmed.Length == 0) return "";
        var sb = new StringBuilder(trimmed.Length);
        var inSpace = false;
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (char.IsWhiteSpace(c))
            {
                if (!inSpace)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                sb.Append(char.ToLowerInvariant(c));
                inSpace = false;
            }
        }
        return sb.ToString();
    }
}
