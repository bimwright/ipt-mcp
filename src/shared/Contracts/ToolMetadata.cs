using Newtonsoft.Json;

namespace Bimwright.Ipt.Shared.Contracts;

/// <summary>Registered MCP identity/display information carried to the add-in; never grants permissions.</summary>
public sealed class ToolMetadata
{
    public const string ToolCatalogCapability = "tool_catalog_v1";

    [JsonProperty("name")] public string Name { get; set; } = "";
    [JsonProperty("toolset")] public string Toolset { get; set; } = "";
    [JsonProperty("description")] public string Description { get; set; } = "";
    [JsonProperty("full_description_en", NullValueHandling = NullValueHandling.Ignore)] public string? FullDescriptionEn { get; set; }
    [JsonProperty("parameters_schema", NullValueHandling = NullValueHandling.Ignore)] public string? ParametersSchema { get; set; }
    [JsonProperty("timeout_ms")] public int? TimeoutMs { get; set; }
    [JsonProperty("read_only")] public bool ReadOnly { get; set; }
    [JsonProperty("destructive")] public bool Destructive { get; set; }
    [JsonProperty("idempotent")] public bool Idempotent { get; set; }
    [JsonProperty("open_world")] public bool OpenWorld { get; set; }
}
