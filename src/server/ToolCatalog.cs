using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Server.Tools;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Server;

[AttributeUsage(AttributeTargets.Class)]
internal sealed class ToolsetAttribute : Attribute
{
    internal string Name { get; }
    public ToolsetAttribute(string name) => Name = name;
}

internal static class ToolCatalog
{
    // Wire command names that differ from the MCP tool name after stripping "inventor_".
    private static readonly IReadOnlyDictionary<string, string> WireCommandAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sheet_fabrication_flat_pattern"] = "flat_pattern",
            ["sheet_fabrication_set_thickness"] = "set_sheet_fabrication_thickness",
        };

    // MCP tools handled solely in the server process (never dispatched as add-in wire commands).
    private static readonly HashSet<string> ServerOnlyTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "list_available_targets",
        "get_current_target",
        "switch_target",
        "get_report_history",
        "save_code_module",
        "list_code_modules",
        "delete_code_module",
        "list_baked_tools",
        "list_bake_suggestions",
        "create_bake_issue_draft",
        "accept_bake_suggestion",
        "dismiss_bake_suggestion",
        "save_skill",
        "delete_skill",
    };

    private static readonly HashSet<string> SendCodeGradeCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "send_code",
        "ilogic_run_snippet",
        "ilogic_upsert_rule",
    };

    private static readonly HashSet<string> ToolBakerWireCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "run_baked_tool",
        "apply_bake",
    };

    private static readonly IReadOnlyDictionary<string, ToolMetadata> Explicit = Build(
        Program.ResolveToolTypesForRegistration(new InventorMcpConfig { EnableSendCode = true, EnableToolBaker = true, Toolsets = { "all" } }));

    private static bool TryResolve(string? command, out ToolMetadata entry)
    {
        entry = null!;
        if (string.IsNullOrWhiteSpace(command)) return false;
        var key = command.Trim();
        if (Explicit.TryGetValue(key, out entry!)) return true;
        return WireCommandAliases.TryGetValue(key, out var canonical)
            && Explicit.TryGetValue(canonical, out entry!);
    }

    internal static bool IsKnownCommand(string? command) => TryResolve(command, out _);

    internal static bool IsReadOnly(string command) => TryResolve(command, out var tool) && tool.ReadOnly;

    internal static IReadOnlyDictionary<string, ToolMetadata> Build(IEnumerable<Type> types)
    {
        var catalog = new Dictionary<string, ToolMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in types)
            foreach (var method in type.GetMethods())
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>(); if (attr?.Name == null) continue;
                var description = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
                var dot = description.IndexOf(". ", StringComparison.Ordinal);
                if (dot >= 0) description = description.Substring(0, dot + 1);
                if (description.Length > 200) description = description.Substring(0, 197) + "...";
                var name = attr.Name.StartsWith("inventor_", StringComparison.Ordinal) ? attr.Name.Substring(9) : attr.Name;
                catalog.Add(name, new ToolMetadata { Name = attr.Name, Toolset = type.GetCustomAttribute<ToolsetAttribute>()?.Name ?? "", Description = description, ReadOnly = attr.ReadOnly, Destructive = attr.Destructive, Idempotent = attr.Idempotent, OpenWorld = attr.OpenWorld });
            }
        return catalog;
    }

    internal static ToolMetadata? ForCommand(string command, int timeout)
    {
        if (!TryResolve(command, out var entry)) return null;
        return new ToolMetadata { Name = entry.Name, Toolset = entry.Toolset, Description = entry.Description, TimeoutMs = timeout, ReadOnly = entry.ReadOnly, Destructive = entry.Destructive, Idempotent = entry.Idempotent, OpenWorld = entry.OpenWorld };
    }

    internal static HashSet<string> ActiveWireCommands(InventorMcpConfig config)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in Program.ResolveToolTypesForRegistration(config))
            foreach (var method in type.GetMethods())
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attr?.Name == null) continue;
                if (config.ReadOnly && !attr.ReadOnly) continue;
                var name = attr.Name.StartsWith("inventor_", StringComparison.Ordinal) ? attr.Name.Substring(9) : attr.Name;
                if (ServerOnlyTools.Contains(name)) continue;
                if (!config.EnableSendCode && SendCodeGradeCommands.Contains(name)) continue;
                if (!config.EnableToolBaker && ToolBakerWireCommands.Contains(name)) continue;
                active.Add(name);
            }
        foreach (var alias in WireCommandAliases)
        {
            if (active.Contains(alias.Value))
                active.Add(alias.Key);
        }
        return active;
    }

    internal static bool IsWireCommandEnabled(string wireCommand, InventorMcpConfig config)
        => !string.IsNullOrWhiteSpace(wireCommand) && ActiveWireCommands(config).Contains(wireCommand.Trim());
}
