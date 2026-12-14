using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>export_bodies_stl options and solid names, shared by the server and the add-in.</summary>
public sealed class StlExportOptionsTests
{
    private static StlExportOptions? Parse(string json, out string? error) => StlExportOptions.Parse(JObject.Parse(json), out error);

    [Fact]
    public void Defaults_are_one_combined_ascii_file_in_metres_for_openfoam()
    {
        var o = Parse("{}", out var error);
        Assert.Null(error);
        Assert.NotNull(o);
        Assert.True(o!.Combined);
        Assert.True(o.Ascii);
        Assert.Equal("m", o.Units);
        Assert.Equal("bodies.stl", o.FileName);
        Assert.Equal(0.1, o.ToleranceMm);
        Assert.Equal(0.01, o.ScaleFromCm);   // Inventor cm -> m
    }

    [Theory]
    [InlineData("{\"units\":\"mm\"}", 10.0)]
    [InlineData("{\"units\":\"M\"}", 0.01)]
    public void Units_set_the_scale_from_inventor_centimetres(string json, double scale)
    {
        Assert.Equal(scale, Parse(json, out _)!.ScaleFromCm);
    }

    [Theory]
    [InlineData("{\"layout\":\"per_body\",\"format\":\"binary\"}")]
    [InlineData("{\"layout\":\"Per_Body\",\"format\":\"ASCII\"}")]
    [InlineData("{\"file_name\":\"constant.stl\",\"tolerance_mm\":0.001}")]
    [InlineData("{\"file_name\":\"Domain.STL\",\"tolerance_mm\":10}")]
    [InlineData("{\"tolerance_mm\":1}")]
    public void Valid_options_are_accepted(string json)
    {
        Assert.NotNull(Parse(json, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("{\"format\":\"binary\"}", "layout=combined needs format=ascii")]
    [InlineData("{\"layout\":\"per_body\",\"file_name\":\"a.stl\"}", "file_name applies to layout=combined")]
    [InlineData("{\"file_name\":\"sub\\\\a.stl\"}", "plain file name")]
    [InlineData("{\"file_name\":\"a.obj\"}", "ending in .stl")]
    [InlineData("{\"file_name\":\"CON.stl\"}", "plain file name")]
    [InlineData("{\"file_name\":\"\"}", "plain file name")]
    [InlineData("{\"file_name\":3}", "plain file name")]
    [InlineData("{\"tolerance_mm\":0}", "tolerance_mm must be between")]
    [InlineData("{\"tolerance_mm\":10.5}", "tolerance_mm must be between")]
    [InlineData("{\"tolerance_mm\":\"0.1\"}", "tolerance_mm must be a number")]
    [InlineData("{\"layout\":\"zip\"}", "layout must be combined or per_body")]
    [InlineData("{\"format\":\"obj\"}", "format must be ascii or binary")]
    [InlineData("{\"units\":\"cm\"}", "units must be m or mm")]
    [InlineData("{\"units\":1}", "units must be m or mm")]
    public void Invalid_options_are_refused_with_the_reason(string json, string message)
    {
        Assert.Null(Parse(json, out var error));
        Assert.Contains(message, error);
    }

    [Theory]
    [InlineData("inlet")]
    [InlineData("wall_1")]
    [InlineData("_hidden")]
    [InlineData("2nd-stage.v1")]
    public void Plain_ascii_names_are_valid_solid_names(string name)
    {
        Assert.Null(StlExportOptions.ValidateSolidName(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("in let")]
    [InlineData("ống")]
    [InlineData("-inlet")]
    [InlineData("inlet.")]
    [InlineData("a/b")]
    [InlineData("CON")]
    [InlineData("nul")]
    public void Names_openfoam_or_windows_cannot_use_are_refused(string name)
    {
        Assert.NotNull(StlExportOptions.ValidateSolidName(name));
    }

    [Fact]
    public void A_name_over_the_length_limit_is_refused()
    {
        Assert.NotNull(StlExportOptions.ValidateSolidName(new string('a', StlExportOptions.MaxNameLength + 1)));
        Assert.Null(StlExportOptions.ValidateSolidName(new string('a', StlExportOptions.MaxNameLength)));
    }

    [Theory]
    [InlineData("Bình chứa", "Khối 1", "Binh_chua_Khoi_1")]
    [InlineData("Đường ống", "Solid1", "Duong_ong_Solid1")]
    [InlineData("TK-02", "Shell (outer)", "TK-02_Shell_outer")]
    [InlineData("part", "  ", "part")]
    [InlineData("CON", "", "_CON")]
    [InlineData("…", "★", "_")]
    public void Default_names_drop_accents_and_replace_other_characters(string key, string body, string expected)
    {
        Assert.Equal(expected, StlExportOptions.DefaultSolidName(key, body));
    }

    [Theory]
    [InlineData("Bình chứa", "Khối 1")]
    [InlineData("a.b.", "..c..")]
    [InlineData("-x-", "-y-")]
    [InlineData("中文", "名前")]
    [InlineData("LPT1", "")]
    public void Every_default_name_is_a_valid_solid_name(string key, string body)
    {
        Assert.Null(StlExportOptions.ValidateSolidName(StlExportOptions.DefaultSolidName(key, body)));
    }

    [Fact]
    public void A_long_default_name_is_cut_to_the_limit_and_stays_valid()
    {
        var name = StlExportOptions.DefaultSolidName(new string('k', 80), new string('b', 80));
        Assert.True(name.Length <= StlExportOptions.MaxNameLength);
        Assert.Null(StlExportOptions.ValidateSolidName(name));
    }

    [Theory]
    [InlineData("[\"inlet\"]", "must be an object")]
    [InlineData("{\"body:1\":3}", "must be a string")]
    [InlineData("{\"body:1\":\"in let\"}", "items[0].names['body:1']")]
    public void Names_maps_are_checked(string json, string message)
    {
        Assert.Contains(message, StlExportOptions.ValidateNames(JToken.Parse(json), "items[0]"));
    }

    [Fact]
    public void Valid_or_missing_names_maps_pass()
    {
        Assert.Null(StlExportOptions.ValidateNames(null, "items[0]"));
        Assert.Null(StlExportOptions.ValidateNames(JToken.Parse("{\"1\":\"inlet\",\"Solid2\":\"outlet\"}"), "items[0]"));
    }
}
