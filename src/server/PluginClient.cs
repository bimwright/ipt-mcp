using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Security;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server;

public sealed class InventorGatewayException : Exception
{
    public string Code { get; }
    public JToken? ResponseData { get; }
    public InventorGatewayException(string code, string message, JToken? responseData = null) : base(message)
    { Code = code; ResponseData = responseData; }
}

/// <summary>
/// Server-side transport client. Discovers live add-in targets via <see cref="TargetRegistry"/>
/// and sends NDJSON command envelopes over the per-target transport: TCP for Inventor 2022-2024,
/// Named Pipe for 2025-2027. Ported from nwd-mcp's PluginClient, adapted to branch on
/// <see cref="TargetDescriptor.Transport"/>.
/// </summary>
public sealed class PluginClient
{
    private static readonly JsonSerializerSettings ResponseSerializerSettings = new()
    {
        // ScriptResultToken / SendCodeAssemblyLoader cap script results at depth 64; leave headroom for the outer envelope.
        MaxDepth = 72
    };

    private static readonly System.Threading.AsyncLocal<System.Runtime.CompilerServices.StrongBox<bool>?> ForwardedCall = new();
    private static readonly AsyncLocal<string?> ActivityCommand = new();
    private static readonly AsyncLocal<CallClientScope?> CurrentCallClient = new();
    internal static volatile string? ClientName;

    private sealed class CallClientScope : IDisposable
    {
        private readonly CallClientScope? _previous;
        internal readonly string? Name;
        internal CallClientScope(string? name, CallClientScope? previous) { Name = name; _previous = previous; }
        public void Dispose() => CurrentCallClient.Value = _previous;
    }

    internal static IDisposable BeginClientContext(string? clientName)
    {
        var normalized = string.IsNullOrWhiteSpace(clientName) ? null : clientName;
        var scope = new CallClientScope(normalized, CurrentCallClient.Value);
        CurrentCallClient.Value = scope;
        return scope;
    }

    internal static string? ResolveCurrentClientName()
    {
        var scoped = CurrentCallClient.Value;
        var candidate = scoped is not null ? scoped.Name : ClientName;
        return string.IsNullOrWhiteSpace(candidate) ? null : candidate;
    }

    internal static System.Runtime.CompilerServices.StrongBox<bool> BeginActivity(string? toolName)
    {
        ActivityCommand.Value = toolName?.StartsWith("inventor_", StringComparison.Ordinal) == true ? toolName.Substring(9) : toolName;
        return ForwardedCall.Value = new System.Runtime.CompilerServices.StrongBox<bool>(false);
    }

    internal async Task ReportServerActivityAsync(string name, object? arguments,
        ModelContextProtocol.Protocol.CallToolResult? result, string? error, long durationMs)
    {
        var target = _binding.Peek(ListTargets());
        if (target == null) return;
        try
        {
            var command = name.StartsWith("inventor_", StringComparison.Ordinal) ? name.Substring(9) : name;
            var text = result?.Content?.OfType<ModelContextProtocol.Protocol.TextContentBlock>().FirstOrDefault()?.Text;
            JToken? data = null;
            try { if (text != null) data = JToken.Parse(text); } catch (JsonReaderException) { }
            if (text?.Length > 10240) data = new JObject { ["summary"] = "Output returned to the MCP client", ["response_bytes"] = Encoding.UTF8.GetByteCount(text) };
            var clientName = ResolveCurrentClientName();
            var envelope = new InventorCommandEnvelope {
                Id = Guid.NewGuid(), Command = "report_tool_activity", AuthToken = target.AuthToken,
                TimeoutMs = 300, ReadOnly = _config.ReadOnly, EnableSendCode = _config.EnableSendCode,
                EnableToolBaker = _config.EnableToolBaker, RecordCalls = _config.EnableCallLog,
                Tool = ToolCatalog.ForCommand(command, _config.TimeoutMs),
                ClientName = clientName,
                Params = new JObject {
                    ["command"] = command, ["ok"] = error == null && result?.IsError != true,
                    ["arguments"] = arguments == null ? null : JToken.FromObject(ServerLogger.MaskParams(arguments)!),
                    ["result"] = data, ["error"] = error, ["duration_ms"] = durationMs
                }
            };
            using var timeout = new CancellationTokenSource(300);
            await SendLineAsync(target, JsonConvert.SerializeObject(envelope) + "\n", timeout.Token, 300);
            await TryPushToolCatalogAsync(target);
        }
        catch { /* Activity delivery must not change a server-only tool's result. */ }
    }
    private readonly JObject _setupIdentity;
    private readonly InventorMcpConfig _config;
    internal InventorMcpConfig Config => _config;
    private readonly bool _hasCustomProcessProbe;
    private readonly TargetRegistry _registry;
    private readonly TargetBinding _binding;
    private readonly SemaphoreSlim _sendSlots = new(32, 32);
    private readonly ConcurrentDictionary<string, byte> _pushedCatalogTargets = new(StringComparer.Ordinal);

    /// <summary>Writes since the last agent report and the _report reminder (FC-RPT-05).</summary>
    internal Reports.ReportTracker Reports { get; } = new(command => ToolCatalog.ForCommand(command, 0)?.ReadOnly);

    /// <summary>Saved agent reports (FC-RPT-04).</summary>
    internal Reports.ReportStore ReportStore { get; }

    public PluginClient(InventorMcpConfig config) : this(config, null) { }

    internal PluginClient(InventorMcpConfig config, Func<int, TargetBinding.ProcessProbe>? processProbe)
    {
        _config = config;
        _hasCustomProcessProbe = processProbe != null;
        _registry = new TargetRegistry(config.DescriptorDirectory);
        ReportStore = new Reports.ReportStore(config.ReportDirectory ?? System.IO.Path.Combine(config.DataDirectory, "reports"));
        _binding = new TargetBinding(config.TargetId, processProbe);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Inventor requires Windows.");
        var layout = config.LocalAppDataRoot is { } root
            ? ServerLayout.ForRoot(root).Layout
            : config.Layout.Layout;
        // FC-TGT-07: inside a client AppContainer there is no verified layout; report it as unmanaged.
        _setupIdentity = layout is not null
            ? SetupRuntimeIdentity.Capture(layout, typeof(PluginClient).Assembly, "gateway")
            : SetupRuntimeIdentity.Capture(ServerLayout.ProductId, false, null, null, typeof(PluginClient).Assembly, "gateway");
    }

    internal JObject GatewayIdentity => (JObject)_setupIdentity.DeepClone();

    /// <summary>Test seam: replaces <see cref="TargetRegistry.List"/> when set (e.g. to simulate AppContainer access denial).</summary>
    internal Func<IReadOnlyList<TargetDescriptor>>? ListTargetsOverride { get; set; }

    /// <summary>
    /// Live targets. Inside a client AppContainer (FC-TGT-07), enumerating an unreadable host descriptor folder
    /// (for example via <c>--local-app-data</c>) throws <see cref="UnauthorizedAccessException"/>; treat that as
    /// zero targets so callers report <c>CLIENT_SANDBOXED</c>. Outside a sandbox, access denial still throws.
    /// </summary>
    public IReadOnlyList<TargetDescriptor> ListTargets()
    {
        try { return (ListTargetsOverride ?? _registry.List)(); }
        catch (UnauthorizedAccessException) when (Sandbox().Detected) { return Array.Empty<TargetDescriptor>(); }
    }

    /// <summary>Test seam for the AppContainer token probe (FC-TGT-07); defaults to the cached process-token check.</summary>
    internal Func<bool?> AppContainerProbe { get; set; } = ClientSandbox.ProcessTokenIsAppContainer;

    /// <summary>Test seam for the Windows mandatory integrity RID probe (FC-TGT-07); defaults to the cached process-token check.</summary>
    internal Func<uint?> IntegrityRidProbe { get; set; } = ClientSandbox.ProcessTokenIntegrityLevel;

    /// <summary>Test seam invoked right before NamedPipeClientStream.ConnectAsync.</summary>
    internal Action<string>? BeforePipeConnectForTests { get; set; }

    /// <summary>Directory the descriptors are read from (reported as sandbox.data_dir).</summary>
    internal string DescriptorDirectory => _config.DescriptorDirectory;

    /// <summary>FC-TGT-07: whether this server runs inside the client's AppContainer sandbox.</summary>
    internal ClientSandbox.Result Sandbox() => ClientSandbox.Classify(AppContainerProbe(),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), _config.DescriptorDirectory);

    /// <summary>FC-TGT-07: whether a Named Pipe access denial is caused by the client's sandbox.</summary>
    internal ClientSandbox.Result SandboxForPipeAccessDenied() =>
        ClientSandbox.ClassifyPipeAccessDenied(Sandbox(), IntegrityRidProbe());

    /// <summary>The sandbox block for responses, or null when not sandboxed.</summary>
    internal JObject? SandboxJson() => Sandbox() is { Detected: true } s ? ClientSandbox.ToJson(s, _config.DescriptorDirectory) : null;

    /// <summary>
    /// FC-TGT-07: when sandboxed and discovery finds no live target, NO_TARGET becomes CLIENT_SANDBOXED
    /// (same envelope; nothing is sent). Every other case is unchanged.
    /// </summary>
    private T Targeted<T>(Func<IReadOnlyList<TargetDescriptor>, T> resolve)
    {
        var live = ListTargets();
        try { return resolve(live); }
        catch (InventorGatewayException ex) when (ex.Code == InventorErrorCodes.NO_TARGET && live.Count == 0 && SandboxJson() is { } sandbox)
        {
            var data = ex.ResponseData as JObject ?? new JObject();
            data["sandbox"] = sandbox;
            throw new InventorGatewayException(InventorErrorCodes.CLIENT_SANDBOXED, ClientSandbox.Message, data);
        }
    }

    /// <summary>The selected target, binding it on first use only when exactly one live target matches.
    /// Throws NO_TARGET, AMBIGUOUS_TARGET, TARGET_LOST or TARGET_UNAVAILABLE instead of falling back.</summary>
    public TargetDescriptor ResolveTarget() => Targeted(_binding.Resolve);

    /// <summary>Selects one live target by pid:&lt;n&gt;, id:&lt;target_id&gt;, year, pid or pipe name; ambiguity is refused.</summary>
    public TargetDescriptor SwitchTarget(string selector, bool rebind = false) => Targeted(live => _binding.Switch(selector, live, rebind));

    /// <summary>The current selection without binding one (inventor_get_current_target, FC-TGT-05); null when none.</summary>
    public TargetDescriptor? CurrentTarget() => _binding.Current(ListTargets());

    internal string? SelectedTargetId => _binding.SelectedTargetId;

    internal string? SelectedBy => _binding.SelectedBy;

    /// <summary>
    /// Per-call STA budget (spec F2-b): the envelope carries <paramref name="timeoutMs"/> and the
    /// add-in's <c>task.Wait</c> is the single owner of the TIMEOUT decision. The transport waits
    /// an extra 5 s so the add-in's own TIMEOUT response reaches the client first.
    /// </summary>
    internal static int ResolveEffectiveTimeout(int configuredMs, int? requestedMs)
    {
        var t = requestedMs ?? configuredMs;
        if (t < 1) t = 1;
        return t > 600_000 ? 600_000 : t;
    }

    private const int TransportGraceMs = 5000;

    /// <summary>Test seam invoked right before wire write (after connecting), used to exercise pre-dispatch cancel deterministically.</summary>
    internal Action? BeforeWriteForTests { get; set; }

    /// <param name="logParams">What the journal records instead of <paramref name="parameters"/> — send_code
    /// passes its params with module bodies replaced by name+hash, so helper code is not re-logged on every call.</param>
    public Task<JToken> SendAsync(string command, object parameters, CancellationToken ct, int? timeoutMs = null,
        JObject? logParams = null) => SendCoreAsync(null, command, parameters, ct, timeoutMs, logParams);

    /// <param name="verifying">Only for switch_target(verify=true): the target being verified, which is not selected yet.
    /// Every other call goes to the selection.</param>
    private async Task<JToken> SendCoreAsync(TargetDescriptor? verifying, string command, object parameters, CancellationToken ct,
        int? timeoutMs, JObject? logParams)
    {
        if (ForwardedCall.Value is { } activity) activity.Value = true;
        var taskCtx = InventorTaskContext.Current;
        // TASK-ON-OPERATION: bind the MCP taskId 1:1 to the wire requestId and journal entry.
        var requestId = taskCtx?.TaskId ?? Guid.NewGuid().ToString("N");
        var sw = Stopwatch.StartNew();
        var @params = parameters as JObject ?? JObject.FromObject(parameters);
        ServerLogger.LogStart(requestId, command, logParams ?? @params);
        var ok = false;
        bool? pluginOk = null;
        string? err = null;
        string? errCode = null;
        string? targetId = null;
        long? responseBytes = null;
        long? pluginDurationMs = null;
        JToken? data = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var target = verifying ?? ResolveTarget();
            targetId = target.TargetId;
            var pinned = GateWrite(command, @params, target);

            var effectiveTimeoutMs = ResolveEffectiveTimeout(_config.TimeoutMs, timeoutMs);
            var clientName = ResolveCurrentClientName();
            var env = new InventorCommandEnvelope
            {
                Id = new Guid(requestId),
                Command = command,
                Params = @params,
                TimeoutMs = effectiveTimeoutMs,
                AuthToken = target.AuthToken,
                ReadOnly = _config.ReadOnly,
                EnableSendCode = _config.EnableSendCode,
                EnableToolBaker = _config.EnableToolBaker,
                RecordCalls = _config.EnableCallLog,
                SpillRetentionHours = _config.SpillRetentionHours,
                Tool = ToolCatalog.ForCommand(ActivityCommand.Value ?? command, effectiveTimeoutMs),
                DocumentTarget = new DocumentTargetEnvelope { ExpectedDocumentId = pinned?.Id },
                ClientName = clientName,
            };

            var line = JsonConvert.SerializeObject(env) + "\n";
            var response = await SendLineAsync(target, line, ct, effectiveTimeoutMs, taskCtx, command);
            responseBytes = Encoding.UTF8.GetByteCount(response);
            await TryPushToolCatalogAsync(target);

            InventorCommandResult result;
            try
            {
                result = JsonConvert.DeserializeObject<InventorCommandResult>(response, ResponseSerializerSettings)
                         ?? throw new InventorGatewayException(InventorErrorCodes.API_ERROR, "unparseable response");
            }
            catch (JsonException ex)
            {
                throw new InventorGatewayException(InventorErrorCodes.API_ERROR, "unparseable response: " + ErrorSanitizer.Sanitize(ex));
            }
            // "meta": null in the wire JSON overrides the initializer, so guard before reading it.
            targetId = result.Meta?.TargetId ?? targetId;
            pluginDurationMs = result.Meta?.DurationMs;
            // Owner decision Q-B: an open/create command that activated a new document moves the pin to it.
            if (result.Meta?.RepinDocumentId is { Length: > 0 } repin)
                _binding.PinDocument(target, repin, result.Meta.DocumentTitle, (result.Data as JObject)?.Value<string>("path"));
            data = result.Data;
            pluginOk = result.Ok;
            if (!result.Ok)
            {
                var code = result.Error?.Code ?? InventorErrorCodes.API_ERROR;
                var message = result.Error?.Message ?? "unknown error";
                err = code + ": " + message;
                errCode = code;
                // Drawing failures may contain rollback/partial-file effects. Preserve them
                // for the caller while the journal still records a failed invocation.
                if (DrawingInput.Commands.Contains(command) && result.Data is JObject drawing && drawing.Value<bool?>("ok") == false)
                    return drawing;
                var errData = AttachExecutionState(code, result.Data);
                throw new InventorGatewayException(code, message, errData);
            }

            ok = true;
            if (Reports.Record(command, @params, requestId, result.Meta?.DocumentTitle) is { } reminder && result.Data is JObject reminded)
                reminded["_report"] = reminder;
            if (command == "health" && result.Data is JObject healthData)
                healthData["setup_gateway"] = GatewayIdentity;
            return result.Data ?? JValue.CreateNull();
        }
        catch (Exception ex)
        {
            err ??= ex.Message;
            errCode = (ex as InventorGatewayException)?.Code;
            throw;
        }
        finally
        {
            sw.Stop();
            ServerLogger.LogFinish(requestId, command, ok, sw.ElapsedMilliseconds, err, errCode, targetId,
                responseBytes, pluginDurationMs, data, pluginOk);
        }
    }

    internal (string Id, string? Title, string? Path)? PinnedDocument(TargetDescriptor target) => _binding.PinnedDocument(target);

    internal bool PinDocument(TargetDescriptor target, string documentId, string? title, string? path = null) => _binding.PinDocument(target, documentId, title, path);

    private static JToken? AttachExecutionState(string code, JToken? existing)
    {
        JObject? patch = code switch
        {
            InventorErrorCodes.TIMEOUT => new JObject { ["execution_state"] = "uncertain", ["outcome_unknown"] = true, ["retry_safe"] = false },
            InventorErrorCodes.HOST_BUSY => new JObject { ["execution_state"] = "not_started", ["retry_safe"] = true },
            InventorErrorCodes.DOCUMENT_CHANGED or InventorErrorCodes.DOCUMENT_UNCONFIRMED or InventorErrorCodes.PAIRING_REQUIRED
                => new JObject { ["execution_state"] = "not_started", ["retry_safe"] = false },
            _ => null,
        };
        if (patch is null) return existing;
        if (existing is JObject obj)
        {
            var merged = (JObject)obj.DeepClone();
            foreach (var prop in patch.Properties())
                if (!merged.ContainsKey(prop.Name)) merged[prop.Name] = prop.Value;
            return merged;
        }
        if (existing is not null) patch["detail"] = existing;
        return patch;
    }

    internal static bool SupportsDocumentTarget(TargetDescriptor target) =>
        target.Capabilities?.Contains(DocumentTargetPolicy.Protocol, StringComparer.Ordinal) == true;

    internal static bool SupportsToolCatalog(TargetDescriptor target) =>
        target.Capabilities?.Contains(ToolMetadata.ToolCatalogCapability, StringComparer.Ordinal) == true;

    private async Task TryPushToolCatalogAsync(TargetDescriptor target)
    {
        if (!SupportsToolCatalog(target)) return;
        var key = (target.TargetId ?? string.Empty) + "|" + (target.ProcessStartUtc?.ToString("o") ?? target.ProcessId.ToString());
        if (!_pushedCatalogTargets.TryAdd(key, 0)) return;
        try
        {
            var envelope = new InventorCommandEnvelope
            {
                Id = Guid.NewGuid(),
                Command = "set_tool_catalog",
                AuthToken = target.AuthToken,
                TimeoutMs = 1500,
                ReadOnly = _config.ReadOnly,
                EnableSendCode = _config.EnableSendCode,
                EnableToolBaker = _config.EnableToolBaker,
                RecordCalls = false,
                Params = new JObject
                {
                    ["tools"] = JArray.FromObject(ToolCatalog.AllTools())
                }
            };
            using var timeout = new CancellationTokenSource(1500);
            await SendLineAsync(target, JsonConvert.SerializeObject(envelope) + "\n", timeout.Token, 1500);
        }
        catch
        {
            // Best-effort catalog delivery must never affect tool execution; allow retry on next call.
            _pushedCatalogTargets.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Family contract FC-PAIR-01 / FC-DOC-03: a write is not sent to an add-in without document_target_v1,
    /// nor before the target and its document are confirmed. Returns the pinned document for the envelope.
    /// </summary>
    private (string Id, string? Title, string? Path)? GateWrite(string command, JObject @params, TargetDescriptor target)
    {
        var pinned = _binding.PinnedDocument(target);
        // Commands without an MCP tool (health, internal calls) are left to the add-in's own check.
        if (ToolCatalog.ForCommand(command, 0) is not { ReadOnly: false }
            || !DocumentTargetPolicy.NeedsConfirmedTarget(command, isReadOnly: false, @params))
            return pinned;
        if (!SupportsDocumentTarget(target))
            throw PairingRequired(target, command);
        if (pinned is null)
            throw new InventorGatewayException(InventorErrorCodes.TARGET_UNCONFIRMED,
                $"{command} was not sent: writes need a confirmed Inventor and document. Check with the user that " +
                (string.IsNullOrEmpty(target.DocumentTitle) ? "this Inventor" : $"'{target.DocumentTitle}'") +
                $" is what to change, then call inventor_switch_target(target=\"pid:{target.ProcessId}\", verify=true) and repeat the call.",
                new JObject { ["selected_target_id"] = target.TargetId, ["document_title"] = target.DocumentTitle, ["execution_state"] = "not_started", ["retry_safe"] = false });
        return pinned;
    }

    private static InventorGatewayException PairingRequired(TargetDescriptor target, string command) =>
        new(InventorErrorCodes.PAIRING_REQUIRED,
            $"{command} was not sent: the Inventor add-in of {target.TargetId} does not confirm documents ({DocumentTargetPolicy.Protocol}). " +
            "Update the ipt-mcp server and the Inventor add-in together from the same release, then restart Inventor and the MCP client. Reads still work.");

    /// <summary>
    /// inventor_switch_target(verify=true): reads the active document of the target <paramref name="selector"/> names, then
    /// selects that target with the document confirmed, in one step. Until then the selection is not touched, so a failed
    /// verification (unreachable, busy, older add-in, no document reported, timeout) leaves the previous selection and its
    /// confirmed document exactly as they were, and no later call goes to the target that failed (FC-TGT-01, owner decision Q2).
    /// </summary>
    internal async Task<TargetDescriptor> SwitchAndConfirmAsync(string selector, bool rebind, CancellationToken ct)
    {
        var target = Targeted(live => _binding.Switch(selector, live, rebind, dryRun: true));
        string id;
        string? title;
        string? path;
        try
        {
            if (!SupportsDocumentTarget(target)) throw PairingRequired(target, "verify");
            var data = await SendCoreAsync(target, "document_target", new JObject(), ct, null, null) as JObject;
            id = (string?)data?["document_id"] ?? "";
            if (id.Length == 0)
                throw new InventorGatewayException(InventorErrorCodes.API_ERROR, $"Inventor {target.TargetId} did not report its active document.");
            title = (string?)data!["document_title"];
            path = (string?)data["document_path"];
        }
        catch (InventorGatewayException ex)
        {
            var selected = _binding.SelectedTargetId;
            var data = ex.ResponseData switch { JObject o => o, null => new JObject(), var other => new JObject { ["detail"] = other } };
            data["selected_target_id"] = selected;
            throw new InventorGatewayException(ex.Code,
                $"{ex.Message} Verifying {target.TargetId} failed, so the selection is unchanged: " +
                (selected is null ? "no Inventor is selected." : $"this session still uses {selected}, with the same confirmed document if any."), data);
        }
        return Targeted(live => _binding.Switch(selector, live, rebind, verified: (target, id, title), verifiedPath: path));
    }

    // Windows Error Reporting can keep a crashing Inventor alive for a few seconds while it writes the dump.
    internal const int CrashProbeMs = 5000;

    /// <summary>
    /// The add-in closed the connection without answering. If the Inventor process is gone (checked for up
    /// to <paramref name="waitMs"/>), the host died inside the call: HOST_CRASHED. Otherwise TARGET_UNAVAILABLE.
    /// Both name the target so the agent knows which session the call went to.
    /// </summary>
    internal static async Task<InventorGatewayException> ClassifyClosedConnectionAsync(TargetDescriptor target,
        Func<int, TargetBinding.ProcessProbe> probe, int waitMs, CancellationToken ct = default)
    {
        var deadline = Environment.TickCount64 + waitMs;
        while (true)
        {
            if (!probe(target.ProcessId).Running)
                return new InventorGatewayException(InventorErrorCodes.HOST_CRASHED,
                    $"Inventor {target.TargetId} exited during this call; it most likely crashed inside the command. " +
                    "Edits since the last save are lost. Do not resend the call. Tell the user, and confirm with them before " +
                    "switching to another Inventor and reopening the model. Inventor's own crash files, if written: " +
                    @"%TEMP%\Inventor*.dmp and Inventor*data.tmp, %LOCALAPPDATA%\Autodesk\CER.",
                    new JObject { ["execution_state"] = "uncertain", ["outcome_unknown"] = true, ["retry_safe"] = false });
            if (Environment.TickCount64 >= deadline) break;
            await Task.Delay(250, ct);
        }
        return new InventorGatewayException(InventorErrorCodes.TARGET_UNAVAILABLE,
            $"The add-in of {target.TargetId} closed the connection while Inventor is still running " +
            "(it may be writing a crash report or showing a dialog). Call inventor_health before retrying; do not automatically resend mutations.",
            new JObject { ["execution_state"] = "uncertain", ["outcome_unknown"] = true, ["retry_safe"] = false });
    }

    private static bool IsPipe(TargetDescriptor target) => string.Equals(target.Transport, "pipe", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when at least one instance of the pipe exists, busy or not. WaitNamedPipe with a 1 ms wait
    /// fails with ERROR_FILE_NOT_FOUND only when no instance exists; it never takes an instance.
    /// </summary>
    private static bool PipeExists(string? name)
    {
        if (string.IsNullOrEmpty(name) || !OperatingSystem.IsWindows()) return true;
        if (WaitNamedPipe(@"\\.\pipe\" + name, 1)) return true;
        return Marshal.GetLastWin32Error() != 2;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "WaitNamedPipeW")]
    private static extern bool WaitNamedPipe(string name, uint timeoutMs);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);

    /// <summary>Test seam to exercise server-PID mismatch refusal without spawning a second process.</summary>
    internal Func<NamedPipeClientStream, int, (bool Ok, uint ActualPid)>? VerifyPipeServerPidOverride { get; set; }

    internal static bool VerifyPipeServerPid(NamedPipeClientStream pipe, int expectedPid, out uint actualPid)
    {
        actualPid = 0;
        if (!OperatingSystem.IsWindows()) return true;
        if (pipe == null || expectedPid <= 0) return false;
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out actualPid)) return false;
        return actualPid == (uint)expectedPid;
    }

    private async Task<string> SendLineAsync(TargetDescriptor target, string line, CancellationToken ct, int timeoutMs,
        InventorTaskContext? taskCtx = null, string? command = null)
    {
        if (!await _sendSlots.WaitAsync(0, ct))
            throw new InventorGatewayException(InventorErrorCodes.API_ERROR, "Gateway connection capacity reached; this request was not sent.");
        IDisposable? owner = null;
        // Pre-dispatch connects honor caller cancellation (including tasks/cancel before wire write).
        // Once a task request has been marked dispatched to Inventor, tasks/cancel must NOT close the
        // stream mid-execution (TASK-CANCEL-HONEST / FC-BUSY-04): Inventor cannot abort its STA thread,
        // so we switch to an unlinked post-dispatch timeout budget to receive the true final outcome.
        using var connectBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectBudget.CancelAfter(Math.Min(10000, Math.Max(timeoutMs, TransportGraceMs)));
        CancellationTokenSource? responseBudget = null;
        CancellationTokenRegistration? abort = null;
        var stage = "connect";
        try
        {
            abort = connectBudget.Token.Register(() => { try { owner?.Dispose(); } catch { } });
            Stream stream;
            if (IsPipe(target))
            {
                // CurrentUserOnly + Identification: connect only to a pipe owned by our Windows user & elevation
                // level, and never allow the pipe server to impersonate this client (GHSA Lead 3).
                var pipe = new NamedPipeClientStream(".", target.PipeName ?? "", PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    System.Security.Principal.TokenImpersonationLevel.Identification);
                owner = pipe;
                BeforePipeConnectForTests?.Invoke(target.PipeName ?? "");
                await pipe.ConnectAsync(connectBudget.Token);
                if (target.ProcessId > 0 && (VerifyPipeServerPidOverride != null || !_hasCustomProcessProbe))
                {
                    var (pidOk, actualPid) = VerifyPipeServerPidOverride is { } verifyOverride
                        ? verifyOverride(pipe, target.ProcessId)
                        : (VerifyPipeServerPid(pipe, target.ProcessId, out var ap), ap);
                    if (!pidOk)
                    {
                        throw new InventorGatewayException(InventorErrorCodes.TARGET_UNAVAILABLE,
                            $"Refused Named Pipe for {target.TargetId}: expected server PID {target.ProcessId}, got PID {actualPid}. Nothing was sent, so the command did not run.");
                    }
                }
                stream = pipe;
            }
            else
            {
                var client = new TcpClient();
                owner = client;
                await client.ConnectAsync("127.0.0.1", target.Port, connectBudget.Token);
                stream = client.GetStream();
            }

            BeforeWriteForTests?.Invoke();
            if (taskCtx is not null)
            {
                if (!taskCtx.TryMarkDispatched(command ?? "", ct))
                    throw new OperationCanceledException("Task cancelled before dispatch to Inventor.", ct);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
            }

            // Dispatched: for MCP tasks, detach from task cancellation so Inventor's real reply arrives.
            abort.Value.Dispose();
            responseBudget = taskCtx is not null
                ? new CancellationTokenSource(timeoutMs + TransportGraceMs)
                : CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (taskCtx is null)
                responseBudget.CancelAfter(timeoutMs + TransportGraceMs);
            abort = responseBudget.Token.Register(() => { try { owner?.Dispose(); } catch { } });

            stage = "write";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), responseBudget.Token);
            stage = "response";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            // Cancellation closes this call's stream, which wakes the bounded NDJSON reader too.
            var read = await NdjsonLineReader.ReadLineBoundedAsync(reader, _config.MaxResponseBytes);
            if (read.Overflow)
                throw new InventorGatewayException(InventorErrorCodes.RESPONSE_TOO_LARGE, $"add-in response exceeded {_config.MaxResponseBytes} bytes");
            if (read.Line != null) return read.Line;
            // A cancelled call closes its own stream: report cancellation/TIMEOUT, not a host fault.
            responseBudget.Token.ThrowIfCancellationRequested();
            throw await ClassifyClosedConnectionAsync(target, _binding.Probe, CrashProbeMs, responseBudget.Token);
        }
        catch (Exception) when (ct.IsCancellationRequested && taskCtx?.DispatchedToHost != true) { ct.ThrowIfCancellationRequested(); throw; }
        catch (Exception) when (connectBudget.IsCancellationRequested && stage == "connect" && IsPipe(target) && !PipeExists(target.PipeName))
        {
            throw new InventorGatewayException(InventorErrorCodes.TARGET_UNAVAILABLE,
                $"The add-in pipe of {target.TargetId} does not exist (the add-in is not listening). Nothing was sent, so the command did not run. " +
                "Call inventor_health or inventor_list_available_targets before retrying.",
                new JObject { ["execution_state"] = "not_started", ["retry_safe"] = false });
        }
        catch (Exception) when (connectBudget.IsCancellationRequested && stage == "connect")
        {
            // Nothing was written: the add-in is alive but did not accept a connection (an older add-in
            // serves one call at a time, so a long call holds the only connection).
            throw new InventorGatewayException(InventorErrorCodes.TARGET_BUSY,
                $"Target {target.TargetId} did not accept the connection in time. Nothing was sent, so the command did not run. " +
                "The add-in may still be serving a long call (an add-in older than this gateway serves one call at a time). " +
                "Wait for that call to finish or ask the user, then retry; check inventor_health first.",
                new JObject { ["execution_state"] = "not_started", ["retry_safe"] = true });
        }
        catch (InventorGatewayException) { throw; }
        catch (Exception) when ((responseBudget?.IsCancellationRequested == true) || (stage == "connect" && connectBudget.IsCancellationRequested))
        {
            throw new InventorGatewayException(InventorErrorCodes.TIMEOUT,
                $"Target {target.TargetId} {stage} timed out. A transmitted operation may still complete; inspect its outcome before retrying mutations.",
                new JObject { ["execution_state"] = "uncertain", ["outcome_unknown"] = true, ["retry_safe"] = false });
        }
        catch (UnauthorizedAccessException) when (stage == "connect" && IsPipe(target))
        {
            var sandbox = SandboxForPipeAccessDenied();
            if (sandbox.Detected)
            {
                throw new InventorGatewayException(InventorErrorCodes.CLIENT_SANDBOXED,
                    ClientSandbox.MessageFor(sandbox),
                    new JObject
                    {
                        ["execution_state"] = "not_started",
                        ["retry_safe"] = false,
                        ["sandbox"] = ClientSandbox.ToJson(sandbox, _config.DescriptorDirectory),
                    });
            }
            throw new InventorGatewayException(InventorErrorCodes.TARGET_UNAVAILABLE,
                $"Access denied connecting to the Named Pipe of {target.TargetId}. Nothing was sent, so the command did not run. " +
                "Run both Inventor and the MCP client as the same Windows user and elevation level (both normal, or both Run as administrator).",
                new JObject { ["execution_state"] = "not_started", ["retry_safe"] = false });
        }
        catch (Exception ex) when (stage == "connect")
        {
            throw new InventorGatewayException(InventorErrorCodes.TARGET_UNAVAILABLE,
                $"Cannot reach target {target.TargetId}: {ex.Message}. Nothing was sent, so the command did not run.",
                new JObject { ["execution_state"] = "not_started", ["retry_safe"] = false });
        }
        catch (Exception ex)
        {
            throw new InventorGatewayException(InventorErrorCodes.TARGET_UNAVAILABLE,
                $"Cannot reach target {target.TargetId}: {ex.Message}. A transmitted operation may still complete; do not automatically resend mutations.",
                new JObject { ["execution_state"] = "uncertain", ["outcome_unknown"] = true, ["retry_safe"] = false });
        }
        finally
        {
            abort?.Dispose();
            responseBudget?.Dispose();
            try { owner?.Dispose(); } finally { _sendSlots.Release(); }
        }
    }
}
