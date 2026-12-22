#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using Inventor;

namespace Bimwright.Ipt.Shared.Handlers.Properties;

/// <summary>
/// <c>get_iproperty</c> — read-only. Returns an iProperty value from the active document by
/// property-set name (e.g. "Design Tracking Properties") and property name (e.g. "Part Number").
/// </summary>
public sealed class GetIPropertyHandler : HandlerBase, IInventorCommand
{
    public string Name => "get_iproperty";
    public bool IsReadOnly => true;

    public InventorCommandResult Execute(InventorCommandContext ctx, JObject p)
    {
        var app = (Application)ctx.Application!;

        global::Inventor.Document? doc;
        doc = ActiveDocumentSupport.ResolveTarget(ctx, p, out var targetFailure);
        if (targetFailure != null) return targetFailure;
        if (doc is null)
            return Fail(ctx, InventorErrorCodes.NO_DOCUMENT, "no active Inventor document");

        string setName = (p["set_name"]?.Type == JTokenType.String) ? (string)p["set_name"]! : "";
        string propName = (p["prop_name"]?.Type == JTokenType.String) ? (string)p["prop_name"]! : "";
        if (string.IsNullOrWhiteSpace(setName))
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "set_name is required");
        if (string.IsNullOrWhiteSpace(propName))
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "prop_name is required");

        PropertySet? set = PropertyAccess.FindSet(doc, setName);
        if (set is null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "property set '" + setName + "' not found");

        Property? prop = PropertyAccess.FindProperty(set, propName);
        if (prop is null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT,
                "property '" + propName + "' not found in set '" + setName + "'");

        object? value = null;
        try { value = prop.Value; } catch { /* unreadable */ }

        return Ok(ctx, new JObject
        {
            ["set_name"] = set.Name,
            ["prop_name"] = prop.Name,
            ["value"] = value is null ? JValue.CreateNull() : JToken.FromObject(ValueText.Of(value) ?? ""),
        });
    }
}
#endif
