using System;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Handlers.Feature;

/// <summary>
/// API-agnostic parameter checks for the <c>revolve</c> wire command, kept free of Inventor types
/// so the test suite exercises them without Inventor.
/// </summary>
public static class RevolveParams
{
    /// <summary>
    /// <c>angle_deg</c> is a number (degrees) or an Inventor expression (<c>"sweep_angle"</c>).
    /// Numbers keep their existing meaning — 0 or ±360 is a full revolve, a negative angle runs in
    /// the negative direction — so no sign check here.
    /// </summary>
    public static bool TryParseAngle(JToken? token, out double? angleDeg, out string? expression, out string error)
    {
        if (token is null || token.Type == JTokenType.Null)
        {
            angleDeg = null;
            expression = null;
            error = "sketch_name, axis_id and angle_deg are required";
            return false;
        }
        return NumberOrExpression.TryParse(token, "angle_deg", "degrees", out angleDeg, out expression, out error);
    }

    /// <summary>
    /// Maps origin axis aliases (<c>X</c>, <c>XAxis</c>, <c>X Axis</c>, <c>X_Axis</c>, <c>X-Axis</c>,
    /// and the Y/Z equivalents, case-insensitive) to Inventor's 1-based origin <c>WorkAxes</c> index
    /// (1 = X, 2 = Y, 3 = Z). Returns false for custom work-axis names or sketch-entity ids.
    /// </summary>
    public static bool TryResolveOriginAxisIndex(string? axisId, out int index1Based)
    {
        index1Based = 0;
        if (string.IsNullOrWhiteSpace(axisId))
            return false;

        // Collapse whitespace and treat '_'/'-' as spaces so "XAxis", "X Axis", "x_axis" all match,
        // without accidentally matching custom names like "Work Axis1" or "My_YAxis".
        var tokens = axisId.Trim().Replace('_', ' ').Replace('-', ' ')
            .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        string normalized;
        if (tokens.Length == 1)
            normalized = tokens[0].ToUpperInvariant();
        else if (tokens.Length == 2 && tokens[1].Equals("AXIS", StringComparison.OrdinalIgnoreCase))
            normalized = tokens[0].ToUpperInvariant() + "AXIS";
        else
            return false;

        switch (normalized)
        {
            case "X": case "XAXIS": index1Based = 1; return true;
            case "Y": case "YAXIS": index1Based = 2; return true;
            case "Z": case "ZAXIS": index1Based = 3; return true;
            default: return false;
        }
    }

    /// <summary>
    /// True when the line <c>(axisPoint, axisDir)</c> lies in the plane <c>(planePoint, planeNormal)</c>.
    /// Inventor requires a revolve axis to be coplanar with the sketch plane; non-coplanar axes fail
    /// inside COM with an opaque <c>E_FAIL</c>. Degenerate/non-finite inputs return true so Inventor
    /// stays the final authority.
    /// </summary>
    public static bool IsAxisCoplanarWithPlane(
        double ax, double ay, double az,
        double dx, double dy, double dz,
        double px, double py, double pz,
        double nx, double ny, double nz,
        double dirTolerance = 1e-4,
        double distToleranceCm = 1e-4)
    {
        if (!IsFinite(ax) || !IsFinite(ay) || !IsFinite(az)
            || !IsFinite(dx) || !IsFinite(dy) || !IsFinite(dz)
            || !IsFinite(px) || !IsFinite(py) || !IsFinite(pz)
            || !IsFinite(nx) || !IsFinite(ny) || !IsFinite(nz))
            return true;

        var lenD = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        var lenN = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (lenD < 1e-12 || lenN < 1e-12)
            return true;

        var cosAngle = Math.Abs((dx * nx + dy * ny + dz * nz) / (lenD * lenN));
        if (cosAngle > dirTolerance)
            return false;

        var dist = Math.Abs(((ax - px) * nx + (ay - py) * ny + (az - pz) * nz) / lenN);
        return dist <= distToleranceCm;
    }

    private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
}
