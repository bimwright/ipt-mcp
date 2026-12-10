using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Server.Prompts;

/// <summary>
/// MCP prompts (rvt-mcp RevitPrompts parity): starting points a user picks in the client. Always registered; a prompt
/// costs no model context until it is used. Read-only gateways get read-only wording, since switch_target and every
/// write tool are hidden there.
/// </summary>
[McpServerPromptType]
public sealed class InventorPrompts
{
    private readonly InventorMcpConfig _config;
    public InventorPrompts(InventorMcpConfig config) => _config = config;

    [McpServerPrompt(Name = "inventor_getting_started"),
     Description(WorkflowCatalog.GettingStartedDescription)]
    public string GettingStarted() => WorkflowCatalog.RenderGettingStarted(_config);

    [McpServerPrompt(Name = "inventor_change"),
     Description(WorkflowCatalog.ChangeDescription)]
    public string Change([Description("The requested change, with the part, assembly or drawing and the reason when known")] string change)
        => WorkflowCatalog.RenderChange(_config, change ?? string.Empty);

    [McpServerPrompt(Name = "inventor_save"),
     Description(WorkflowCatalog.SaveDescription)]
    public string Save() => WorkflowCatalog.RenderSave(_config);
}
