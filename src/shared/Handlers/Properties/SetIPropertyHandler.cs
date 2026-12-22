#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers;
using Bimwright.Ipt.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using Inventor;

namespace Bimwright.Ipt.Shared.Handlers.Properties;

/// <summary>
/// <c>set_iproperty</c> — sets an iProperty value on the active document by property-set name and
/// property name. The value is supplied as a string and assigned to the property.
/// </summary>
public sealed class SetIPropertyHandler : HandlerBase, IInventorCommand
{
    public string Name => "set_iproperty";
    public bool IsReadOnly => false;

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
        if (p["value"] is null || p["value"]!.Type == JTokenType.Null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "value is required");
        string value = ValueText.Of(p["value"])!;

        PropertySet? set = PropertyAccess.FindSet(doc, setName);
        if (set is null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT, "property set '" + setName + "' not found");

        Property? prop = PropertyAccess.FindProperty(set, propName);
        if (prop is null)
            return Fail(ctx, InventorErrorCodes.INVALID_ARGUMENT,
                "property '" + propName + "' not found in set '" + setName + "'");

        try
        {
            prop.Value = value;
        }
        catch (Exception ex)
        {
            return Fail(ctx, InventorErrorCodes.API_ERROR, "failed to set iProperty: " + ex.Message);
        }

        object? written = null;
        try { written = prop.Value; } catch { /* unreadable */ }

        return Ok(ctx, new JObject
        {
            ["set_name"] = set.Name,
            ["prop_name"] = prop.Name,
            ["value"] = written is null ? JValue.CreateNull() : JToken.FromObject(ValueText.Of(written) ?? ""),
        });
    }
}
#endif
