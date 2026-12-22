using System.Globalization;
using Bimwright.Ipt.Shared.Handlers.Sketch;

namespace Bimwright.Ipt.Tests;

/// <summary><see cref="SketchTextSize"/>: the markup strings are what Inventor 2027 accepted and returned.</summary>
public sealed class SketchTextSizeTests
{
    [Theory]
    [InlineData(false, 2.5, "0.25")]
    [InlineData(true, 2.5, "0,25")]
    [InlineData(false, 0.7, "0.07")]
    [InlineData(true, 10, "1")]
    [InlineData(false, 3.175, "0.3175")]
    [InlineData(true, 1000, "100")]
    public void Size_is_written_in_centimetres_without_a_unit(bool decimalComma, double sizeMm, string expected)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            foreach (var culture in new[] { "en-US", "vi-VN" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Assert.Equal($"<StyleOverride FontSize='{expected}'>PORT A</StyleOverride>",
                    SketchTextSize.Wrap("PORT A", sizeMm, decimalComma));
            }
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void Escaped_text_is_kept_as_it_is()
        => Assert.Equal("<StyleOverride FontSize='0.25'>A&amp;B</StyleOverride>",
            SketchTextSize.Wrap("A&amp;B", 2.5, decimalComma: false));

    [Theory]
    [InlineData(2.5, "<StyleOverride FontSize='0.25'>Hxg</StyleOverride>")]
    [InlineData(2.5, "<StyleOverride FontSize='0,25'>Hxg</StyleOverride>")]
    [InlineData(0.5, "<StyleOverride FontSize='5.e-002'>Hxg</StyleOverride>")]
    [InlineData(10, "<StyleOverride FontSize='1.'>Hxg</StyleOverride>")]
    [InlineData(10, "<StyleOverride FontSize='1,'>Hxg</StyleOverride>")]
    [InlineData(12.3456789, "<StyleOverride FontSize='1.2345'>Hxg</StyleOverride>")]
    [InlineData(3.5, "Hxg")] // the size of the text style: Inventor drops the override
    [InlineData(2.5, "<StyleOverride FontSize='0.25'>two</StyleOverride><Br/><StyleOverride FontSize='0.25'>lines</StyleOverride>")]
    [InlineData(2.5, "<StyleOverride FontSize='0.25' Bold='True'>x</StyleOverride><StyleOverride FontSize='0.25'>y</StyleOverride>")]
    [InlineData(2.5, "<StyleOverride FontSize='0.5'>own size</StyleOverride><StyleOverride FontSize='0.25'>y</StyleOverride>")]
    public void Requested_size_is_recognised_in_the_text_read_back(double sizeMm, string readBack)
        => Assert.True(SketchTextSize.IsApplied(readBack, styleSizeCm: 0.35, sizeMm));

    [Theory]
    [InlineData(2.5, "<StyleOverride FontSize='2.5'>Hxg</StyleOverride>")] // 25 mm: "2.5 mm" was sent
    [InlineData(2.5, "<StyleOverride FontSize='2,'>Hxg</StyleOverride>")] // 20 mm: "2.5 mm" was sent with a decimal comma set
    [InlineData(2.5, "Hxg")]
    [InlineData(2.5, "&lt;StyleOverride FontSize=&apos;0.25&apos;&gt;A&amp;B&lt;/StyleOverride&gt;")] // the tag became visible text
    public void Another_size_is_not_accepted(double sizeMm, string readBack)
        => Assert.False(SketchTextSize.IsApplied(readBack, styleSizeCm: 0.35, sizeMm));
}
