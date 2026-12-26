using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Bimwright.Ipt.Shared.Security;
using Bimwright.Ipt.Shared.Logging;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Opt-in JSONL of add-in round-trips and server-only tools. The runtime layout chooses
/// the path; BIMWRIGHT_INVENTOR_CALL_LOG can override it. Params are masked before storing — keys named like
/// tokens/passwords/secrets are replaced with "***" and every string value passes through
/// <see cref="Bimwright.Ipt.Shared.Security.SecretMasker"/>. Code bodies become length/hash metadata. The
/// finish line keeps <c>success</c> at envelope level and adds the script-level outcome
/// (<c>data_ok</c>/<c>data_error</c>/<c>stdout_bytes</c>), response size, add-in duration and
/// target, and the returned data as <c>result</c> (masked, capped at 64 KiB); those keys are always present (null when n/a),
/// with error strings masked too. Server-only tools are journaled by the call-tool filter via <see cref="LogServerOnlyCall"/>.
/// </summary>
internal static class ServerLogger
{
    internal const string LogPathEnvVar = "BIMWRIGHT_INVENTOR_CALL_LOG";
    internal const int MaxDataErrorChars = 300;

    internal static readonly string SessionId = BuildSessionId(DateTime.UtcNow, Environment.ProcessId);

    private static string LogPath;
    internal static bool Enabled { get; private set; }
    internal static void Configure(bool enabled, string? path = null)
    {
        Enabled = enabled;
        if (path != null) LogPath = path;
    }
    internal static void RunMaintenance()
    {
        try { BoundedLogFile.Maintain(LogPath); }
        catch { } // Maintenance remains best effort even when call logging is disabled.
    }

    // Journal v3: the MCP client that drives this server (from `initialize.clientInfo`), so journal
    // analysis can tell channels apart without the "<=2 calls per session" heuristic. Set once by
    // the call-tool filter in Program; null until the first tool call.
    private static string? _clientName;
    private static string? _clientVersion;

    internal static string? ClientName => _clientName;
    internal static string? ClientVersion => _clientVersion;

    internal static void SetClient(string? name, string? version)
    {
        _clientName = string.IsNullOrWhiteSpace(name) ? null : name;
        _clientVersion = string.IsNullOrWhiteSpace(version) ? null : version;
    }

    static ServerLogger()
    {
        LogPath = ResolveLogPath(Environment.GetEnvironmentVariable(LogPathEnvVar));

    }

    public static void LogStart(string requestId, string toolName, object? parameters)
    {
        try
        {
            WriteEntry(new
            {
                timestamp = DateTime.UtcNow.ToString("o"),
                session_id = SessionId,
                request_id = requestId,
                parent_request_id = ParentRequestId.Value,
                tool = toolName,
                phase = "start",
                client_name = _clientName,
                client_version = _clientVersion,
                @params = parameters is null ? null : CapResult(parameters as JToken ?? JToken.FromObject(parameters))
            });
        }
        catch
        {
            // Logging must never break a CAD call.
        }
    }

    public static void LogFinish(string requestId, string toolName, bool success, long durationMs, string? errorMsg = null,
        string? errorCode = null, string? targetId = null, long? responseBytes = null, long? pluginDurationMs = null,
        JToken? data = null, bool? pluginOk = null)
    {
        try
        {
            var parentId = ParentRequestId.Value;
            // Inside an MCP call-tool filter, defer the top-level finish record until AgentOutputGuard
            // produces the final client-visible outcome; nested helper calls (e.g. document_target inside
            // inventor_switch_target) flush immediately with parent_request_id set.
            if (parentId is null && ActiveCall.Value is { } call && call.DeferredFinish is null)
            {
                call.Journaled = true;
                call.DeferredFinish = new PendingFinish(requestId, toolName, success, durationMs, errorMsg, errorCode,
                    targetId, responseBytes, pluginDurationMs, data, pluginOk);
                return;
            }
            WriteEntry(BuildFinishEntry(SessionId, requestId, toolName, success, durationMs, errorMsg, errorCode,
                targetId, responseBytes, pluginDurationMs, data, parentId, pluginOk,
                pluginResponseBytes: pluginOk.HasValue ? responseBytes : null, guardAction: null));
        }
        catch
        {
        }
    }

    /// <summary>
    /// Finalizes the call-tool filter's journal entry AFTER <see cref="AgentOutputGuard"/> has produced
    /// the final client-visible response, preserving raw add-in outcome/size separately from guard rejections.
    /// </summary>
    internal static void CompleteCall(CallContext call, string toolName,
        IDictionary<string, System.Text.Json.JsonElement>? arguments,
        AgentOutputGuard.GuardEvaluation? guard,
        ModelContextProtocol.Protocol.CallToolResult? result,
        string? thrown, long totalDurationMs)
    {
        try
        {
            if (call.DeferredFinish is { } pending)
            {
                var finalSuccess = pending.Success;
                var finalError = pending.Error;
                var finalErrorCode = pending.ErrorCode;
                var finalData = pending.Data;
                var finalBytes = guard?.FinalBytes ?? pending.ResponseBytes;
                var pluginBytes = pending.PluginOk.HasValue ? pending.ResponseBytes : null;

                if (thrown is not null)
                {
                    finalSuccess = false;
                    finalError ??= thrown;
                }
                else if (guard is { Action: "rejected_too_large" } rejected)
                {
                    finalSuccess = false;
                    finalErrorCode = rejected.ErrorCode;
                    finalError = rejected.ErrorMessage;
                    finalData = ParseResultText(result) ?? finalData;
                }
                else if (guard is { Action: "spilled" or "compacted" or "outcome_unknown" })
                {
                    finalData = ParseResultText(result) ?? finalData;
                }

                WriteEntry(BuildFinishEntry(
                    SessionId,
                    pending.RequestId,
                    pending.Tool,
                    finalSuccess,
                    Math.Max(totalDurationMs, pending.DurationMs),
                    finalError,
                    finalErrorCode,
                    pending.TargetId,
                    finalBytes,
                    pending.PluginDurationMs,
                    finalData,
                    parentRequestId: null,
                    pluginOk: pending.PluginOk,
                    pluginResponseBytes: pluginBytes,
                    guardAction: guard?.Action));
                return;
            }

            if (!call.Journaled)
                LogServerOnlyCall(toolName, arguments, result, thrown, totalDurationMs, guard?.Action, guard?.FinalBytes);
        }
        catch
        {
            // Logging must never break a call.
        }
    }

    /// <summary>
    /// Start + finish lines for a tool answered by the server alone. The result is the tool's text
    /// content (parsed as JSON when it is JSON); success is false when the tool reported an error.
    /// </summary>
    public static void LogServerOnlyCall(string toolName, IDictionary<string, System.Text.Json.JsonElement>? arguments,
        ModelContextProtocol.Protocol.CallToolResult? result, string? thrown, long durationMs,
        string? guardAction = null, long? finalBytes = null)
    {
        try
        {
            var requestId = Guid.NewGuid().ToString("N");
            JObject? args = arguments is null ? null : JObject.Parse(System.Text.Json.JsonSerializer.Serialize(arguments));
            LogStart(requestId, toolName, args);

            var data = ParseResultText(result, out var text);
            var obj = data as JObject;
            var (error, errorCode) = thrown is null ? ServerOnlyError(obj) : (thrown, null);
            var reportedFailure = obj != null
                && ((obj["ok"] is { Type: JTokenType.Boolean } okToken && !okToken.Value<bool>())
                    || obj["error"] is { Type: not JTokenType.Null });
            var ok = thrown is null && result?.IsError != true && !reportedFailure;
            var bytes = finalBytes ?? (text is null ? null : (long?)Encoding.UTF8.GetByteCount(text));
            WriteEntry(BuildFinishEntry(SessionId, requestId, toolName, ok, durationMs, ok ? null : error,
                ok ? null : errorCode, null, bytes, null, data,
                parentRequestId: ParentRequestId.Value, pluginOk: null, pluginResponseBytes: null, guardAction: guardAction));
        }
        catch
        {
            // Logging must never break a call.
        }
    }

    private static JToken? ParseResultText(ModelContextProtocol.Protocol.CallToolResult? result)
        => ParseResultText(result, out _);

    private static JToken? ParseResultText(ModelContextProtocol.Protocol.CallToolResult? result, out string? text)
    {
        text = result?.Content?.OfType<ModelContextProtocol.Protocol.TextContentBlock>().FirstOrDefault()?.Text;
        if (text is null) return null;
        try { return JToken.Parse(text); }
        catch (JsonException) { return new JValue(text); }
    }

    /// <summary>
    /// Error text and code of a server-only tool result: <c>{"error":{"code","message"}}</c>,
    /// <c>{"error":"…","error_code":"…"}</c> or <c>{"error_code","message"}</c>.
    /// </summary>
    internal static (string? error, string? errorCode) ServerOnlyError(JObject? obj)
    {
        if (obj is null) return (null, null);
        if (obj["error"] is JObject err)
            return ((string?)err["message"] ?? err.ToString(Formatting.None),
                err["code"]?.Type == JTokenType.String ? (string?)err["code"] : null);
        var code = obj["error_code"]?.Type == JTokenType.String ? (string?)obj["error_code"] : null;
        var text = obj["error"] is { Type: not JTokenType.Null } e
            ? (e.Type == JTokenType.String ? (string?)e : e.ToString(Formatting.None))
            : code is null ? null : (string?)obj["message"];
        return (text, code);
    }

    internal static string BuildSessionId(DateTime startUtc, int processId) =>
        "server-" + startUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)
                  + "-" + processId.ToString(CultureInfo.InvariantCulture);

    internal static string ResolveLogPath(string? envOverride) =>
        string.IsNullOrWhiteSpace(envOverride)
            ? ServerLayout.ForCurrentUser().GatewayLogPath
            : envOverride;

    internal static string? TruncateError(string? s, int max = MaxDataErrorChars) =>
        s is null || s.Length <= max ? s : s.Substring(0, max);

    /// <summary>
    /// Deep-masks a params payload for journaling: the structure is preserved (replay/debugging
    /// still sees the real keys) but secret material never reaches disk. Keys whose name looks
    /// like a credential get their whole value replaced; every other string value goes through
    /// <see cref="SecretMasker.Mask"/> so code bodies and ad-hoc fields are still swept.
    /// </summary>
    internal static object? MaskParams(object? parameters)
    {
        if (parameters is null) return null;
        var token = parameters as JToken ?? JToken.FromObject(parameters);
        var masked = token.DeepClone();
        MaskToken(masked);
        return masked;
    }

    // Key names that always carry credentials — matched case-insensitively, value replaced wholesale.
    private static readonly IReadOnlySet<string> SensitiveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "auth_token", "access_token", "refresh_token", "id_token",
        "api_key", "apikey", "client_secret",
        "password", "passwd", "pwd", "secret", "token", "authorization",
    };

    private static void MaskToken(JToken token)
    {
        switch (token)
        {
            case JObject obj:
                // {"error":{"code":"INVALID_ARGUMENT",...}} carries an error code, not a script body.
                var isError = obj.Parent is JProperty { Name: "error" };
                foreach (var prop in obj.Properties().ToArray())
                {
                    if (!isError && (prop.Name == "code" || prop.Name == "source_code") && prop.Value.Type == JTokenType.String)
                    {
                        var body = prop.Value.Value<string>() ?? "";
                        prop.Value = new JObject { ["length"] = body.Length, ["sha256"] = Bimwright.Ipt.Shared.Contracts.SendCodeSource.Hash(body) };
                    }
                    else if (SensitiveKeys.Contains(prop.Name))
                        prop.Value = new JValue("***");
                    else
                        MaskToken(prop.Value);
                }
                break;
            case JArray arr:
                foreach (var item in arr)
                    MaskToken(item);
                break;
            case JValue { Type: JTokenType.String } jv:
                jv.Value = SecretMasker.Mask((string?)jv.Value);
                break;
        }
    }

    /// <summary>
    /// Script-level outcome of send_code / run_baked_tool payloads: <c>ok</c> only when it is a JSON
    /// boolean, <c>error</c> (truncated) and <c>stdout</c> byte count only when they are strings.
    /// </summary>
    internal static (bool? ok, string? error, int? stdoutBytes) ExtractDataOutcome(JToken? data)
    {
        if (data is not JObject obj) return (null, null, null);

        bool? ok = obj["ok"] is { Type: JTokenType.Boolean } okToken ? okToken.Value<bool>() : null;
        string? error = obj["error"] is { Type: JTokenType.String } errorToken
            ? TruncateError(errorToken.Value<string>())
            : null;
        int? stdoutBytes = obj["stdout"] is { Type: JTokenType.String } stdoutToken
            ? Encoding.UTF8.GetByteCount(stdoutToken.Value<string>()!)
            : null;
        return (ok, error, stdoutBytes);
    }

    internal static JObject BuildFinishEntry(string sessionId, string requestId, string tool, bool success,
        long durationMs, string? error, string? errorCode, string? targetId, long? responseBytes,
        long? pluginDurationMs, JToken? data, string? parentRequestId = null, bool? pluginOk = null,
        long? pluginResponseBytes = null, string? guardAction = null)
    {
        var (dataOk, dataError, stdoutBytes) = ExtractDataOutcome(data);
        return new JObject
        {
            ["timestamp"] = DateTime.UtcNow.ToString("o"),
            ["session_id"] = sessionId,
            ["request_id"] = requestId,
            ["parent_request_id"] = NullableString(parentRequestId),
            ["tool"] = tool,
            ["phase"] = "finish",
            ["success"] = success,
            ["duration_ms"] = durationMs,
            ["error"] = NullableString(SanitizeOrNull(error)),
            ["error_code"] = NullableString(errorCode),
            ["target_id"] = NullableString(targetId),
            ["response_bytes"] = responseBytes,
            ["plugin_ok"] = pluginOk,
            ["plugin_response_bytes"] = pluginResponseBytes,
            ["plugin_duration_ms"] = pluginDurationMs,
            ["guard_action"] = NullableString(guardAction),
            ["data_ok"] = dataOk,
            ["data_error"] = NullableString(SanitizeOrNull(dataError)),
            ["stdout_bytes"] = stdoutBytes,
            ["client_name"] = NullableString(_clientName),
            ["client_version"] = NullableString(_clientVersion),
            ["result"] = CapResult(data),
        };
    }

    internal const int MaxResultChars = 64 * 1024;

    /// <summary>
    /// The tool's returned data for the journal: masked like params; above <see cref="MaxResultChars"/>
    /// serialized characters it is kept as a truncated string prefix (spilled payloads already carry
    /// their file path inline). Null when there is no data.
    /// </summary>
    internal static JToken CapResult(JToken? data)
    {
        if (data is null || data.Type == JTokenType.Null) return JValue.CreateNull();
        var masked = data.DeepClone();
        MaskToken(masked);
        var text = masked.ToString(Formatting.None);
        if (text.Length <= MaxResultChars) return masked;
        return new JObject { ["truncated"] = true, ["chars"] = text.Length, ["head"] = text.Substring(0, MaxResultChars) };
    }

    internal sealed record PendingFinish(
        string RequestId,
        string Tool,
        bool Success,
        long DurationMs,
        string? Error,
        string? ErrorCode,
        string? TargetId,
        long? ResponseBytes,
        long? PluginDurationMs,
        JToken? Data,
        bool? PluginOk);

    internal sealed class CallContext : IDisposable
    {
        private readonly CallContext? _previous;
        internal CallContext(CallContext? previous) => _previous = previous;
        internal bool Journaled { get; set; }
        internal PendingFinish? DeferredFinish { get; set; }
        public void Dispose() => ActiveCall.Value = _previous;
    }

    private sealed class ParentRequestScope : IDisposable
    {
        private readonly string? _previous;
        internal ParentRequestScope(string? previous) => _previous = previous;
        public void Dispose() => ParentRequestId.Value = _previous;
    }

    // Set by the call-tool filter for each MCP call so top-level finish entries wait for
    // AgentOutputGuard and server-only tools that never reach the add-in are journaled once.
    private static readonly System.Threading.AsyncLocal<CallContext?> ActiveCall = new();
    private static readonly System.Threading.AsyncLocal<string?> ParentRequestId = new();

    internal static CallContext BeginCall()
    {
        var scope = new CallContext(ActiveCall.Value);
        ActiveCall.Value = scope;
        return scope;
    }

    internal static IDisposable BeginParentRequest(string requestId)
    {
        var previous = ParentRequestId.Value;
        ParentRequestId.Value = requestId;
        return new ParentRequestScope(previous);
    }

    private static void MarkJournaled()
    {
        if (ActiveCall.Value is { } call) call.Journaled = true;
    }

    // ErrorSanitizer turns null into "" — keep null as null so the stable-key contract holds.
    private static string? SanitizeOrNull(string? value) => value is null ? null : ErrorSanitizer.Sanitize(value);

    // A null string converts to a JValue typed String; emit a real JSON null token instead.
    private static JToken NullableString(string? value) => value is null ? JValue.CreateNull() : new JValue(value);

    private static void WriteEntry(object entry)
    {
        MarkJournaled();
        if (!Enabled) return;
        var line = JsonConvert.SerializeObject(entry, Formatting.None);
        BoundedLogFile.Append(LogPath, line);
    }
}
