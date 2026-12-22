#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using Inventor;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;

namespace Bimwright.Ipt.Shared.Handlers.Feature;

/// <summary>
/// <c>chamfer</c> — add an equal-distance edge chamfer over the given model edge ids. distance in mm
/// (→ cm). Uses <c>ChamferFeatures.AddUsingDistance</c> with an <c>EdgeCollection</c>. Returns the new
/// chamfer feature name.
/// </summary>
public sealed class ChamferHandler : HandlerBase, IInventorCommand
{
    private const int HResultEFail = unchecked((int)0x80004005);

    public string Name => "chamfer";
    public bool IsReadOnly => false;

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        if (!ActiveDocumentSupport.TryGetActivePart(ctx, "chamfer", out var app, out var part, out var failure))
            return failure!;

        if (p["edge_ids"] is not JArray edgeIds || edgeIds.Count == 0)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "edge_ids[] is required and must be non-empty");
        if (p["distance_mm"] is null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "distance_mm is required");
        var distanceMm = p.Value<double>("distance_mm");
        if (distanceMm <= 0)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "distance_mm must be greater than 0");

        return PartMutation.Run(ctx, app, part, Name, () =>
        {
            var def = part.ComponentDefinition;
            var edges = FeatureSupport.EdgeCollection(app, def, edgeIds);
            ChamferFeature feature;
            try
            {
                feature = def.Features.ChamferFeatures.AddUsingDistance(
                    edges,
                    UnitConvert.MmToCm(distanceMm),
                    AutomaticEdgeChain: true,
                    CornerSetback: true,
                    PreserveAllFeatures: false);
            }
            catch (COMException ex) when (ex.HResult == HResultEFail)
            {
                throw new InvalidOperationException(
                    "Chamfer failed (E_FAIL): selected edge may already be filleted, part of an invalid tangent chain, " +
                    $"or distance_mm ({ValueText.Of(distanceMm)}) may exceed adjacent geometry ({ex.Message})", ex);
            }

            if (!part.Update2(false) || feature.HealthStatus != HealthStatusEnum.kUpToDateHealth)
                throw new InvalidOperationException("Chamfer recompute failed");

            return Ok(ctx, new JObject
            {
                ["feature_name"] = feature.Name,
                ["distance_mm"] = distanceMm,
                ["edge_count"] = edgeIds.Count,
            });
        });
    }
}
#endif
