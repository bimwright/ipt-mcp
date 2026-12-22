using System.Globalization;
using Bimwright.Ipt.Shared.Handlers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary><see cref="ValueText"/>: the text of iProperty values, iLogic results and coordinates sent to the agent.</summary>
public sealed class ValueTextTests
{
    [Theory]
    [MemberData(nameof(RegionalFormats.All), MemberType = typeof(RegionalFormats))]
    public void Numbers_use_a_dot_in_any_regional_format(string culture)
    {
        Assert.Equal("4.5", RegionalFormats.Run(culture, () => ValueText.Of(4.5)));
        Assert.Equal("4.5", RegionalFormats.Run(culture, () => ValueText.Of(4.5f)));
        Assert.Equal("4.5", RegionalFormats.Run(culture, () => ValueText.Of(4.5m)));
        Assert.Equal("-1234", RegionalFormats.Run(culture, () => ValueText.Of(-1234)));
        Assert.Equal("4.5", RegionalFormats.Run(culture, () => ValueText.Of(new JValue(4.5))));
        Assert.Equal("1.5, -2, 0.25", RegionalFormats.Run(culture, () => ValueText.Join(new[] { 1.5, -2, 0.25 })));
    }

    [Theory]
    [MemberData(nameof(RegionalFormats.All), MemberType = typeof(RegionalFormats))]
    public void Text_booleans_and_dates_are_unchanged(string culture)
    {
        var date = new DateTime(2026, 12, 3, 10, 0, 0);
        Assert.Equal("2,5 mm", RegionalFormats.Run(culture, () => ValueText.Of("2,5 mm")));
        Assert.Equal("2,5 mm", RegionalFormats.Run(culture, () => ValueText.Of(new JValue("2,5 mm"))));
        Assert.Equal("True", RegionalFormats.Run(culture, () => ValueText.Of(true)));
        Assert.Equal(date.ToString(new CultureInfo(culture)), RegionalFormats.Run(culture, () => ValueText.Of(date)));
        Assert.Null(RegionalFormats.Run(culture, () => ValueText.Of(null)));
    }
}
