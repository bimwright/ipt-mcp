using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text.Json.Serialization;
using System.Threading;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Server.Tools;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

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

    // Wire parameter names that differ from the MCP C# parameter name beyond case/underscore/-Json normalization.
    private static readonly IReadOnlyDictionary<(string Command, string Param), string> WireParamAliases =
        new Dictionary<(string, string), string>
        {
            [("extrude", "distance")] = "distance_mm",
            [("revolve", "angle")] = "angle_deg",
            [("fillet", "radius")] = "radius_mm",
            [("chamfer", "distance")] = "distance_mm",
            [("create_work_plane", "offset")] = "offset_mm",
            [("add_sketch_dimension", "value")] = "value_mm",
            [("send_code", "data")] = "data_json",
        };

    // Flattened DTO parameters: (wireCommand, mcpParamName) -> (wirePrefix, parentRequired).
    private static readonly IReadOnlyDictionary<(string Command, string Param), (string Prefix, bool EnforcePropertyRequired)> FlattenedDtoParams =
        new Dictionary<(string, string), (string, bool)>
        {
            [("hole", "tapped")] = ("tapped_", false),
            [("add_constraint", "a")] = ("a_", true),
            [("add_constraint", "b")] = ("b_", true),
            [("measure_min_distance", "a")] = ("a_", false),
            [("measure_min_distance", "b")] = ("b_", false),
        };

    // Server-synthesized wire keys added before dispatching to the plugin.
    private static readonly IReadOnlyDictionary<string, (string Name, string Type, string Description)[]> ServerWireProperties =
        new Dictionary<string, (string, string, string)[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["report_task_result"] = new[] { ("report_id", "string", "Generated report id saved on the server.") },
            ["run_baked_tool"] = new[] { ("tool_record", "object", "Baked tool definition resolved on the server.") },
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
        var nullability = new NullabilityInfoContext();
        foreach (var type in types)
            foreach (var method in type.GetMethods())
            {
                var attr = method.GetCustomAttribute<McpServerToolAttribute>(); if (attr?.Name == null) continue;
                var rawDescription = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
                var fullDescription = NormalizeFullDescription(rawDescription);
                var description = rawDescription;
                var dot = description.IndexOf(". ", StringComparison.Ordinal);
                if (dot >= 0) description = description.Substring(0, dot + 1);
                if (description.Length > 200) description = description.Substring(0, 197) + "...";
                var name = attr.Name.StartsWith("inventor_", StringComparison.Ordinal) ? attr.Name.Substring(9) : attr.Name;
                catalog.Add(name, new ToolMetadata
                {
                    Name = attr.Name,
                    Toolset = type.GetCustomAttribute<ToolsetAttribute>()?.Name ?? "",
                    Description = description,
                    FullDescriptionEn = fullDescription,
                    ParametersSchema = BuildParametersSchema(method, nullability, name),
                    ReadOnly = attr.ReadOnly,
                    Destructive = attr.Destructive,
                    Idempotent = attr.Idempotent,
                    OpenWorld = attr.OpenWorld
                });
            }
        return catalog;
    }

    internal static IReadOnlyList<ToolMetadata> AllTools()
        => Explicit.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();

    internal static ToolMetadata? ForCommand(string command, int timeout)
    {
        if (!TryResolve(command, out var entry)) return null;
        return new ToolMetadata
        {
            Name = entry.Name,
            Toolset = entry.Toolset,
            Description = entry.Description,
            FullDescriptionEn = entry.FullDescriptionEn,
            ParametersSchema = entry.ParametersSchema,
            TimeoutMs = timeout,
            ReadOnly = entry.ReadOnly,
            Destructive = entry.Destructive,
            Idempotent = entry.Idempotent,
            OpenWorld = entry.OpenWorld
        };
    }

    private static string? NormalizeFullDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var normalized = raw!.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (normalized.Length > 4096)
            normalized = normalized.Substring(0, 4093) + "...";
        return normalized;
    }

    private static string BuildParametersSchema(MethodInfo method, NullabilityInfoContext nullability, string commandName)
    {
        var properties = new JObject();
        var required = new JArray();

        foreach (var param in method.GetParameters())
        {
            var paramType = param.ParameterType;
            if (paramType == typeof(CancellationToken)
                || paramType == typeof(McpServer)
                || string.Equals(paramType.FullName, "ModelContextProtocol.Server.McpServer", StringComparison.Ordinal))
                continue;

            var paramName = param.Name ?? string.Empty;
            if (string.IsNullOrEmpty(paramName)) continue;

            if (FlattenedDtoParams.TryGetValue((commandName, paramName), out var dtoSpec))
            {
                ExpandFlattenedDtoProperties(paramType, dtoSpec.Prefix, dtoSpec.EnforcePropertyRequired, nullability, properties, required);
                continue;
            }

            var wireName = WireParamAliases.TryGetValue((commandName, paramName), out var aliased)
                ? aliased
                : paramName;

            var propSchema = BuildParameterPropertySchema(paramType);
            var desc = param.GetCustomAttribute<DescriptionAttribute>()?.Description;
            if (!string.IsNullOrWhiteSpace(desc))
                propSchema["description"] = desc;

            if (param.HasDefaultValue && param.DefaultValue != null && param.DefaultValue != DBNull.Value)
            {
                var coreType = Nullable.GetUnderlyingType(paramType) ?? paramType;
                propSchema["default"] = coreType.IsEnum
                    ? new JValue(param.DefaultValue.ToString())
                    : JToken.FromObject(param.DefaultValue);
            }

            var isNullableValue = Nullable.GetUnderlyingType(paramType) != null;
            var isNullableRef = !paramType.IsValueType && nullability.Create(param).ReadState == NullabilityState.Nullable;
            if (!param.HasDefaultValue && !param.IsOptional && !isNullableValue && !isNullableRef)
                required.Add(wireName);

            properties[wireName] = propSchema;
        }

        if (ServerWireProperties.TryGetValue(commandName, out var extraProps))
        {
            foreach (var extra in extraProps)
            {
                if (properties[extra.Name] != null) continue;
                properties[extra.Name] = new JObject
                {
                    ["type"] = extra.Type,
                    ["description"] = extra.Description,
                };
            }
        }

        var root = new JObject
        {
            ["type"] = "object",
            ["properties"] = properties,
        };
        if (required.Count > 0)
            root["required"] = required;
        return root.ToString(Formatting.None);
    }

    private static void ExpandFlattenedDtoProperties(
        Type paramType,
        string prefix,
        bool enforcePropertyRequired,
        NullabilityInfoContext nullability,
        JObject properties,
        JArray required)
    {
        var dtoType = Nullable.GetUnderlyingType(paramType) ?? paramType;
        foreach (var prop in dtoType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var jsonName = prop.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? prop.Name;
            var wireName = prefix + jsonName;
            var propSchema = BuildParameterPropertySchema(prop.PropertyType);
            var desc = prop.GetCustomAttribute<DescriptionAttribute>()?.Description;
            if (!string.IsNullOrWhiteSpace(desc))
                propSchema["description"] = desc;

            if (enforcePropertyRequired)
            {
                var isNullableValue = Nullable.GetUnderlyingType(prop.PropertyType) != null;
                var isNullableRef = !prop.PropertyType.IsValueType && nullability.Create(prop).ReadState == NullabilityState.Nullable;
                if (!isNullableValue && !isNullableRef)
                    required.Add(wireName);
            }

            properties[wireName] = propSchema;
        }
    }

    private static JObject BuildParameterPropertySchema(Type paramType)
    {
        var core = Nullable.GetUnderlyingType(paramType) ?? paramType;
        var schema = new JObject();

        if (core.IsEnum)
        {
            schema["type"] = "string";
            schema["enum"] = new JArray(Enum.GetNames(core));
            return schema;
        }

        if (core == typeof(string))
        {
            schema["type"] = "string";
            return schema;
        }

        if (core == typeof(bool))
        {
            schema["type"] = "boolean";
            return schema;
        }

        if (core == typeof(int) || core == typeof(long) || core == typeof(short) || core == typeof(byte)
            || core == typeof(sbyte) || core == typeof(uint) || core == typeof(ulong) || core == typeof(ushort))
        {
            schema["type"] = "integer";
            return schema;
        }

        if (core == typeof(double) || core == typeof(float) || core == typeof(decimal))
        {
            schema["type"] = "number";
            return schema;
        }

        if (core == typeof(JObject))
        {
            schema["type"] = "object";
            return schema;
        }

        if (core == typeof(JArray))
        {
            schema["type"] = "array";
            return schema;
        }

        if (core.IsArray)
        {
            schema["type"] = "array";
            var elem = core.GetElementType();
            if (elem != null)
                schema["items"] = BuildParameterPropertySchema(elem);
            return schema;
        }

        if (core.IsGenericType)
        {
            var enumerable = core.GetInterfaces()
                .Prepend(core)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            if (enumerable != null && core != typeof(string))
            {
                schema["type"] = "array";
                schema["items"] = BuildParameterPropertySchema(enumerable.GetGenericArguments()[0]);
                return schema;
            }
        }

        return schema;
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
