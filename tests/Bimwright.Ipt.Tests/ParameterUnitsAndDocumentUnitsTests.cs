using System;
using Bimwright.Ipt.Shared.Handlers.Parameters;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

public sealed class ParameterUnitsAndDocumentUnitsTests
{
    private static readonly string[] AllValueKeys =
    {
        "value_mm",
        "value_mm2",
        "value_mm3",
        "value_deg",
        "value_unitless",
        "value_database",
    };

    [Theory]
    [InlineData("mm")]
    [InlineData("millimeter")]
    [InlineData("millimeters")]
    [InlineData("millimetre")]
    [InlineData("millimetres")]
    [InlineData("cm")]
    [InlineData("centimeter")]
    [InlineData("centimeters")]
    [InlineData("centimetre")]
    [InlineData("centimetres")]
    [InlineData("m")]
    [InlineData("meter")]
    [InlineData("meters")]
    [InlineData("metre")]
    [InlineData("metres")]
    [InlineData("micron")]
    [InlineData("microns")]
    [InlineData("um")]
    [InlineData("\u00B5m")]
    [InlineData("\u03BCm")]
    [InlineData("in")]
    [InlineData("inch")]
    [InlineData("inches")]
    [InlineData("ft")]
    [InlineData("foot")]
    [InlineData("feet")]
    [InlineData("yd")]
    [InlineData("yard")]
    [InlineData("yards")]
    [InlineData("mile")]
    [InlineData("miles")]
    [InlineData("nautical mile")]
    [InlineData("nautical miles")]
    [InlineData("mil")]
    [InlineData("mils")]
    [InlineData("thou")]
    [InlineData("km")]
    [InlineData("kilometer")]
    [InlineData("kilometers")]
    [InlineData("kilometre")]
    [InlineData("kilometres")]
    [InlineData("  MM  ")]
    [InlineData("Nautical   Mile")]
    public void Pure_length_units_classify_as_length_and_convert_cm_to_mm(string unit)
    {
        Assert.Equal("length", ParameterValueDto.ClassifyUnit(unit));

        var dto = ParameterValueDto.FromValues("d0", "25 " + unit, unit, "kModelParameter", 2.5);
        Assert.Equal("d0", (string?)dto["name"]);
        Assert.Equal("length", (string?)dto["unit_kind"]);
        Assert.Equal("kModelParameter", (string?)dto["kind"]);
        Assert.Equal(25.0, dto.Value<double>("value_mm"), 10);
        AssertOnlyValueKey(dto, "value_mm");
    }

    [Theory]
    [InlineData("deg")]
    [InlineData("degree")]
    [InlineData("degrees")]
    [InlineData("\u00B0")]
    [InlineData("rad")]
    [InlineData("radian")]
    [InlineData("radians")]
    [InlineData("grad")]
    [InlineData("gradian")]
    [InlineData("gradians")]
    [InlineData("gon")]
    [InlineData("  DEG ")]
    public void Pure_angle_units_classify_as_angle_and_convert_rad_to_deg(string unit)
    {
        Assert.Equal("angle", ParameterValueDto.ClassifyUnit(unit));

        var dto = ParameterValueDto.FromValues("a0", "90 " + unit, unit, null, Math.PI / 2.0);
        Assert.Equal("angle", (string?)dto["unit_kind"]);
        Assert.Null(dto["kind"]);
        Assert.Equal(90.0, dto.Value<double>("value_deg"), 10);
        AssertOnlyValueKey(dto, "value_deg");
    }

    [Theory]
    [InlineData("mm^2")]
    [InlineData("cm^2")]
    [InlineData("m^2")]
    [InlineData("in^2")]
    [InlineData("ft^2")]
    [InlineData("yd^2")]
    [InlineData("mm**2")]
    [InlineData("in**2")]
    [InlineData("mm\u00B2")]
    [InlineData("cm\u00B2")]
    [InlineData("sq mm")]
    [InlineData("sq in")]
    [InlineData("sq.in")]
    [InlineData("sq. in")]
    [InlineData("sq ft")]
    [InlineData("square meter")]
    [InlineData("square inches")]
    [InlineData("acre")]
    [InlineData("acres")]
    [InlineData("circular mil")]
    [InlineData("circular mils")]
    [InlineData("hectare")]
    [InlineData("hectares")]
    [InlineData("ha")]
    [InlineData("  SQ   IN  ")]
    public void Pure_area_units_classify_as_area_and_convert_cm2_to_mm2(string unit)
    {
        Assert.Equal("area", ParameterValueDto.ClassifyUnit(unit));

        var dto = ParameterValueDto.FromValues("area0", "4 " + unit, unit, null, 4.0);
        Assert.Equal("area", (string?)dto["unit_kind"]);
        Assert.Equal(400.0, dto.Value<double>("value_mm2"), 10);
        AssertOnlyValueKey(dto, "value_mm2");
    }

    [Theory]
    [InlineData("mm^3")]
    [InlineData("cm^3")]
    [InlineData("m^3")]
    [InlineData("in^3")]
    [InlineData("ft^3")]
    [InlineData("mm**3")]
    [InlineData("in**3")]
    [InlineData("mm\u00B3")]
    [InlineData("in\u00B3")]
    [InlineData("cu mm")]
    [InlineData("cu in")]
    [InlineData("cu.in")]
    [InlineData("cu. in")]
    [InlineData("cu ft")]
    [InlineData("cubic meter")]
    [InlineData("l")]
    [InlineData("liter")]
    [InlineData("liters")]
    [InlineData("litre")]
    [InlineData("litres")]
    [InlineData("ml")]
    [InlineData("milliliter")]
    [InlineData("milliliters")]
    [InlineData("millilitre")]
    [InlineData("millilitres")]
    [InlineData("gal")]
    [InlineData("gallon")]
    [InlineData("gallons")]
    [InlineData("qt")]
    [InlineData("quart")]
    [InlineData("quarts")]
    [InlineData("pt")]
    [InlineData("pint")]
    [InlineData("pints")]
    [InlineData("cup")]
    [InlineData("cups")]
    [InlineData("fl oz")]
    [InlineData("fluid ounce")]
    [InlineData("fluid ounces")]
    public void Pure_volume_units_classify_as_volume_and_convert_cm3_to_mm3(string unit)
    {
        Assert.Equal("volume", ParameterValueDto.ClassifyUnit(unit));

        var dto = ParameterValueDto.FromValues("vol0", "3 " + unit, unit, null, 3.0);
        Assert.Equal("volume", (string?)dto["unit_kind"]);
        Assert.Equal(3000.0, dto.Value<double>("value_mm3"), 10);
        AssertOnlyValueKey(dto, "value_mm3");
    }

    [Theory]
    [InlineData("ul")]
    [InlineData("UL")]
    [InlineData("unitless")]
    [InlineData("none")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void True_unitless_tokens_classify_as_unitless_and_preserve_raw_numeric_value(string? unit)
    {
        Assert.Equal("unitless", ParameterValueDto.ClassifyUnit(unit));

        var dto = ParameterValueDto.FromValues("count", "6", unit, null, 6.0);
        Assert.Equal("unitless", (string?)dto["unit_kind"]);
        Assert.Equal(6.0, dto.Value<double>("value_unitless"), 10);
        AssertOnlyValueKey(dto, "value_unitless");
    }

    [Theory]
    [InlineData("min")]
    [InlineData("s")]
    [InlineData("hr")]
    [InlineData("kg")]
    [InlineData("ounce")]
    [InlineData("g")]
    [InlineData("lbmass")]
    [InlineData("slug")]
    [InlineData("ozmass")]
    [InlineData("N")]
    [InlineData("lbf")]
    [InlineData("Pa")]
    [InlineData("kPa")]
    [InlineData("MPa")]
    [InlineData("psi")]
    [InlineData("ksi")]
    [InlineData("K")]
    [InlineData("C")]
    [InlineData("F")]
    [InlineData("W")]
    [InlineData("hp")]
    [InlineData("J")]
    [InlineData("Hz")]
    [InlineData("rpm")]
    [InlineData("mph")]
    [InlineData("sr")]
    [InlineData("steradian")]
    [InlineData("g/cm^3")]
    [InlineData("kg/m^3")]
    [InlineData("lbmass/in^3")]
    [InlineData("m^3/s")]
    [InlineData("mm/s")]
    [InlineData("in/s")]
    [InlineData("m/s^2")]
    [InlineData("N/mm^2")]
    [InlineData("kg/m^2")]
    [InlineData("lbf/in^2")]
    [InlineData("N mm")]
    [InlineData("N*mm")]
    [InlineData("kg*m^2")]
    [InlineData("mm^4")]
    [InlineData("deg/s")]
    [InlineData("rad/s")]
    [InlineData("^2")]
    [InlineData("^3")]
    [InlineData("sq.")]
    [InlineData("cu.")]
    [InlineData("sq s")]
    [InlineData("cu deg")]
    public void Physical_and_compound_units_classify_as_other_physical_and_emit_value_database(string unit)
    {
        Assert.Equal("other_physical", ParameterValueDto.ClassifyUnit(unit));

        var dto = ParameterValueDto.FromValues("p0", "12.5 " + unit, unit, null, 12.5);
        Assert.Equal("other_physical", (string?)dto["unit_kind"]);
        Assert.Equal(12.5, dto.Value<double>("value_database"), 10);
        AssertOnlyValueKey(dto, "value_database");
    }

    [Theory]
    [InlineData("text", "hello", "other_physical")]
    [InlineData("boolean", true, "other_physical")]
    [InlineData("mm", null, "length")]
    [InlineData("ul", null, "unitless")]
    public void Non_double_values_emit_null_evaluated_and_no_value_fields(string unit, object? rawValue, string expectedKind)
    {
        var dto = ParameterValueDto.FromValues("p_non_double", "expr", unit, "kUserParameter", rawValue);
        Assert.Equal(expectedKind, (string?)dto["unit_kind"]);
        Assert.NotNull(dto["evaluated"]);
        Assert.Equal(JTokenType.Null, dto["evaluated"]!.Type);
        foreach (var key in AllValueKeys)
            Assert.Null(dto[key]);
    }

    [Theory]
    [InlineData("kMillimeterLengthUnits", "Metric")]
    [InlineData("kCentimeterLengthUnits", "Metric")]
    [InlineData("kMeterLengthUnits", "Metric")]
    [InlineData("kMicronLengthUnits", "Metric")]
    [InlineData(" kMillimeterLengthUnits ", "Metric")]
    [InlineData("kInchLengthUnits", "Imperial")]
    [InlineData("kFootLengthUnits", "Imperial")]
    [InlineData("kMilLengthUnits", "Imperial")]
    [InlineData("kYardLengthUnits", "Imperial")]
    [InlineData("kMileLengthUnits", "Imperial")]
    [InlineData("kNauticalMileLengthUnits", "Imperial")]
    [InlineData("kDatabaseLengthUnits", null)]
    [InlineData("kUnknownLengthUnits", null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void DocumentUnitsInfo_ClassifySystem_maps_metric_imperial_and_unknown(string? enumName, string? expected)
        => Assert.Equal(expected, DocumentUnitsInfo.ClassifySystem(enumName));

    [Theory]
    [InlineData("kMillimeterLengthUnits", "mm")]
    [InlineData("kCentimeterLengthUnits", "cm")]
    [InlineData("kMeterLengthUnits", "m")]
    [InlineData("kMicronLengthUnits", "micron")]
    [InlineData("kInchLengthUnits", "in")]
    [InlineData("kFootLengthUnits", "ft")]
    [InlineData("kMilLengthUnits", "mil")]
    [InlineData("kYardLengthUnits", "yd")]
    [InlineData("kMileLengthUnits", "mile")]
    [InlineData("kNauticalMileLengthUnits", "nautical mile")]
    [InlineData("kDegreeAngleUnits", "deg")]
    [InlineData("kRadianAngleUnits", "rad")]
    [InlineData("kGradAngleUnits", "grad")]
    [InlineData("kKilogramMassUnits", "kg")]
    [InlineData("kGramMassUnits", "g")]
    [InlineData("kLbMassMassUnits", "lbmass")]
    [InlineData("kOunceMassUnits", "ozmass")]
    [InlineData("kSlugMassUnits", "slug")]
    [InlineData("kSecondTimeUnits", "s")]
    [InlineData("kMinuteTimeUnits", "min")]
    [InlineData("kHourTimeUnits", "hr")]
    [InlineData("kSteradianAngleUnits", null)]
    [InlineData("kUnknownUnits", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void DocumentUnitsInfo_ShortLabel_maps_known_enums_and_returns_null_for_unknown(string? enumName, string? expected)
        => Assert.Equal(expected, DocumentUnitsInfo.ShortLabel(enumName));

    [Fact]
    public void DocumentUnitsInfo_BuildUnitsBlock_builds_metric_block_with_precisions()
    {
        var block = DocumentUnitsInfo.BuildUnitsBlock(
            "kMillimeterLengthUnits", 3,
            "kDegreeAngleUnits", 2,
            "kKilogramMassUnits",
            "kSecondTimeUnits");

        Assert.Equal("Metric", (string?)block["display_unit_system"]);
        Assert.Equal("kMillimeterLengthUnits", (string?)block["length"]?["enum_name"]);
        Assert.Equal("mm", (string?)block["length"]?["label"]);
        Assert.Equal(3, (int?)block["length"]?["precision"]);
        Assert.Equal("kDegreeAngleUnits", (string?)block["angle"]?["enum_name"]);
        Assert.Equal("deg", (string?)block["angle"]?["label"]);
        Assert.Equal(2, (int?)block["angle"]?["precision"]);
        Assert.Equal("kKilogramMassUnits", (string?)block["mass"]?["enum_name"]);
        Assert.Equal("kg", (string?)block["mass"]?["label"]);
        Assert.Equal("kSecondTimeUnits", (string?)block["time"]?["enum_name"]);
        Assert.Equal("s", (string?)block["time"]?["label"]);
    }

    [Fact]
    public void DocumentUnitsInfo_BuildUnitsBlock_builds_imperial_block_with_precisions()
    {
        var block = DocumentUnitsInfo.BuildUnitsBlock(
            "kInchLengthUnits", 4,
            "kRadianAngleUnits", 3,
            "kLbMassMassUnits",
            "kMinuteTimeUnits");

        Assert.Equal("Imperial", (string?)block["display_unit_system"]);
        Assert.Equal("kInchLengthUnits", (string?)block["length"]?["enum_name"]);
        Assert.Equal("in", (string?)block["length"]?["label"]);
        Assert.Equal(4, (int?)block["length"]?["precision"]);
        Assert.Equal("kRadianAngleUnits", (string?)block["angle"]?["enum_name"]);
        Assert.Equal("rad", (string?)block["angle"]?["label"]);
        Assert.Equal(3, (int?)block["angle"]?["precision"]);
        Assert.Equal("kLbMassMassUnits", (string?)block["mass"]?["enum_name"]);
        Assert.Equal("lbmass", (string?)block["mass"]?["label"]);
        Assert.Equal("kMinuteTimeUnits", (string?)block["time"]?["enum_name"]);
        Assert.Equal("min", (string?)block["time"]?["label"]);
    }

    [Fact]
    public void DocumentUnitsInfo_BuildUnitsBlock_handles_unknown_and_null_inputs_cleanly()
    {
        var block = DocumentUnitsInfo.BuildUnitsBlock(null, null, "kUnknownAngleUnits", null, "", "   ");

        Assert.Equal(JTokenType.Null, block["display_unit_system"]!.Type);
        Assert.Equal(JTokenType.Null, block["length"]!["enum_name"]!.Type);
        Assert.Equal(JTokenType.Null, block["length"]!["label"]!.Type);
        Assert.Equal(JTokenType.Null, block["length"]!["precision"]!.Type);
        Assert.Equal("kUnknownAngleUnits", (string?)block["angle"]?["enum_name"]);
        Assert.Equal(JTokenType.Null, block["angle"]!["label"]!.Type);
        Assert.Equal(JTokenType.Null, block["angle"]!["precision"]!.Type);
        Assert.Equal(JTokenType.Null, block["mass"]!["enum_name"]!.Type);
        Assert.Equal(JTokenType.Null, block["mass"]!["label"]!.Type);
        Assert.Equal(JTokenType.Null, block["time"]!["enum_name"]!.Type);
        Assert.Equal(JTokenType.Null, block["time"]!["label"]!.Type);
    }

    private static void AssertOnlyValueKey(JObject dto, string expectedKey)
    {
        Assert.Null(dto["evaluated"]);
        foreach (var key in AllValueKeys)
        {
            if (key == expectedKey)
                Assert.NotNull(dto[key]);
            else
                Assert.Null(dto[key]);
        }
    }
}
