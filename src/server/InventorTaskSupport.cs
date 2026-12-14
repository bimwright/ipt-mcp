using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Opt-in MCP Tasks (SEP-2663) support for long-running Inventor tools
/// (BW-MCP-UPGRADE-001: TASK-OPT-IN, TASK-ON-OPERATION, TASK-CANCEL-HONEST, TASK-TIMING).
/// Only the designated long-run analysis, export, derive, and iPart-generation tools accept
/// task creation when the client opts in via <c>io.modelcontextprotocol/tasks</c>; every other
/// tool stays strictly synchronous.
/// </summary>
internal static class InventorTaskSupport
{
    internal static readonly HashSet<string> TaskEnabledTools = new(StringComparer.Ordinal)
    {
        "inventor_check_interference",
        "inventor_export_bodies_sat",
        "inventor_export_bodies_stl",
        "inventor_export_drawing",
        "inventor_export_step",
        "inventor_export_sat",
        "inventor_export_stl",
        "inventor_derive_envelope",
        "inventor_generate_ipart_members",
    };

    internal static McpTaskExecutionMode SelectExecutionMode(RequestContext<CallToolRequestParams> request)
    {
        if (request?.Params?.Name is { Length: > 0 } name && TaskEnabledTools.Contains(name))
        {
            McpFeatureLogging.LogTaskEligible(
                name,
                McpFeatureLogging.HasTaskOptIn(request.Server, request.JsonRpcRequest),
                request.Server,
                request.JsonRpcRequest);
            return McpTaskExecutionMode.Optional;
        }
        return McpTaskExecutionMode.Synchronous;
    }

    internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, InventorTaskStore? store = null)
        => mcp.WithTasks(store ?? new InventorTaskStore(), opts => opts.ExecutionModeSelector = SelectExecutionMode);
}
