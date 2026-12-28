using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bimwright.Ipt.Shared.Logging;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Deduplicates session/client capability observations per server instance so <c>ipt-mcp.log</c>
/// records protocol version, client identity, transport, and advertised MCP capabilities
/// without spamming repeated tool calls or leaking memory.
/// </summary>
internal sealed class McpSessionObserver
{
    private const int MaxSessions = 256;
    private readonly string _transport;
    private readonly ConcurrentDictionary<string, int> _seenFlags = new(StringComparer.Ordinal);

    internal McpSessionObserver(string transport = "stdio")
    {
        _transport = McpFeatureLogging.FormatToken(transport);
    }

    internal void Observe(McpServer? server, JsonRpcRequest? jsonRpcRequest)
    {
        var protocol = McpFeatureLogging.ResolveProtocolVersion(server, jsonRpcRequest);
        var client = McpFeatureLogging.ResolveClientName(server, jsonRpcRequest);
        var session = McpFeatureLogging.FormatToken(server?.SessionId ?? _transport);
        var hasTasks = McpFeatureLogging.HasExtension(server, jsonRpcRequest, McpFeatureLogging.TasksExtensionId);
        var hasSkills = McpFeatureLogging.HasExtension(server, jsonRpcRequest, McpFeatureLogging.SkillsExtensionId);
        var hasElicitation = McpFeatureLogging.HasElicitation(server, jsonRpcRequest);

        var sessionKey = string.Concat(session, "|", _transport, "|", protocol, "|", client);
        var observedBits = (hasTasks ? 1 : 0) | (hasSkills ? 2 : 0) | (hasElicitation ? 4 : 0);

        // Merge capabilities per session, only ever adding: a later request that omits an extension the
        // session advertised before (tools/call without skills after tools/list with them) must not log a
        // contradictory downgrade line (rvt-mcp parity).
        while (true)
        {
            if (_seenFlags.TryGetValue(sessionKey, out var existing))
            {
                var merged = existing | observedBits;
                if (merged == existing)
                    return;
                if (!_seenFlags.TryUpdate(sessionKey, merged, existing))
                    continue;

                McpFeatureLogging.Write("McpSession", McpFeatureLogging.FormatSessionCapabilities(
                    _transport, protocol, client,
                    (merged & 1) != 0, (merged & 2) != 0, (merged & 4) != 0,
                    session, DateTimeOffset.UtcNow));
                return;
            }

            if (_seenFlags.Count >= MaxSessions)
                return;

            if (_seenFlags.TryAdd(sessionKey, observedBits))
            {
                McpFeatureLogging.Write("McpSession", McpFeatureLogging.FormatSessionCapabilities(
                    _transport, protocol, client, hasTasks, hasSkills, hasElicitation, session, DateTimeOffset.UtcNow));
                return;
            }
        }
    }
}

/// <summary>
/// Passive server-side logging for MCP 2026-07-28 adoption measurement (BW-MCP-UPGRADE-001: SKILL-PROMPT-LOG, §12):
/// session capabilities, prompts/get, skills/list+get+read, inventor_get_workflow, and MCP Tasks opt-in/lifecycle.
/// Writes bounded, redacted lines to <c>ipt-mcp.log</c> inside the gateway data directory (never touches real user
/// storage when isolated via <c>--local-app-data</c> or <see cref="LogPathOverride"/>).
/// </summary>
internal static class McpFeatureLogging
{
    internal const string TasksExtensionId = "io.modelcontextprotocol/tasks";
    internal const string SkillsExtensionId = "io.modelcontextprotocol/skills";
    internal const string LogFileName = "ipt-mcp.log";
    private const int MaxTokenLength = 64;
    private static readonly Regex SafeKeyPattern = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex CredentialTokenPattern = new(
        @"(?i)\b(?:bearer\s+\S+|(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization)\s*[:=]\s*\S+)",
        RegexOptions.Compiled);
    private static readonly int Pid = Environment.ProcessId;

    private static volatile string _logPath = Path.Combine(ServerLayout.ForCurrentUser().DataRoot, LogFileName);

    /// <summary>Test/runtime override for the feature log path.</summary>
    internal static string? LogPathOverride { get; set; }

    internal static string LogPath => LogPathOverride ?? _logPath;

    internal static void Configure(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _logPath = path;
    }

    internal static void RunMaintenance()
    {
        try { BoundedLogFile.Maintain(LogPath); }
        catch { /* Maintenance is best effort and never blocks startup. */ }
    }

    internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, McpSessionObserver observer)
        => mcp.WithRequestFilters(filters =>
        {
            filters.AddListToolsFilter(next => async (request, ct) =>
            {
                observer.Observe(request.Server, request.JsonRpcRequest);
                return await next(request, ct);
            });
            filters.AddCallToolFilter(next => async (request, ct) =>
            {
                observer.Observe(request.Server, request.JsonRpcRequest);
                return await next(request, ct);
            });
            filters.AddGetPromptFilter(next => async (request, ct) =>
            {
                observer.Observe(request.Server, request.JsonRpcRequest);
                // SKILL-PROMPT-LOG: log the prompt name once without inspecting prompt arguments.
                LogPromptGet(request.Params?.Name, request.Server?.SessionId ?? "stdio", request.Server?.ClientInfo?.Name);
                return await next(request, ct);
            });
        });

    internal static string FormatToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "(unknown)";

        var trimmed = CredentialTokenPattern.Replace(value.Trim(), "***");
        var sb = new StringBuilder(Math.Min(trimmed.Length, MaxTokenLength));
        foreach (var ch in trimmed)
        {
            if (sb.Length >= MaxTokenLength)
                break;
            sb.Append(char.IsWhiteSpace(ch) || char.IsControl(ch) ? '_' : ch);
        }
        return sb.Length == 0 ? "(unknown)" : sb.ToString();
    }

    internal static string FormatTaskId(string? taskId)
        => !string.IsNullOrEmpty(taskId) && SafeKeyPattern.IsMatch(taskId) ? taskId : "(unknown)";

    internal static string ResolveProtocolVersion(McpServer? server, JsonRpcRequest? jsonRpcRequest)
        => FormatToken(jsonRpcRequest?.Context?.ProtocolVersion ?? server?.NegotiatedProtocolVersion);

    internal static string ResolveClientName(McpServer? server, JsonRpcRequest? jsonRpcRequest)
        => FormatToken(server?.ClientInfo?.Name ?? jsonRpcRequest?.Context?.ClientInfo?.Name);

    internal static bool IsJuly2026OrLater(string? protocolVersion)
        => !string.IsNullOrEmpty(protocolVersion)
            && protocolVersion.Length == 10
            && protocolVersion[4] == '-'
            && protocolVersion[7] == '-'
            && string.CompareOrdinal(protocolVersion, "2026-07-28") >= 0;

    internal static bool HasExtension(McpServer? server, JsonRpcRequest? jsonRpcRequest, string extensionId)
    {
        if (server?.ClientCapabilities?.Extensions?.ContainsKey(extensionId) == true)
            return true;
        if (jsonRpcRequest?.Context?.ClientCapabilities?.Extensions?.ContainsKey(extensionId) == true)
            return true;
        return jsonRpcRequest?.Params?["_meta"]?["io.modelcontextprotocol/clientCapabilities"]?["extensions"] is JsonObject ext
            && ext.ContainsKey(extensionId);
    }

    internal static bool HasElicitation(McpServer? server, JsonRpcRequest? jsonRpcRequest)
    {
        if (server?.ClientCapabilities?.Elicitation != null)
            return true;
        if (jsonRpcRequest?.Context?.ClientCapabilities?.Elicitation != null)
            return true;
        return jsonRpcRequest?.Params?["_meta"]?["io.modelcontextprotocol/clientCapabilities"]?["elicitation"] != null;
    }

    internal static bool HasTaskOptIn(McpServer? server, JsonRpcRequest? jsonRpcRequest)
        => IsJuly2026OrLater(jsonRpcRequest?.Context?.ProtocolVersion ?? server?.NegotiatedProtocolVersion)
            && HasExtension(server, jsonRpcRequest, TasksExtensionId);

    internal static string FormatSessionCapabilities(
        string transport, string protocol, string client,
        bool hasTasks, bool hasSkills, bool hasElicitation,
        string sessionId, DateTimeOffset utc)
        => "session/capabilities transport=" + FormatToken(transport)
            + " protocol=" + FormatToken(protocol)
            + " client=" + FormatToken(client)
            + " tasks=" + (hasTasks ? "1" : "0")
            + " skills=" + (hasSkills ? "1" : "0")
            + " elicitation=" + (hasElicitation ? "1" : "0")
            + " utc=" + utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            + " session=" + FormatToken(sessionId);

    internal static void LogPromptGet(string? rawName, string? sessionId, string? clientName)
    {
        var label = Prompts.WorkflowCatalog.TryFindPrompt(rawName, out var def) ? def.PromptName! : "(unknown)";
        Write("Prompts", FormatEntry("prompts/get name=", label, sessionId, clientName, DateTimeOffset.UtcNow));
    }

    internal static void LogSkillList(int count, string? sessionId, string? clientName)
        => Write("Skills", FormatEntry("skills/list count=", count.ToString(CultureInfo.InvariantCulture), sessionId, clientName, DateTimeOffset.UtcNow));

    internal static void LogSkillGet(string? uri, string? sessionId, string? clientName)
    {
        var label = Prompts.WorkflowCatalog.TryFindBySkillUri(uri, out var def) ? def.SkillUri : "(unknown)";
        Write("Skills", FormatEntry("skills/get uri=", label, sessionId, clientName, DateTimeOffset.UtcNow));
    }

    internal static void LogSkillRead(string? uri, string? sessionId, string? clientName)
    {
        if (uri == null || !uri.StartsWith("skill://", StringComparison.OrdinalIgnoreCase))
            return;
        var label = Prompts.WorkflowCatalog.TryFindBySkillUri(uri, out var def) ? def.SkillUri : "(unknown)";
        Write("Skills", FormatEntry("skills/read uri=", label, sessionId, clientName, DateTimeOffset.UtcNow));
    }

    internal static void LogWorkflowTool(string? rawName, Prompts.WorkflowDefinition? matched, string? sessionId, string? clientName)
    {
        var label = string.IsNullOrWhiteSpace(rawName)
            ? "(list)"
            : (matched != null ? matched.Id : "(unknown)");
        Write("Workflows", FormatEntry("tools/inventor_get_workflow name=", label, sessionId, clientName, DateTimeOffset.UtcNow));
    }

    internal static void LogTaskEligible(string toolName, bool asTask, McpServer? server, JsonRpcRequest? jsonRpcRequest)
    {
        var protocol = ResolveProtocolVersion(server, jsonRpcRequest);
        var client = ResolveClientName(server, jsonRpcRequest);
        var session = FormatToken(server?.SessionId ?? "stdio");
        Write("Tasks",
            "tasks/eligible tool=" + FormatToken(toolName)
            + " mode=" + (asTask ? "task" : "sync")
            + " protocol=" + protocol
            + " client=" + client
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            + " session=" + session);
    }

    internal static void LogTaskCreate(string taskId)
        => Write("Tasks",
            "tasks/create task=" + FormatTaskId(taskId)
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    internal static void LogTaskDispatch(string taskId, string command, bool isReadOnly)
        => Write("Tasks",
            "tasks/dispatch task=" + FormatTaskId(taskId)
            + " tool=" + FormatToken(command)
            + " readonly=" + (isReadOnly ? "1" : "0")
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    internal static void LogTaskGet(string taskId, string status, string source)
        => Write("Tasks",
            "tasks/get task=" + FormatTaskId(taskId)
            + " status=" + FormatToken(status)
            + " source=" + FormatToken(source)
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    internal static void LogTaskCancel(string taskId, string stage)
        => Write("Tasks",
            "tasks/cancel task=" + FormatTaskId(taskId)
            + " stage=" + FormatToken(stage)
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    internal static void LogTaskComplete(string taskId, bool isError, bool afterCancel)
        => Write("Tasks",
            "tasks/complete task=" + FormatTaskId(taskId)
            + " is_error=" + (isError ? "1" : "0")
            + " after_cancel=" + (afterCancel ? "1" : "0")
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    internal static void LogTaskFail(string taskId, bool afterCancel)
        => Write("Tasks",
            "tasks/fail task=" + FormatTaskId(taskId)
            + " after_cancel=" + (afterCancel ? "1" : "0")
            + " utc=" + DateTimeOffset.UtcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    internal static void Write(string component, string message)
    {
        try
        {
            // All fields are pre-sanitized by FormatToken, FormatTaskId, or WorkflowCatalog allowlists;
            // avoid SecretMasker.LongSecret here because its [A-Za-z0-9+/=]{24,} rule swallows `task=<32-hex>`.
            var safe = SanitizeFeatureMessage(message);
            if (safe.Length > 2048)
                safe = safe.Substring(0, 2048) + " [truncated]";
            var line = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
                + " pid=" + Pid.ToString(CultureInfo.InvariantCulture)
                + " [" + component + "] " + safe;
            BoundedLogFile.Append(LogPath, line);
        }
        catch
        {
            // Passive feature logging must never break an MCP request or fail in a sandboxed AppContainer.
        }
    }

    private static string SanitizeFeatureMessage(string? message)
    {
        try
        {
            var text = Bimwright.Ipt.Shared.Security.SecretMasker.MaskStructured(message ?? "");
            text = Bimwright.Ipt.Shared.Security.BakeRedactor.RedactPathsAndInventorFiles(text);
            text = CredentialTokenPattern.Replace(text, "***");
            return text.Replace("\r", "\\r").Replace("\n", "\\n");
        }
        catch (RegexMatchTimeoutException)
        {
            return "[REDACTED: diagnostic message timed out during redaction]";
        }
    }

    private static string FormatEntry(string prefix, string value, string? sessionId, string? clientName, DateTimeOffset utc)
        => prefix + value
            + " utc=" + utc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            + " session=" + FormatToken(sessionId ?? "stdio")
            + " client=" + FormatToken(clientName);
}
