#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using Newtonsoft.Json.Linq;
using Inventor;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;

namespace Bimwright.Ipt.Shared.Handlers.Feature;

/// <summary>
/// <c>revolve</c> — revolve a named sketch's profile about an axis. The axis is either a sketch line
/// (entity id resolved against the same sketch) or an origin work axis (XAxis|YAxis|ZAxis →
/// "X Axis"/"Y Axis"/"Z Axis"). angle in degrees (→ radians for the API) or an Inventor angle
/// expression. A numeric full 360° revolve uses <c>AddFull</c>; a partial angle or an expression uses
/// <c>AddByAngle</c>. Returns the new feature name.
/// </summary>
public sealed class RevolveHandler : HandlerBase, IInventorCommand
{
    public string Name => "revolve";
    public bool IsReadOnly => false;

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        if (!ActiveDocumentSupport.TryGetActivePart(ctx, "revolve", out var app, out var part, out var failure))
            return failure!;

        var sketchName = (string?)p["sketch_name"];
        var axisId = (string?)p["axis_id"];
        if (string.IsNullOrWhiteSpace(sketchName) || string.IsNullOrWhiteSpace(axisId))
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "sketch_name, axis_id and angle_deg are required");
        if (!RevolveParams.TryParseAngle(p["angle_deg"], out var angle, out var expression, out var angleError))
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, angleError);

        return PartMutation.Run(ctx, app, part, Name, () =>
        {
            var def = part.ComponentDefinition;
            var expressionRadians = expression is null ? 0 :
                PartMutation.Evaluate(def.Parameters, expression, part.UnitsOfMeasure.AngleUnits, "angle_deg");
            if (expression is not null && (expressionRadians <= 0 || expressionRadians > 2 * Math.PI))
                throw new ArgumentException("angle_deg expression must evaluate to an angle greater than 0 and at most 360 degrees");
            var sketch = EntityResolver.FindSketch(def, sketchName!)
                ?? throw new ArgumentException($"no sketch named '{sketchName}'");
            var profile = FeatureSupport.SolidProfile(def, sketchName!);
            var operation = FeatureSupport.Operation((string?)p["operation"]);
            object axis = ResolveAxis(def, sketch, sketchName!, axisId!);
            if (axis is WorkAxis workAxis)
                EnsureAxisCoplanarWithSketch(sketch, sketchName!, workAxis, axisId!);

            RevolveFeature feature;
            if (expression is not null)
            {
                // The angle's value can change later, so it can't be routed to AddFull or a
                // direction up front; the expression drives an angle extent in the positive direction.
                feature = def.Features.RevolveFeatures.AddByAngle(
                    profile, axis, expression, PartFeatureExtentDirectionEnum.kPositiveExtentDirection, operation);
            }
            else if (Math.Abs(Math.Abs(angle!.Value) - 360.0) < 1e-6 || angle.Value == 0)
            {
                feature = def.Features.RevolveFeatures.AddFull(profile, axis, operation);
            }
            else
            {
                feature = def.Features.RevolveFeatures.AddByAngle(
                    profile, axis, UnitConvert.DegToRad(Math.Abs(angle!.Value)),
                    angle.Value < 0 ? PartFeatureExtentDirectionEnum.kNegativeExtentDirection
                                 : PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                    operation);
            }

            if (!part.Update2(false) || feature.HealthStatus != HealthStatusEnum.kUpToDateHealth)
                throw new InvalidOperationException("Revolve recompute failed");
            var data = new JObject
            {
                ["feature_name"] = feature.Name,
            };
            if (expression is null) data["angle_deg"] = angle!.Value;
            else
            {
                if (feature.Extent is not AngleExtent extent)
                    throw new InvalidOperationException("Revolve did not retain an angle extent for the expression");
                var actual = Convert.ToDouble(extent.Angle.ModelValue);
                if (double.IsNaN(actual) || double.IsInfinity(actual) || Math.Abs(actual - expressionRadians) > 1e-8)
                    throw new InvalidOperationException("Revolve angle readback does not match the requested expression");
                data["angle_expression"] = extent.Angle.Expression;
            }
            return Ok(ctx, data);
        });
    }

    private static object ResolveAxis(PartComponentDefinition def, PlanarSketch sketch, string sketchName, string axisId)
    {
        if (RevolveParams.TryResolveOriginAxisIndex(axisId, out var originIdx))
            return ResolveOriginWorkAxis(def, originIdx);

        // Named WorkAxis (user-created or localized origin work axis name) before sketch-entity index lookup.
        var trimmed = axisId.Trim();
        foreach (WorkAxis wa in def.WorkAxes)
        {
            if (string.Equals(wa.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                return wa;
        }

        // Sketch-line entity id within the revolved sketch (e.g. "3" or "entity:3").
        SketchEntity entity;
        try
        {
            entity = EntityResolver.ResolveSketchEntity(sketch, axisId);
        }
        catch (ArgumentException ex)
        {
            throw new ArgumentException(
                $"axis_id '{axisId}' is not a known work axis or valid sketch entity id in '{sketchName}' " +
                $"({ex.Message}; use a sketch line id, a work axis name, or XAxis|YAxis|ZAxis / 'X Axis'|'Y Axis'|'Z Axis')");
        }
        if (entity is SketchLine line) return line;
        throw new ArgumentException(
            $"axis_id '{axisId}' is not a sketch line (use a sketch line id, a work axis name, or XAxis|YAxis|ZAxis / 'X Axis'|'Y Axis'|'Z Axis')");
    }

    private static WorkAxis ResolveOriginWorkAxis(PartComponentDefinition def, int index1Based)
    {
        if (index1Based >= 1 && index1Based <= def.WorkAxes.Count)
            return def.WorkAxes[index1Based];
        var fallbackName = index1Based == 1 ? "X Axis" : index1Based == 2 ? "Y Axis" : "Z Axis";
        return def.WorkAxes[fallbackName];
    }

    private static void EnsureAxisCoplanarWithSketch(PlanarSketch sketch, string sketchName, WorkAxis workAxis, string axisId)
    {
        double ax, ay, az, dx, dy, dz, px, py, pz, nx, ny, nz;
        try
        {
            var plane = sketch.PlanarEntityGeometry;
            var line = workAxis.Line;
            if (plane is null || line is null) return;
            var pp = plane.RootPoint;
            var pn = plane.Normal;
            var lp = line.RootPoint;
            var ld = line.Direction;
            if (pp is null || pn is null || lp is null || ld is null) return;
            px = pp.X; py = pp.Y; pz = pp.Z;
            nx = pn.X; ny = pn.Y; nz = pn.Z;
            ax = lp.X; ay = lp.Y; az = lp.Z;
            dx = ld.X; dy = ld.Y; dz = ld.Z;
        }
        catch
        {
            // Best-effort preflight: let Inventor validate if COM geometry cannot be read.
            return;
        }

        if (!RevolveParams.IsAxisCoplanarWithPlane(ax, ay, az, dx, dy, dz, px, py, pz, nx, ny, nz))
        {
            throw new ArgumentException(
                $"axis '{axisId}' ({workAxis.Name}) does not lie in sketch '{sketchName}' plane; " +
                "a revolve axis must be coplanar with the sketch plane (use a coplanar origin/work axis or a sketch line in the same sketch)");
        }
    }
}
#endif
