using System.Drawing;
using Bimwright.Ipt.Shared.Plugin;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>The ribbon's drawn icons (rvt-mcp's ribbon look): transparent around the mark at both sizes.</summary>
public sealed class RibbonIconArtTests
{
    public static TheoryData<string, int> Icons()
    {
        var data = new TheoryData<string, int>();
        foreach (var name in new[] { "Toasts", "History", "Brand", "Reports", "Status" })
            foreach (var size in new[] { 16, 32 }) data.Add(name, size);
        return data;
    }

    private static Bitmap Art(string name, int size) => name switch
    {
        "Toasts" => RibbonIconArt.Toasts(size),
        "History" => RibbonIconArt.History(size),
        "Brand" => RibbonIconArt.Brand(size),
        "Reports" => RibbonIconArt.Reports(size),
        _ => RibbonIconArt.Status(size),
    };

    [Theory]
    [MemberData(nameof(Icons))]
    public void Each_icon_is_drawn_at_its_size_on_a_transparent_background(string name, int size)
    {
        using var icon = Art(name, size);
        Assert.Equal(new Size(size, size), icon.Size);
        foreach (var (x, y) in new[] { (0, 0), (size - 1, 0), (0, size - 1), (size - 1, size - 1) })
            Assert.Equal(0, icon.GetPixel(x, y).A);                       // the ribbon shows through the corners
        var painted = 0;
        for (var x = 0; x < size; x++)
            for (var y = 0; y < size; y++)
                if (icon.GetPixel(x, y).A > 200) painted++;
        Assert.True(painted >= size * size / 8, $"{name} {size}px has only {painted} solid pixels");
    }
}
