#nullable enable
using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Bimwright.Ipt.Shared.ToolCatalog;

public sealed class ToolCatalogPayload
{
    public const int MaxFullDescriptionLength = 4096;

    [JsonProperty("tools")]
    public IReadOnlyList<ToolCatalogEntry> Tools { get; }

    [JsonConstructor]
    public ToolCatalogPayload(IReadOnlyList<ToolCatalogEntry>? tools)
    {
        Tools = tools == null
            ? Array.Empty<ToolCatalogEntry>()
            : new List<ToolCatalogEntry>(tools).AsReadOnly();
    }
}

public sealed class ToolCatalogEntry
{
    [JsonProperty("name")]
    public string McpName { get; }

    [JsonProperty("toolset")]
    public string Toolset { get; }

    [JsonProperty("description")]
    public string ShortDescriptionEn { get; }

    [JsonProperty("full_description_en", NullValueHandling = NullValueHandling.Ignore)]
    public string? FullDescriptionEn { get; }

    [JsonProperty("parameters_schema", NullValueHandling = NullValueHandling.Ignore)]
    public string? ParametersSchema { get; }

    [JsonProperty("read_only")]
    public bool ReadOnly { get; }

    [JsonConstructor]
    public ToolCatalogEntry(
        string? name,
        string? toolset,
        string? description,
        string? full_description_en = null,
        string? parameters_schema = null,
        bool read_only = false)
    {
        McpName = name ?? string.Empty;
        Toolset = toolset ?? string.Empty;
        ShortDescriptionEn = description ?? string.Empty;
        FullDescriptionEn = string.IsNullOrWhiteSpace(full_description_en) ? null : full_description_en;
        ParametersSchema = string.IsNullOrWhiteSpace(parameters_schema) ? null : parameters_schema;
        ReadOnly = read_only;
    }
}
