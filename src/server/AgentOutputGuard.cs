using System;
using System.Linq;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server;

/// <summary>One policy at the MCP exit, including server-only and validation results.</summary>
internal static class AgentOutputGuard
{
    internal readonly record struct GuardEvaluation(
        CallToolResult Result,
        string Action,
        int OriginalBytes,
        int FinalBytes,
        string? ErrorCode = null,
        string? ErrorMessage = null);

    internal static int Measure(CallToolResult result)
        => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result, McpJsonUtilities.DefaultOptions).Length;

    internal static CallToolResult Apply(string toolName, CallToolResult result, InventorMcpConfig config)
        => Evaluate(toolName, result, config).Result;

    internal static GuardEvaluation Evaluate(string toolName, CallToolResult result, InventorMcpConfig config)
    {
        var command = toolName.StartsWith("inventor_", StringComparison.Ordinal) ? toolName.Substring(9) : toolName;
        var originalBytes = Measure(result);
        var payloadText = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        try
        {
            if (payloadText != null && JObject.Parse(payloadText).Value<bool?>("ok") == false) result.IsError = true;
        }
        catch (JsonReaderException) { }
        var limit = config.EnableOutputGuard ? Math.Min(config.OutputBudgetBytes, config.MaxResponseBytes) : config.MaxResponseBytes;
        var action = "pass";
        if (originalBytes <= limit && config.EnableOutputGuard && originalBytes >= config.OutputWarningBytes)
        {
            var strong = originalBytes > config.OutputStrongWarningBytes;
            action = strong ? "strong_warning" : "warning";
            result.Content = result.Content.Concat(new[] { new TextContentBlock { Text = $"Response size {(strong ? "strong warning" : "warning")}: {originalBytes} UTF-8 bytes. {Bimwright.Ipt.Shared.Contracts.ResponseSizePolicyCatalog.GetNarrowingHint(command)}" } }).ToList();
        }
        var currentBytes = action == "pass" ? originalBytes : Measure(result);
        if (currentBytes <= limit) return new GuardEvaluation(result, action, originalBytes, currentBytes);

        var readOnly = ToolCatalog.IsReadOnly(command);
        JObject? data = null;
        var text = result.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text;
        try { if (text != null) data = JObject.Parse(text); } catch (JsonReaderException) { }
        if (command == "send_code" || command == "run_baked_tool")
        {
            try
            {
                var writer = new Bimwright.Ipt.Shared.Infrastructure.ResponseSpillWriter(
                    System.IO.Path.Combine(config.DataDirectory, "spill"), config.SpillRetentionHours);
                // Decode the outer MCP JSON before masking: escaped quote sequences in
                // content.text must not conceal credentials from the string masker.
                var structured = JToken.Parse(System.Text.Json.JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));
                var serialized = ((JToken)ServerLogger.MaskParams(structured)!).ToString(Formatting.None);
                var path = writer.Write(command + "-response", ".json", serialized);
                var spilled = new JObject {
                    ["ok"] = result.IsError != true,
                    ["mutation_applied"] = JValue.CreateNull(),
                    ["response_file"] = path,
                    ["response_preview"] = Bimwright.Ipt.Shared.Infrastructure.ResponseSpillWriter.TakePreview(serialized, 512, 1024),
                    ["spill_schema"] = new JObject { ["version"] = 1, ["format"] = "application/json", ["type"] = "CallToolResult" },
                    ["readback_required"] = true,
                    ["size_warning"] = "Read response_file for details. Do not re-run this operation to recover output."
                };
                if (command == "send_code" && data?["routing_hint"] is JObject routing)
                    spilled["routing_hint"] = routing.DeepClone();
                if (command == "send_code" && data?["size_hint"] is JValue size)
                    spilled["size_hint"] = size.DeepClone();
                if (command == "send_code" && data?["bake_hint"] is JObject bake)
                    spilled["bake_hint"] = bake.DeepClone();
                var spilledResult = Payload(spilled, result.IsError == true);
                var spilledBytes = Measure(spilledResult);
                if (spilledBytes > limit)
                {
                    foreach (var optionalKey in new[] { "response_preview", "bake_hint", "routing_hint", "size_hint" })
                    {
                        if (spilledBytes <= limit) break;
                        if (spilled.Remove(optionalKey))
                        {
                            spilledResult = Payload(spilled, result.IsError == true);
                            spilledBytes = Measure(spilledResult);
                        }
                    }
                }
                if (spilledBytes <= limit)
                    return new GuardEvaluation(spilledResult, "spilled", originalBytes, spilledBytes);
            }
            catch (System.IO.IOException) { }
            catch (System.UnauthorizedAccessException) { }
        }
        if (readOnly)
        {
            var msg = $"Response {originalBytes} UTF-8 bytes exceeds the {limit}-byte final response budget. {Bimwright.Ipt.Shared.Contracts.ResponseSizePolicyCatalog.GetNarrowingHint(command)} Do not repeat the same unscoped request.";
            var rejected = Payload(new JObject { ["ok"] = false, ["error"] = new JObject {
                ["code"] = "RESPONSE_TOO_LARGE",
                ["message"] = msg
            } }, true);
            return new GuardEvaluation(rejected, "rejected_too_large", originalBytes, Measure(rejected), "RESPONSE_TOO_LARGE", msg);
        }

        // A completed write must never be presented as a rejected, replayable operation.
        var compact = Bimwright.Ipt.Shared.Contracts.ResponseEffectSummary.Compact(data, originalBytes);
        if (command == "send_code" && data?["routing_hint"] is JObject routingHint)
            compact["routing_hint"] = routingHint.DeepClone();
        if (command == "send_code" && data?["size_hint"] is JValue sizeHint)
            compact["size_hint"] = sizeHint.DeepClone();
        if (command == "send_code" && data?["bake_hint"] is JObject bakeHint)
            compact["bake_hint"] = bakeHint.DeepClone();
        if (command == "send_code" || command == "run_baked_tool") compact["mutation_applied"] = JValue.CreateNull();
        var summary = Payload(compact, result.IsError == true || data?.Value<bool?>("ok") == false);
        var summaryBytes = Measure(summary);
        if (summaryBytes <= limit) return new GuardEvaluation(summary, "compacted", originalBytes, summaryBytes);
        compact.Remove("items"); compact.Remove("files"); compact["locators_omitted"] = true;
        summary = Payload(compact, summary.IsError == true);
        summaryBytes = Measure(summary);
        if (summaryBytes <= limit) return new GuardEvaluation(summary, "compacted", originalBytes, summaryBytes);
        // Pathological error objects/locators cannot bypass the independent transport fence.
        var unknown = Payload(new JObject { ["outcome_unknown"] = true, ["response_compacted"] = true,
            ["original_response_bytes"] = originalBytes, ["size_warning"] = "Write outcome needs readback. Do not replay this write." }, result.IsError == true);
        return new GuardEvaluation(unknown, "outcome_unknown", originalBytes, Measure(unknown));
    }

    private static CallToolResult Payload(JObject data, bool error) => new() {
        IsError = error, Content = new[] { new TextContentBlock { Text = data.ToString(Formatting.None) } }
    };
}
