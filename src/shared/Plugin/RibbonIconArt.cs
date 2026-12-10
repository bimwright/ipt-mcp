#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Bimwright.Ipt.Shared.Plugin;

/// <summary>
/// Ribbon artwork on a transparent background, drawn at 16 or 32 px (rvt-mcp's ribbon icons: a dot for toasts,
/// lines for History, and the BIMwright report and settings marks shared with the Reports window). Colours read
/// on Inventor's light and dark ribbons. API-free: <see cref="RibbonIcons"/> hands the bitmaps to Inventor.
/// </summary>
internal static class RibbonIconArt
{
    private static readonly Color Navy = Color.FromArgb(0x0C, 0x3F, 0x76);
    private static readonly Color Green = Color.FromArgb(0x58, 0x90, 0x39);
    private static readonly Color Blue = Color.FromArgb(0x2F, 0x7D, 0xC1);

    /// <summary>Toasts: rvt-mcp's amber dot.</summary>
    public static Bitmap Toasts(int size) => Draw(size, g => Dot(g, Color.FromArgb(255, 193, 7)));

    /// <summary>History: rvt-mcp's four list lines, on whole pixels so they stay sharp at 16 px.</summary>
    public static Bitmap History(int size) => Draw(size, g =>
    {
        g.ResetTransform();
        g.SmoothingMode = SmoothingMode.None;
        var unit = size / 16;                   // 1 px at 16, 2 px at 32
        using var brush = new SolidBrush(Blue);
        for (var i = 0; i < 4; i++) g.FillRectangle(brush, 3 * unit, (3 + 3 * i) * unit, 10 * unit, 2 * unit);
    });

    /// <summary>Toast Brand: the wordmark's two colours.</summary>
    public static Bitmap Brand(int size) => Draw(size, g =>
    {
        using var left = new SolidBrush(Blue);
        using var right = new SolidBrush(Green);
        g.FillPie(left, 4, 4, 24, 24, 90, 180);
        g.FillPie(right, 4, 4, 24, 24, 270, 180);
    });

    /// <summary>Reports: the report sheet of the Reports window (ReportAssets.Report).</summary>
    public static Bitmap Reports(int size) => Draw(size, g =>
    {
        using var sheet = new GraphicsPath();
        sheet.AddLines(new[] { new PointF(6, 3), new PointF(20, 3), new PointF(26, 9), new PointF(26, 29), new PointF(6, 29) });
        sheet.CloseFigure();
        g.FillPath(Brushes.White, sheet);
        using var outline = MarkPen(Navy, size);
        g.DrawPath(outline, sheet);
        using var lines = MarkPen(Green, size);
        g.DrawLines(lines, new[] { new PointF(20, 3), new PointF(20, 9), new PointF(26, 9) });
        g.DrawLine(lines, 11, 14, 21, 14);
        g.DrawLine(lines, 11, 19, 21, 19);
        g.DrawLine(lines, 11, 24, 18, 24);
    });

    /// <summary>Status: the settings gear of the Reports window (ReportAssets.Settings).</summary>
    public static Bitmap Status(int size) => Draw(size, g =>
    {
        var points = new PointF[64];
        for (var i = 0; i < points.Length; i++)
        {
            var angle = i * Math.PI / 32 - Math.PI / 2;
            var radius = i % 8 < 4 ? 13 : 10.5;
            points[i] = new PointF((float)(16 + Math.Cos(angle) * radius), (float)(16 + Math.Sin(angle) * radius));
        }
        g.FillPolygon(Brushes.White, points);
        using var outline = MarkPen(Navy, size);
        g.DrawPolygon(outline, points);
        using var centre = new SolidBrush(Green);
        g.FillEllipse(centre, 12, 12, 8, 8);
    });

    /// <summary>Draws in a 32-unit box scaled to <paramref name="size"/>, on a transparent background.</summary>
    private static Bitmap Draw(int size, Action<Graphics> paint)
    {
        var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 32f, size / 32f);
        paint(g);
        return bitmap;
    }

    private static void Dot(Graphics g, Color color)
    {
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 4, 4, 24, 24);   // rvt-mcp: a size/8 margin
    }

    /// <summary>Outline pen: thicker in the 32-unit box at 16 px so the mark keeps a full pixel.</summary>
    private static Pen MarkPen(Color color, int size) =>
        new(color, size <= 16 ? 2.6f : 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
}
#endif
