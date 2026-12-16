#nullable enable
using System;
using System.Collections.Generic;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.ToolCatalog;

/// <summary>
/// Thread-safe plugin-side cache of MCP tool descriptions and parameter schemas pushed by the server
/// via <c>set_tool_catalog</c> or captured opportunistically from per-call <see cref="ToolMetadata"/>.
/// </summary>
public static class ToolCatalogStore
{
    private static readonly object Gate = new object();
    private static readonly Dictionary<string, ToolCatalogEntry> ByKey = new Dictionary<string, ToolCatalogEntry>(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> WireCommandAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["sheet_fabrication_flat_pattern"] = "flat_pattern",
        ["sheet_fabrication_set_thickness"] = "set_sheet_fabrication_thickness",
        ["apply_bake"] = "accept_bake_suggestion",
    };

    public static event EventHandler? Changed;

    public static bool AcceptCatalogJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            var token = JToken.Parse(json!);
            JArray? toolsArray = null;
            if (token is JObject obj)
                toolsArray = obj["tools"] as JArray;
            else if (token is JArray arr)
                toolsArray = arr;

            if (toolsArray == null)
                return false;

            var parsed = new List<ToolCatalogEntry>(toolsArray.Count);
            foreach (var item in toolsArray)
            {
                if (!(item is JObject toolObj))
                    continue;
                var name = ReadString(toolObj, "name") ?? ReadString(toolObj, "mcp_name");
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var toolset = ReadString(toolObj, "toolset") ?? string.Empty;
                var shortDesc = ReadString(toolObj, "description") ?? ReadString(toolObj, "short_description_en") ?? string.Empty;
                var fullDesc = ReadString(toolObj, "full_description_en");
                if (fullDesc != null && fullDesc.Length > ToolCatalogPayload.MaxFullDescriptionLength)
                    return false;

                var schema = ReadString(toolObj, "parameters_schema");
                var readOnly = toolObj["read_only"] is JValue roVal && roVal.Type == JTokenType.Boolean && (bool)roVal.Value!;
                parsed.Add(new ToolCatalogEntry(name, toolset, shortDesc, fullDesc, schema, readOnly));
            }

            lock (Gate)
            {
                ByKey.Clear();
                for (var i = 0; i < parsed.Count; i++)
                    UpsertLocked(parsed[i]);
            }

            NotifyChanged();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void RecordFromToolMetadata(ToolMetadata? metadata)
    {
        if (metadata == null || string.IsNullOrWhiteSpace(metadata.Name))
            return;

        var fullDesc = metadata.FullDescriptionEn;
        if (fullDesc != null && fullDesc.Length > ToolCatalogPayload.MaxFullDescriptionLength)
            fullDesc = fullDesc.Substring(0, ToolCatalogPayload.MaxFullDescriptionLength - 3) + "...";

        var incoming = new ToolCatalogEntry(
            metadata.Name,
            metadata.Toolset,
            metadata.Description,
            fullDesc,
            metadata.ParametersSchema,
            metadata.ReadOnly);

        lock (Gate)
        {
            var key = NormalizeWireName(incoming.McpName);
            if (ByKey.TryGetValue(key, out var existing))
            {
                var merged = new ToolCatalogEntry(
                    string.IsNullOrWhiteSpace(incoming.McpName) ? existing.McpName : incoming.McpName,
                    string.IsNullOrWhiteSpace(incoming.Toolset) ? existing.Toolset : incoming.Toolset,
                    string.IsNullOrWhiteSpace(incoming.ShortDescriptionEn) ? existing.ShortDescriptionEn : incoming.ShortDescriptionEn,
                    incoming.FullDescriptionEn ?? existing.FullDescriptionEn,
                    incoming.ParametersSchema ?? existing.ParametersSchema,
                    existing.ReadOnly || incoming.ReadOnly);
                UpsertLocked(merged);
            }
            else
            {
                UpsertLocked(incoming);
            }
        }
    }

    public static ToolCatalogEntry? FindTool(string? commandName)
    {
        if (string.IsNullOrWhiteSpace(commandName))
            return null;

        var key = NormalizeWireName(commandName!.Trim());
        lock (Gate)
        {
            if (ByKey.TryGetValue(key, out var entry))
                return entry;
            if (WireCommandAliases.TryGetValue(key, out var alias) && ByKey.TryGetValue(alias, out entry))
                return entry;
            if (ByKey.TryGetValue(commandName.Trim(), out entry))
                return entry;
            return null;
        }
    }

    public static void Clear()
    {
        lock (Gate)
            ByKey.Clear();
        NotifyChanged();
    }

    private static string NormalizeWireName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.StartsWith("inventor_", StringComparison.OrdinalIgnoreCase)
            ? trimmed.Substring("inventor_".Length)
            : trimmed;
    }

    private static void UpsertLocked(ToolCatalogEntry entry)
    {
        var wire = NormalizeWireName(entry.McpName);
        if (!string.IsNullOrEmpty(wire))
            ByKey[wire] = entry;
        if (!string.IsNullOrEmpty(entry.McpName))
            ByKey[entry.McpName] = entry;
    }

    private static string? ReadString(JObject obj, string propertyName)
    {
        var token = obj[propertyName];
        return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
    }

    private static void NotifyChanged()
    {
        var handler = Changed;
        if (handler == null)
            return;
        foreach (EventHandler subscriber in handler.GetInvocationList())
        {
            try { subscriber(null, EventArgs.Empty); } catch { }
        }
    }
}
