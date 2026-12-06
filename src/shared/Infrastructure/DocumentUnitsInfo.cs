using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Infrastructure;

/// <summary>
/// Host-free helpers for classifying and formatting Inventor document display units
/// (<c>UnitsOfMeasure</c>) reported by <c>health</c> and <c>get_document_state</c>.
/// </summary>
public static class DocumentUnitsInfo
{
    public const string SystemMetric = "Metric";
    public const string SystemImperial = "Imperial";

    /// <summary>
    /// Classifies an Inventor <c>UnitsTypeEnum</c> length enum name as <c>"Metric"</c>,
    /// <c>"Imperial"</c>, or <c>null</c> when unknown/unavailable.
    /// </summary>
    public static string? ClassifySystem(string? lengthUnitsEnumName)
    {
        if (string.IsNullOrWhiteSpace(lengthUnitsEnumName))
            return null;

        switch (lengthUnitsEnumName!.Trim())
        {
            case "kMillimeterLengthUnits":
            case "kCentimeterLengthUnits":
            case "kMeterLengthUnits":
            case "kMicronLengthUnits":
                return SystemMetric;

            case "kInchLengthUnits":
            case "kFootLengthUnits":
            case "kMilLengthUnits":
            case "kYardLengthUnits":
            case "kMileLengthUnits":
            case "kNauticalMileLengthUnits":
                return SystemImperial;

            default:
                return null;
        }
    }

    /// <summary>
    /// Maps an Inventor <c>UnitsTypeEnum</c> name to a short human-readable unit label,
    /// or <c>null</c> when unrecognized/unavailable.
    /// </summary>
    public static string? ShortLabel(string? unitsEnumName)
    {
        if (string.IsNullOrWhiteSpace(unitsEnumName))
            return null;

        switch (unitsEnumName!.Trim())
        {
            case "kMillimeterLengthUnits": return "mm";
            case "kCentimeterLengthUnits": return "cm";
            case "kMeterLengthUnits": return "m";
            case "kMicronLengthUnits": return "micron";
            case "kInchLengthUnits": return "in";
            case "kFootLengthUnits": return "ft";
            case "kMilLengthUnits": return "mil";
            case "kYardLengthUnits": return "yd";
            case "kMileLengthUnits": return "mile";
            case "kNauticalMileLengthUnits": return "nautical mile";

            case "kDegreeAngleUnits": return "deg";
            case "kRadianAngleUnits": return "rad";
            case "kGradAngleUnits": return "grad";

            case "kKilogramMassUnits": return "kg";
            case "kGramMassUnits": return "g";
            case "kLbMassMassUnits": return "lbmass";
            case "kOunceMassUnits": return "ozmass";
            case "kSlugMassUnits": return "slug";

            case "kSecondTimeUnits": return "s";
            case "kMinuteTimeUnits": return "min";
            case "kHourTimeUnits": return "hr";

            default: return null;
        }
    }

    /// <summary>
    /// Builds the structured <c>units</c> object attached to each document entry in
    /// <c>get_document_state</c>.
    /// </summary>
    public static JObject BuildUnitsBlock(
        string? lengthEnum,
        int? lengthPrecision,
        string? angleEnum,
        int? anglePrecision,
        string? massEnum,
        string? timeEnum)
    {
        var normLength = NormalizeEnumName(lengthEnum);
        var normAngle = NormalizeEnumName(angleEnum);
        var normMass = NormalizeEnumName(massEnum);
        var normTime = NormalizeEnumName(timeEnum);

        return new JObject
        {
            ["display_unit_system"] = NullOrString(ClassifySystem(normLength)),
            ["length"] = new JObject
            {
                ["enum_name"] = NullOrString(normLength),
                ["label"] = NullOrString(ShortLabel(normLength)),
                ["precision"] = NullOrInt(lengthPrecision),
            },
            ["angle"] = new JObject
            {
                ["enum_name"] = NullOrString(normAngle),
                ["label"] = NullOrString(ShortLabel(normAngle)),
                ["precision"] = NullOrInt(anglePrecision),
            },
            ["mass"] = new JObject
            {
                ["enum_name"] = NullOrString(normMass),
                ["label"] = NullOrString(ShortLabel(normMass)),
            },
            ["time"] = new JObject
            {
                ["enum_name"] = NullOrString(normTime),
                ["label"] = NullOrString(ShortLabel(normTime)),
            },
        };
    }

    private static JToken NullOrString(string? value)
        => value is null ? JValue.CreateNull() : new JValue(value);

    private static JToken NullOrInt(int? value)
        => value.HasValue ? new JValue(value.Value) : JValue.CreateNull();

    private static string? NormalizeEnumName(string? name)
        => string.IsNullOrWhiteSpace(name) ? null : name!.Trim();
}
