using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Security;

namespace Bimwright.Ipt.Shared.Infrastructure;

/// <summary>
/// Routes a deserialized <see cref="InventorCommandEnvelope"/> to its handler, enforcing
/// read-only mode, the <c>send_code</c> kill-switch gate, and the response-size guard, and
/// sanitizing any handler exception into an <c>API_ERROR</c>. Ported from nwd's CommandDispatcher.
/// </summary>
public sealed class CommandDispatcher
{
    private readonly IReadOnlyDictionary<string, IInventorCommand> _commands;
    private readonly int _maxResponseBytes;

    public CommandDispatcher(IReadOnlyDictionary<string, IInventorCommand> commands, int maxResponseBytes)
    {
        var map = new Dictionary<string, IInventorCommand>(StringComparer.Ordinal);
        if (commands != null)
        {
            foreach (var kv in commands)
                map[kv.Key] = kv.Value;
        }
        _commands = map;
        _maxResponseBytes = maxResponseBytes;
    }

    /// <summary>The registered command map, so the entrypoint can pass it into the context.</summary>
    public IReadOnlyDictionary<string, IInventorCommand> Commands => _commands;

    /// <summary>Commands that execute arbitrary caller source in the host; all ride the send-code gate.</summary>
    private static readonly HashSet<string> SendCodeGradeCommands =
        new(StringComparer.OrdinalIgnoreCase) { "send_code", "ilogic_run_snippet", "ilogic_upsert_rule" };

    /// <summary>Commands that compile or execute ToolBaker artifacts; all ride the ToolBaker gate.</summary>
    private static readonly HashSet<string> ToolBakerCommands =
        new(StringComparer.OrdinalIgnoreCase) { "run_baked_tool", "apply_bake" };

    public static bool IsSendCodeGradeCommand(string? command)
        => !string.IsNullOrWhiteSpace(command) && SendCodeGradeCommands.Contains(command!.Trim());

    public static bool IsToolBakerCommand(string? command)
        => !string.IsNullOrWhiteSpace(command) && ToolBakerCommands.Contains(command!.Trim());

    public InventorCommandResult Dispatch(InventorCommandContext ctx, InventorCommandEnvelope env)
    {
        var started = Stopwatch.StartNew();
        var meta = new InventorResponseMeta { TargetId = ctx.TargetId, InventorYear = ctx.InventorYear == 0 ? null : ctx.InventorYear };

        if (IsSendCodeGradeCommand(env.Command) && !ctx.EnableSendCode)
            return InventorCommandResult.Fail(env.Id, InventorErrorCodes.SEND_CODE_DISABLED,
                $"{env.Command} is disabled (server --disable-send-code or add-in BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE).", meta);

        if (IsToolBakerCommand(env.Command) && !ctx.EnableToolBaker)
            return InventorCommandResult.Fail(env.Id, InventorErrorCodes.TOOLBAKER_DISABLED,
                $"{env.Command} is disabled because ToolBaker is disabled.", meta);

        if (string.IsNullOrEmpty(env.Command) || !_commands.TryGetValue(env.Command!, out var cmd))
            return InventorCommandResult.Fail(env.Id, InventorErrorCodes.INVALID_ARGUMENT, $"unknown command: {env.Command}", meta);

        if (!cmd.IsReadOnly && ctx.ReadOnly)
            return InventorCommandResult.Fail(env.Id, InventorErrorCodes.READ_ONLY, $"{env.Command} is a write command and the server is read-only", meta);

        try
        {
            var result = cmd.Execute(ctx, env.Params ?? new JObject());
            Normalize(env, ctx, result, started);
            if (DrawingInput.Commands.Contains(env.Command!)) DrawingResponsePolicy.NormalizeOutcome(result);
            SanitizeResult(result);

            // Independent add-in transport fence. Agent policy runs once at the MCP exit.
            var serialized = JsonConvert.SerializeObject(result);
            if (!ResponseSizeGuard.Check(serialized, _maxResponseBytes, out var sizeError))
            {
                if (!cmd.IsReadOnly)
                {
                    result.Data = ResponseEffectSummary.Compact(result.Data as JObject, System.Text.Encoding.UTF8.GetByteCount(serialized));
                    if (result.Data is JObject compact) { compact.Remove("items"); compact.Remove("files"); compact["locators_omitted"] = true; }
                    if (ResponseSizeGuard.Check(JsonConvert.SerializeObject(result), _maxResponseBytes, out _)) return result;
                }
                return InventorCommandResult.Fail(env.Id, sizeError!.Code, sizeError.Message, result.Meta);
            }
            return result;
        }
        catch (Exception ex)
        {
            return InventorCommandResult.Fail(env.Id, InventorErrorCodes.API_ERROR, ErrorSanitizer.Sanitize(ex), meta);
        }
    }

    private static void Normalize(InventorCommandEnvelope env, InventorCommandContext ctx, InventorCommandResult result, Stopwatch started)
    {
        result.Id = env.Id;
        result.Meta.TargetId ??= ctx.TargetId;
        result.Meta.InventorYear ??= ctx.InventorYear == 0 ? null : ctx.InventorYear;
        result.Meta.ReadOnlyEnforced ??= ctx.ReadOnly;
        result.Meta.DurationMs = started.ElapsedMilliseconds;
    }

    private static void SanitizeResult(InventorCommandResult result)
    {
        if (result.Error is not null)
            result.Error.Message = ErrorSanitizer.Sanitize(result.Error.Message);

        if (result.Data is JObject obj)
            ErrorSanitizer.SanitizeErrorFields(obj);
    }
}
