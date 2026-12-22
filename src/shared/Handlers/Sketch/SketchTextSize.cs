using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Bimwright.Ipt.Shared.Handlers.Sketch;

/// <summary>
/// The font size of sketch text in Inventor's FormattedText markup. API-agnostic. Inventor reads <c>FontSize</c> as
/// centimetres, ignores a unit written after it, and expects the decimal separator of the Windows regional format
/// (<c>0,25</c> on a Vietnamese computer, where <c>0.25</c> is refused).
/// </summary>
internal static class SketchTextSize
{
    private static readonly Regex FontSize = new(@"<StyleOverride\b[^>]*?\bFontSize='([^']*)'", RegexOptions.CultureInvariant);

    /// <summary>Wraps text that is already Inventor markup (<c>TextBox.FormattedText</c>), so <c>&amp;</c> and <c>&lt;</c> are escaped.</summary>
    internal static string Wrap(string formattedText, double sizeMm, bool decimalComma)
    {
        var size = UnitConvert.MmToCm(sizeMm).ToString("0.########", CultureInfo.InvariantCulture);
        return $"<StyleOverride FontSize='{(decimalComma ? size.Replace('.', ',') : size)}'>{formattedText}</StyleOverride>";
    }

    /// <summary>
    /// Whether the text read back has the requested size. Inventor writes <c>1.</c> or <c>5.e-002</c>, keeps about five
    /// digits, and drops the override when it equals the size of the text style.
    /// </summary>
    internal static bool IsApplied(string formattedText, double styleSizeCm, double sizeMm)
    {
        var expected = UnitConvert.MmToCm(sizeMm);
        bool Same(double cm) => Math.Abs(cm - expected) <= expected * 1e-3;

        var sizes = FontSize.Matches(formattedText).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        return sizes.Count == 0
            ? Same(styleSizeCm)
            : sizes.Any(s => double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var cm) && Same(cm));
    }
}
