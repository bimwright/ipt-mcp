using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Contracts;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server;

/// <summary>
/// BW-ARGS-001 argument check for <c>tools/call</c>, run before the MCP SDK binds parameters.
/// Missing required arguments are rejected with <c>INVALID_ARGUMENT</c> before reaching the tool.
/// Undeclared top-level keys on non-read-only tools (including tools with null annotations such as
/// <c>inventor_send_code</c>), or keys targeting safety/scope parameters (e.g. <c>dryRun</c>,
/// <c>document</c>, <c>scope</c>) on read-only tools, are also rejected before dispatch so a
/// misspelled preview or scope parameter can never trigger an unintended mutation. Ordinary
/// undeclared keys on read-only tools still execute and attach <c>_ignored_arguments</c> when the
/// response text is a JSON object. Only clipped key names are reported or logged for a rejected
/// call — never raw argument values.
/// </summary>
internal static class ToolArgumentGuard
{
    internal const int MaxKeys = 32;
    internal const int MaxNameLength = 64;

    private static readonly HashSet<string> SafetyOrScopeKeys = new(StringComparer.Ordinal)
    {
        "dryrun",
        "confirm",
        "scope",
        "document",
        "sheet",
        "view",
        "body",
        "limit",
        "maxitems",
        "maxdepth",
        "maxrows",
        "maxpairs",
        "maxresults",
        "maxchars",
        "output",
        "outputpath",
        "offset",
        "rowoffset",
        "selector",
        "seta",
        "setb",
        "occurrences",
        "occurrence",
        "occurrencepath",
        "allowformatupgrade",
        "overwrite",
        "overwriteexisting",
        "rebuild",
        "compileonly",
        "rebind",
        "verify",
        "save",
        "all",
        "allsheets",
        "force",
    };

    /// <summary>
    /// Runs <paramref name="next"/> unless arguments fail BW-ARGS-001 validation.
    /// <c>RejectedArguments</c> is a key-only payload replacing raw arguments in server logs and
    /// activity reports whenever the call was rejected; null otherwise.
    /// </summary>
    internal static async ValueTask<(CallToolResult Result, IDictionary<string, JsonElement>? RejectedArguments)> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken ct)
    {
        if (request.MatchedPrimitive is not McpServerTool tool
            || !TryReadSchema(tool.ProtocolTool.InputSchema, out var properties, out var required, out var extraAllowed))
            return (await next(request, ct), null);

        var name = tool.ProtocolTool.Name;
        var arguments = request.Params?.Arguments;
        var received = arguments?.Keys.ToList() ?? new List<string>();
        var missing = required.Where(key => arguments == null || !arguments.ContainsKey(key)).ToList();
        var unknown = extraAllowed ? new List<string>() : received.Where(key => !properties.ContainsKey(key)).ToList();
        var nestedUnder = unknown.Where(key => arguments != null
            && arguments.TryGetValue(key, out var val)
            && val.ValueKind == JsonValueKind.Object
            && val.EnumerateObject().Any(p => properties.ContainsKey(p.Name))).ToList();

        if (missing.Count > 0)
        {
            return (
                MissingRejection(name, properties, required, missing, unknown, nestedUnder),
                BuildRejectedArguments("missing_required", missing, unknown, received));
        }

        var isReadOnly = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
        var rejectUnknown = unknown.Count > 0 && (!isReadOnly || unknown.Any(key => IsSafetyOrScopeMismatch(key, properties)));
        if (rejectUnknown)
        {
            return (
                UnknownRejection(name, properties, required, unknown, nestedUnder),
                BuildRejectedArguments("unknown_arguments", missing, unknown, received));
        }

        var result = await next(request, ct);
        if (unknown.Count > 0)
        {
            AttachIgnored(result, new JObject
            {
                ["unknown"] = UnknownEntries(unknown, properties),
                ["note"] = IgnoredNote(name, nestedUnder),
            });
        }
        return (result, null);
    }

    private static bool IsSafetyOrScopeMismatch(string key, Dictionary<string, JsonElement> properties)
    {
        if (SafetyOrScopeKeys.Contains(Normalize(key)))
            return true;
        var suggested = Suggest(key, properties);
        return suggested is not null && SafetyOrScopeKeys.Contains(Normalize(suggested));
    }

    private static CallToolResult MissingRejection(string tool, Dictionary<string, JsonElement> properties,
        List<string> required, List<string> missing, List<string> unknown, List<string> nestedUnder)
    {
        var quoted = string.Join(", ", missing.Take(MaxKeys).Select(key => "'" + Clip(key) + "'"));
        var parts = new List<string>
        {
            "Parameter validation failed: required "
            + (missing.Count == 1 ? $"field {quoted} is missing" : $"fields {quoted} are missing")
            + $" for {tool}.",
            $"Add {quoted} to the arguments of {tool}.",
        };
        AppendSuggestions(parts, unknown, properties, nestedUnder);
        parts.Add("Argument names are case-sensitive.");
        return BuildErrorResult(string.Join(" ", parts), properties, required, missing, unknown);
    }

    private static CallToolResult UnknownRejection(string tool, Dictionary<string, JsonElement> properties,
        List<string> required, List<string> unknown, List<string> nestedUnder)
    {
        var quoted = string.Join(", ", unknown.Take(MaxKeys).Select(key => "'" + Clip(key) + "'"));
        var parts = new List<string>
        {
            "Parameter validation failed: unknown "
            + (unknown.Count == 1 ? $"field {quoted} is not a parameter of {tool}." : $"fields {quoted} are not parameters of {tool}."),
        };
        var before = parts.Count;
        AppendSuggestions(parts, unknown, properties, nestedUnder);
        if (parts.Count == before)
            parts.Add($"Remove {quoted} and retry with exact parameter names declared for {tool}.");
        parts.Add("Argument names are case-sensitive.");
        return BuildErrorResult(string.Join(" ", parts), properties, required, new List<string>(), unknown);
    }

    private static void AppendSuggestions(List<string> parts, List<string> unknown,
        Dictionary<string, JsonElement> properties, List<string> nestedUnder)
    {
        foreach (var key in unknown.Take(MaxKeys))
        {
            var suggested = Suggest(key, properties);
            if (suggested is not null)
                parts.Add($"Rename '{Clip(key)}' to '{suggested}'.");
        }
        foreach (var key in nestedUnder.Take(MaxKeys))
            parts.Add($"Move the parameters nested under '{Clip(key)}' to the top level of arguments.");
    }

    private static CallToolResult BuildErrorResult(string message, Dictionary<string, JsonElement> properties,
        List<string> required, List<string> missing, List<string> unknown)
    {
        var body = new JObject
        {
            ["ok"] = false,
            ["error"] = new JObject
            {
                ["code"] = InventorErrorCodes.INVALID_ARGUMENT,
                ["message"] = message,
            },
            ["data"] = new JObject
            {
                ["missing"] = Names(missing),
                ["unknown"] = Names(unknown),
                ["did_you_mean"] = DidYouMean(unknown, properties),
                ["expected_parameters"] = new JArray(properties.Take(MaxKeys).Select(p => new JObject
                {
                    ["name"] = Clip(p.Key),
                    ["type"] = TypeOf(p.Value),
                    ["required"] = required.Contains(p.Key),
                })),
            },
        };
        return new CallToolResult
        {
            Content = new[] { new TextContentBlock { Text = body.ToString(Formatting.None) } },
            IsError = true,
        };
    }

    private static IDictionary<string, JsonElement> BuildRejectedArguments(
        string reason, List<string> missing, List<string> unknown, List<string> received)
    {
        var payload = new JObject
        {
            ["rejected"] = true,
            ["reason"] = reason,
            ["missing"] = Names(missing),
            ["unknown"] = Names(unknown),
            ["received_keys"] = Names(received),
        };
        using var doc = JsonDocument.Parse(payload.ToString(Formatting.None));
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
            dict[prop.Name] = prop.Value.Clone();
        return dict;
    }

    private static string IgnoredNote(string tool, List<string> nestedUnder)
    {
        var note = $"These keys are not parameters of {tool} and were ignored; the call ran without them. "
            + "Argument names are case-sensitive.";
        return nestedUnder.Count == 0
            ? note
            : note + " Parameters appear to be nested under "
              + string.Join(", ", nestedUnder.Take(MaxKeys).Select(key => "'" + Clip(key) + "'")) + ".";
    }

    private static void AttachIgnored(CallToolResult result, JObject ignored)
    {
        var block = result?.Content?.OfType<TextContentBlock>().FirstOrDefault();
        if (block is null || string.IsNullOrWhiteSpace(block.Text)) return;
        try
        {
            if (JToken.Parse(block.Text) is JObject data)
            {
                data["_ignored_arguments"] = ignored;
                block.Text = data.ToString(Formatting.None);
            }
        }
        catch (JsonReaderException) { }
    }

    private static JObject DidYouMean(List<string> unknown, Dictionary<string, JsonElement> properties)
    {
        var map = new JObject();
        foreach (var key in unknown.Take(MaxKeys))
        {
            var target = Suggest(key, properties);
            if (target is not null)
                map[Clip(key)] = target;
        }
        return map;
    }

    private static JArray UnknownEntries(List<string> unknown, Dictionary<string, JsonElement> properties)
        => new(unknown.Take(MaxKeys).Select(key =>
        {
            var entry = new JObject { ["key"] = Clip(key) };
            var target = Suggest(key, properties);
            if (target is not null) entry["did_you_mean"] = target;
            return entry;
        }));

    // Matches after removing '_'/'-'/whitespace and ignoring case (dryRun -> dry_run, " output " -> output).
    private static string? Suggest(string key, Dictionary<string, JsonElement> properties)
    {
        var normalized = Normalize(key);
        if (normalized.Length == 0) return null;
        var match = properties.Keys.FirstOrDefault(p => Normalize(p) == normalized);
        return match is null ? null : Clip(match);
    }

    private static string Normalize(string key)
    {
        var sb = new System.Text.StringBuilder(key.Length);
        foreach (var ch in key)
        {
            if (ch != '_' && ch != '-' && !char.IsWhiteSpace(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static JArray Names(IEnumerable<string> keys) => new(keys.Take(MaxKeys).Select(Clip));

    private static string Clip(string key) => key.Length > MaxNameLength ? key.Substring(0, MaxNameLength) : key;

    private static string TypeOf(JsonElement property)
    {
        if (!property.TryGetProperty("type", out var type)) return "any";
        return type.ValueKind == JsonValueKind.Array
            ? string.Join("|", type.EnumerateArray().Select(t => t.GetString()))
            : type.GetString() ?? "any";
    }

    /// <summary>
    /// Reads object schemas both with declared <c>properties</c> and 0-parameter object schemas
    /// (<c>"type":"object"</c> without <c>"properties"</c>, treated as an empty property map so
    /// unknown keys on 0-parameter tools are caught too).
    /// </summary>
    private static bool TryReadSchema(JsonElement schema, out Dictionary<string, JsonElement> properties,
        out List<string> required, out bool extraAllowed)
    {
        properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        required = new List<string>();
        extraAllowed = false;
        if (schema.ValueKind != JsonValueKind.Object)
            return false;

        var hasProperties = schema.TryGetProperty("properties", out var declared) && declared.ValueKind == JsonValueKind.Object;
        var isObjectType = schema.TryGetProperty("type", out var typeEl)
            && typeEl.ValueKind == JsonValueKind.String
            && string.Equals(typeEl.GetString(), "object", StringComparison.Ordinal);
        if (!hasProperties && !isObjectType)
            return false;

        if (hasProperties)
        {
            foreach (var property in declared.EnumerateObject())
                properties[property.Name] = property.Value;
        }
        if (schema.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array)
            required.AddRange(list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!));
        if (schema.TryGetProperty("additionalProperties", out var extra) && extra.ValueKind != JsonValueKind.False)
            extraAllowed = true;
        return true;
    }
}
