#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using InvApi = global::Inventor;      // Autodesk.Inventor.Interop (aliased to avoid the Bimwright.Ipt collision)
using Newtonsoft.Json;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Handlers.Core;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Infrastructure.UI;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Presentation.History;
using Bimwright.Ipt.Shared.Presentation.Status;
using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Reports.Host;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.ToolCatalog;
using Bimwright.Ipt.Shared.Transport;
using Bimwright.Ipt.Shared.Views;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Plugin;

/// <summary>
/// Abstract <see cref="ApplicationAddInServer"/> base shared by every per-version add-in. It captures
/// <c>Inventor.Application</c> at <see cref="Activate"/>, builds the command registry, starts the
/// per-version transport (TCP for 2022-2024, Named Pipe for 2025-2027), writes a target descriptor with
/// a heartbeat, and marshals every command onto Inventor's STA thread via
/// <see cref="InventorStaDispatcher"/>.
///
/// The concrete per-version subclasses (owned by WS2-A/WS2-B) carry the <c>[ComVisible(true)]</c> and a
/// unique <c>[Guid(...)]</c> matching their <c>.addin</c> ClientId; this base carries neither. Because
/// the base is abstract, each <c>plugin-invNN</c> still compiles as a library even before its subclass
/// exists.
/// </summary>
public abstract class InventorAddInServerBase : InvApi.ApplicationAddInServer
{
    private InvApi.Application _app = null!;
    private ITransportServer? _server;
    private InventorStaDispatcher? _sta;
    private TargetDescriptorWriter? _descriptorWriter;
    private TargetDescriptor? _descriptor;
    private const int HealthFastPathMs = 2000;
    private int _year;
    private string _descriptorDir = "";
    private PluginOptions? _options;
    private ToastSettings? _toastSettings;
    private ToastNotifier? _toasts;
    private BimwrightRibbon? _ribbon;
    private CommandDispatcher? _dispatcher;
    private HistoryHost? _historyHost;
    private McpSessionLog? _sessionLog;
    private int _historyCountQueued;
    private InvApi.ApplicationEvents? _appEvents;
    private string _configPath = "";
    private ConnectionWatch? _connectionWatch;
    private System.Windows.Forms.Timer? _toastSnapshotTimer;
    private InflightBreadcrumb? _inflight;
    private bool _closeDocumentHooked;
    private bool _saveDocumentHooked;
    private readonly object _saveKeysGate = new();
    private readonly Dictionary<object, string> _pendingSaveKeys = new(ReferenceComparer.Instance);

    private sealed class ReferenceComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceComparer Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }

    public void Activate(InvApi.ApplicationAddInSite site, bool firstTime)
    {
        if (_server != null) throw new InvalidOperationException("The previous Inventor MCP lifetime has not been deactivated.");
        try
        {
#if !NET
        // Before the first Roslyn use (send_code): Inventor has no binding redirects for its dependencies.
        PrivateDependencyResolver.Register(Path.GetDirectoryName(typeof(InventorAddInServerBase).Assembly.Location));
#endif
        var runtimeLayout = Bimwright.Setup.RuntimeLayout.StartForCurrentUser("ipt-mcp");
        _app = site.Application;                    // stable API entry point (spec)
        _sta = new InventorStaDispatcher();         // created on the STA thread
        try { ModalDialogProbe.MainWindow = new IntPtr(_app.MainFrameHWND); } catch { }   // S1.1: STA-free dialog probe

        _year = InventorVersion.Year;
        var enableSendCode = !EnvFlag("BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_SEND_CODE");
        var enableToolBaker = !EnvFlag("BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_TOOLBAKER");
        var readOnly = EnvFlag("BIMWRIGHT_INVENTOR_PLUGIN_READ_ONLY") || EnvFlag("BIMWRIGHT_INVENTOR_READ_ONLY");
        _descriptorDir = runtimeLayout.RuntimeRoot;

        var options = new PluginOptions(_year, enableSendCode, readOnly, 0, enableToolBaker);
        _options = options;
        var handlers = InventorCommandRegistry.Build(options);
        var dispatcher = new CommandDispatcher(handlers, maxResponseBytes: 5_000_000);
        _dispatcher = dispatcher;

        // Command history (rvt-mcp parity): journal file + in-memory session log on a
        // dedicated UI thread. Everything is best-effort — history must never stop the MCP path.
        // Call journals are initialized lazily only for requests with record_calls=true.
        if (LogRetentionPolicy.KeepAll)
            System.Diagnostics.Trace.WriteLine("[ipt-mcp] BIMWRIGHT_KEEP_ALL_LOGS is on; logs, journals and reports are never deleted automatically.");
        try { McpLogger.RunMaintenance(); } catch { }
        try { SendCodeJournal.RunMaintenance(IptPrivacyConfig.Load()); } catch { }
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            _inflight = new InflightBreadcrumb(McpLogger.LogDir, self.Id, self.StartTime.ToUniversalTime());
            // A marker left by a dead Inventor means that process ended inside a command.
            foreach (var orphan in InflightBreadcrumb.TakeOrphans(McpLogger.LogDir, self.Id, InflightBreadcrumb.IsSameProcessRunning))
                if (!EnvFlag("BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_CALL_LOG")) McpLogger.LogCrashSuspected(orphan);
        }
        catch { _inflight = null; }
        try { _historyHost = new HistoryHost(); } catch { _historyHost = null; }
        _sessionLog = new McpSessionLog(_historyHost is { } hh ? hh.Post : (Action<Action>?)null);
        _sessionLog.EntryAdded += OnSessionEntryAdded;
        _sessionLog.Cleared += PostHistoryCount;
        _sessionLog.Refreshed += PostHistoryCount;

        // Toasts (Phase 1b): settings before the transport starts, so the first command already sees them.
        _configPath = ToastConfigStore.DefaultPath(runtimeLayout.DataRoot);
        try { L.SetHostLanguage(_app.LanguageCode); } catch { }   // "auto" follows Inventor; unknown means English
        L.SetPreference(ToastConfigStore.LoadLanguage(_configPath));   // before any UI text is built
        _toastSettings = ToastConfigStore.Load(_configPath, Environment.GetEnvironmentVariable);
        _reportsDir = ReportFiles.DirectoryFor(runtimeLayout.DataRoot);
        if (_historyHost is { } reportsHost)
            _reports = new IptReportsModule(reportsHost, _reportsDir, _configPath, () => ModalDialogProbe.MainWindow, ReportsHostStatus);
        var hostTitle = $"{BrandAssets.HostName} {_year}";
        _toasts = new ToastNotifier(_toastSettings.EnableToast,
            hostTitle, ShowOrFocusReportsWindow,
            ToastConfigStore.LoadIdleSeconds(_configPath),
            _configPath, () => ShowOrFocusStatusWindow(toastTab: true));
        _toasts.ShowBranding = _toastSettings.ShowBranding;
        _toasts.Position = ToastConfigStore.LoadPosition(_configPath);
        _toasts.SavePosition = value => ToastConfigStore.SavePosition(_configPath, value);
        _toasts.SetGlassOpacity(ToastConfigStore.LoadOpacity(_configPath));
        _toasts.SetToastTheme(ToastConfigStore.LoadTheme(_configPath));

        // Start the transport and read back its bound endpoint into the descriptor.
        var setupIdentity = SetupRuntimeIdentity.Capture(runtimeLayout, GetType().Assembly, "plugin", _year);
        var server = TransportFactory.Create(_year, _descriptorDir, out var descriptor);
        _server = server;
        _descriptor = descriptor;
        _descriptor.SetupIdentity = setupIdentity;
        _descriptor.Capabilities = new[]
        {
            DocumentTargetPolicy.Protocol,
            Bimwright.Ipt.Shared.Handlers.Code.SendCodeHelpers.Capability,
            Bimwright.Ipt.Shared.Handlers.Code.SendCodeHelpers.CapabilityV2,
            ToolMetadata.ToolCatalogCapability
        };
        try { using var self = System.Diagnostics.Process.GetCurrentProcess(); _descriptor.ProcessStartUtc = self.StartTime.ToUniversalTime(); } catch { }
        server.Start((line, tcs, disconnected) => HandleLine(line, dispatcher, options, descriptor, tcs, server.Stopping, disconnected));
        if (server is TcpTransportServer tcp) descriptor.Port = tcp.Port;

        // Fill the active-document title/path (caller holds the Inventor.Application) + persist + heartbeat.
        ReadActiveDocument(out var docTitle, out var docPath);
        _descriptorWriter = new TargetDescriptorWriter(_descriptorDir, _descriptor);
        _descriptorWriter.Start(docTitle, docPath, lifetime: server.Stopping);

        StartToastUi();

        // Document lifetime ids (document_target_v1): a closed document's id is dropped, so reopening it gets a new one.
        try
        {
            _appEvents ??= _app.ApplicationEvents;
            _appEvents.OnCloseDocument += OnCloseDocument;
            _closeDocumentHooked = true;
        }
        catch { _closeDocumentHooked = false; }

        // Drop stale pre-SaveAs keys once Inventor finishes saving a document under a new path.
        try
        {
            _appEvents ??= _app.ApplicationEvents;
            _appEvents.OnSaveDocument += OnSaveDocument;
            _saveDocumentHooked = true;
        }
        catch { _saveDocumentHooked = false; }

        // Rising-edge watch (rvt-mcp IdlingUpdater parity — Inventor has no Idling event):
        // each client attach/re-attach gets one "Agent connected" toast. The same one-second beat opens the
        // "ipt-mcp is ready" card, once a day.
        _connectionWatch = new ConnectionWatch(_server, info => _toasts?.NotifyConnection(info),
            onPoll: () => _toasts?.ShowReadyOncePerDay(hostTitle, _server?.IsRunning == true));

        StartUpdateNotice(runtimeLayout.DataRoot, server.Stopping);
        }
        catch { Deactivate(); throw; }
    }

    private string? _updateDataRoot;
    private string? _reportsDir;
    private IptReportsModule? _reports;
    private static readonly int OwnPid = CurrentPid();
    private static int CurrentPid() { using var self = System.Diagnostics.Process.GetCurrentProcess(); return self.Id; }
    private CancellationToken _updateLifetime;
    private int _updateNoticeShown;
    private int _updateCheckInFlight;

    /// <summary>
    /// rvt-mcp parity: at most one GitHub request a day at startup (BIMWRIGHT_DISABLE_UPDATE_CHECK=1 or
    /// disableUpdateCheck in iptmcp.config.json turns it off), plus a shorter 4-hour cooldown when the user
    /// opens History. Shows at most one modeless card per Inventor session on the History UI thread.
    /// Never touches the STA and never blocks the MCP path.
    /// </summary>
    private void StartUpdateNotice(string dataRoot, CancellationToken lifetime)
    {
        _updateDataRoot = dataRoot;
        _updateLifetime = lifetime;
        RunUpdateNoticeCheck(Bimwright.Ipt.Shared.Update.UpdateChecker.CheckInterval, TimeSpan.FromSeconds(20));
    }

    private void TriggerUpdateNoticeFromUi()
    {
        RunUpdateNoticeCheck(Bimwright.Ipt.Shared.Update.UpdateChecker.InteractiveCheckInterval, TimeSpan.Zero);
    }

    private void RunUpdateNoticeCheck(TimeSpan interval, TimeSpan delayBeforeShow)
    {
        if (_historyHost is not { } host || string.IsNullOrEmpty(_updateDataRoot)) return;
        var configPath = Bimwright.Ipt.Shared.Views.Toast.ToastConfigStore.DefaultPath(_updateDataRoot!);
        if (Bimwright.Ipt.Shared.Update.UpdateChecker.IsDisabled(configPath, Environment.GetEnvironmentVariable)) return;
        if (Volatile.Read(ref _updateNoticeShown) != 0) return;
        if (Interlocked.CompareExchange(ref _updateCheckInFlight, 1, 0) != 0) return;

        var statePath = Path.Combine(_updateDataRoot!, "update-check.json");
        var current = Bimwright.Ipt.Shared.Update.UpdateChecker.VersionOf(GetType().Assembly);
        var lifetime = _updateLifetime;
        Task.Run(async () =>
        {
            try
            {
                var info = await Bimwright.Ipt.Shared.Update.UpdateChecker.CheckAsync(current, statePath, checkInterval: interval).ConfigureAwait(false);
                if (info == null || info.IsSkipped) return;
                if (delayBeforeShow > TimeSpan.Zero)
                    await Task.Delay(delayBeforeShow, lifetime).ConfigureAwait(false);
                if (Interlocked.Exchange(ref _updateNoticeShown, 1) != 0) return;
                host.Post(() =>
                {
                    try { new UpdateNoticeWindow(info, statePath).Show(); } catch { }
                });
            }
            catch { }
            finally
            {
                Volatile.Write(ref _updateCheckInFlight, 0);
            }
        });
    }

    /// <summary>Ribbon + Inventor events for toasts. Failures here never stop the MCP transport.</summary>
    private void StartToastUi()
    {
        RefreshToastWhenReady(); // Activate may precede app.Visible=true; retry on Inventor's STA.
        try
        {
            _ribbon = new BimwrightRibbon(
                _app,
                GetType().GUID.ToString("B").ToUpperInvariant(),   // the per-year add-in ClientId
                () => _toasts?.Enabled ?? false,
                SetToastsOn,
                () => ShowOrFocusStatusWindow(toastTab: false),
                ShowOrFocusHistoryWindow,
                () => _sessionLog?.Count ?? 0,
                () => _toasts?.ShowBranding ?? false,
                show => SetBrandingOn(show),
                () => _toasts?.IsPaused ?? ToastSnooze.IsActive(_configPath),
                SetToastPaused,
                () => ShowOrFocusReportsWindow(null));
            _ribbon.Build();
        }
        catch
        {
            _ribbon = null;
        }
        try
        {
            _appEvents = _app.ApplicationEvents;
            _appEvents.OnActivateView += OnActivateView;
        }
        catch
        {
            _appEvents = null;
        }
        PushReportsDocument();
    }

    private bool SetToastIdleSeconds(int seconds)
    {
        if (!ToastConfigStore.SaveIdleSeconds(_configPath, seconds)) return false;
        _toasts?.SetIdleSeconds(seconds);
        return true;
    }

    /// <summary>Any thread: takes effect now and persists for the next start.</summary>
    private bool SetBrandingOn(bool show)
    {
        if (_toasts != null) _toasts.ShowBranding = show;
        return ToastConfigStore.SaveShowBranding(_configPath, show);
    }

    /// <summary>Ribbon toggle (STA): takes effect now and persists. Env still wins at the next start.</summary>
    private void SetToastsOn(bool on) => ConfirmToastsOn(ApplyToastsOn(on));

    /// <summary>Any thread: turns toasts on or off and saves the choice.</summary>
    private bool ApplyToastsOn(bool on)
    {
        if (_toasts != null) _toasts.Enabled = on;
        var persisted = ToastConfigStore.SaveEnableToast(_configPath, on);
        if (on && !ToastSnooze.ResumeIfPaused(_configPath)) persisted = false;
        return persisted;
    }

    /// <summary>STA: the part of the on/off switch that reads Inventor's window, and the confirmation card.</summary>
    private void ConfirmToastsOn(bool persisted)
    {
        RefreshToastSnapshot(force: true); // on/off confirmations need a fresh snapshot, even when now off
        if (_toasts?.Enabled == true) RefreshToastWhenReady();
        else StopToastSnapshotTimer();
        _toasts?.NotifyToggle(persisted);
    }

    /// <summary>
    /// Any thread: the language applies now to the toast and to the open Status, Reports and History windows, and
    /// persists. The ribbon captions follow at the next Inventor start (see <see cref="BimwrightRibbon"/>).
    /// </summary>
    private bool SetLanguage(string preference)
    {
        L.SetPreference(preference);
        return ToastConfigStore.SaveLanguage(_configPath, preference);
    }

    /// <summary>
    /// Any thread: the glass theme applies now to the toast, with a short preview card, and to an open Reports
    /// window, and persists. One preference themes both (Q11-Toast).
    /// </summary>
    private bool SetToastTheme(string theme)
    {
        _toasts?.SetToastTheme(theme, showPreview: true);
        _reports?.SetTheme(theme);
        return ToastConfigStore.SaveTheme(_configPath, theme);
    }

    /// <summary>
    /// Any thread: the Status window, from the ribbon button or the toast's Settings gear. It runs on the History UI
    /// thread and does not wait for Inventor, so it opens while a command runs and never disables Inventor's window.
    /// </summary>
    private void ShowOrFocusStatusWindow(bool toastTab) => _historyHost?.ShowOrFocus("status", () =>
    {
        var window = new StatusWindow(new StatusRuntime(this));
        if (toastTab) window.ShowToastTab();
        return window;
    }, window => { if (toastTab) ((StatusWindow)window).ShowToastTab(); });

    /// <summary>What the Status window reads and changes. Runs on the History UI thread; nothing here waits for Inventor.</summary>
    private sealed class StatusRuntime : IStatusRuntime
    {
        private readonly InventorAddInServerBase _addIn;
        public StatusRuntime(InventorAddInServerBase addIn) => _addIn = addIn;

        public StatusSnapshot Read()
        {
            var toasts = _addIn._toasts;
            var descriptor = _addIn._descriptor;
            var server = _addIn._server;
            return new StatusSnapshot(
                descriptor?.TargetId ?? "",
                server?.IsRunning == true,
                server?.LastCommandTime,
                descriptor?.Transport ?? "",
                descriptor?.PipeName,
                descriptor?.Port ?? 0,
                _addIn._options?.EnableSendCode == true,
                _addIn._options?.ReadOnly == true,
                _addIn._configPath,
                L.Preference,
                toasts?.Enabled == true,
                _addIn._toastSettings?.EnableSource.StartsWith("env", StringComparison.Ordinal) == true,
                toasts?.IsPaused == true,
                toasts?.ShowBranding == true,
                toasts?.ToastTheme ?? PreferenceValues.DefaultToastTheme,
                toasts?.GlassOpacity ?? PreferenceValues.DefaultToastOpacityPercent,
                toasts?.Position ?? new ToastPositionOptions(),
                toasts?.IdleSeconds ?? ToastConfigStore.DefaultIdleSeconds);
        }

        public bool SetLanguage(string preference) => _addIn.SetLanguage(preference);

        public bool SetToastsOn(bool on)
        {
            var saved = _addIn.ApplyToastsOn(on);
            _addIn.PostToInventor(() =>
            {
                _addIn.ConfirmToastsOn(saved);
                _addIn._ribbon?.SyncToggles();
            });
            return saved;
        }

        public bool SetPaused(bool paused) => _addIn.SetToastPaused(paused);

        public bool SetBranding(bool show)
        {
            var saved = _addIn.SetBrandingOn(show);
            _addIn.PostToInventor(() => _addIn._ribbon?.SyncToggles());
            return saved;
        }

        public bool SetTheme(string theme) => _addIn.SetToastTheme(theme);
        public void PreviewOpacity(int percent) => _addIn._toasts?.SetGlassOpacity(percent, showPreview: true);
        public bool SaveOpacity(int percent) => ToastConfigStore.SaveOpacity(_addIn._configPath, percent);
        public bool SetPosition(ToastPositionOptions position) => _addIn._toasts?.SetPosition(position) ?? false;
        public bool SetIdleSeconds(int seconds) => _addIn.SetToastIdleSeconds(seconds);
    }

    /// <summary>Any thread: queues work for Inventor's STA without waiting for it.</summary>
    private void PostToInventor(Action work)
    {
        try
        {
            _ = _sta?.TryInvokeAsync(() =>
            {
                try { work(); } catch { }
                return true;
            });
        }
        catch { }
    }

    private bool SetToastPaused(bool paused) =>
        _toasts != null
            ? (paused ? _toasts.PauseForToday() : _toasts.ResumeFromPause())
            : (paused ? ToastSnooze.PauseForToday(_configPath) : ToastSnooze.Resume(_configPath));

    /// <summary>Retry readiness on the Inventor STA, slowing down if startup keeps the frame hidden.</summary>
    private void RefreshToastWhenReady()
    {
        RefreshToastSnapshot();
        if (_toasts == null || !_toasts.Enabled || _toasts.HasVisibleSnapshot || _toastSnapshotTimer != null) return;
        var attempts = 0;
        _toastSnapshotTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _toastSnapshotTimer.Tick += (_, _) =>
        {
            RefreshToastSnapshot();
            if (_toasts == null || !_toasts.Enabled || _toasts.HasVisibleSnapshot)
            {
                StopToastSnapshotTimer();
                return;
            }
            if (attempts < 20 && ++attempts == 20)
                _toastSnapshotTimer!.Interval = 2000;
        };
        _toastSnapshotTimer.Start();
    }

    private void StopToastSnapshotTimer()
    {
        _toastSnapshotTimer?.Stop();
        _toastSnapshotTimer?.Dispose();
        _toastSnapshotTimer = null;
    }

    private void HandleLine(
        string line,
        CommandDispatcher dispatcher,
        PluginOptions o,
        TargetDescriptor descriptor,
        TaskCompletionSource<string> tcs,
        CancellationToken stopping,
        CancellationToken clientDisconnected = default)
    {
        // Meta filled even on early-error paths (UNAUTHORIZED/TIMEOUT/API_ERROR) so the server
        // journal can attribute the call to this target (F1 hand-off note, spec F2).
        var meta = new InventorResponseMeta { TargetId = descriptor.TargetId, InventorYear = o.Year };
        var envId = Guid.Empty;
        InventorCommandEnvelope? authorized = null;              // new: for the toast on the catch path
        var clock = System.Diagnostics.Stopwatch.StartNew();     // new: toast duration (includes STA queue time)
        try
        {
            var env = InventorCommandEnvelope.Parse(line);
            envId = env.Id;
            if (!AuthToken.Verify(descriptor.AuthToken, env.AuthToken))
            {
                tcs.TrySetResult(Err(env.Id, InventorErrorCodes.UNAUTHORIZED, "Invalid or missing authorization token.", meta));
                return;   // not agent activity: no toast
            }
            authorized = env;
            _toasts?.SetAgent(env.ClientName);

            // Server-only tools report their outcome through the authenticated transport.
            // This is activity metadata, not an Inventor command or a second tool execution.
            if (env.Command == "report_tool_activity" && env.Tool != null)
            {
                var p = env.Params;
                env.Command = p.Value<string>("command") ?? "";
                env.Params = p["arguments"] as JObject ?? new JObject();
                RecordOutcome(env, dispatcher, p.Value<bool?>("ok") == true, p["result"], null,
                    p.Value<string>("error"), p.Value<long?>("duration_ms") ?? 0);
                tcs.TrySetResult(JsonConvert.SerializeObject(InventorCommandResult.Success(env.Id, new JObject { ["recorded"] = true }, meta)));
                return;
            }

            if (env.Command == "set_tool_catalog")
            {
                var accepted = ToolCatalogStore.AcceptCatalogJson(env.Params != null ? JsonConvert.SerializeObject(env.Params, Formatting.None) : null);
                tcs.TrySetResult(JsonConvert.SerializeObject(InventorCommandResult.Success(env.Id, new JObject { ["accepted"] = accepted }, meta)));
                return;
            }

            var ctx = new InventorCommandContext
            {
                ReadOnly = o.ReadOnly || env.ReadOnly,
                SpillRetentionHours = env.SpillRetentionHours > 0 ? env.SpillRetentionHours : 36,
                EnableSendCode = o.EnableSendCode && (env.EnableSendCode ?? true),
                EnableToolBaker = o.EnableToolBaker && (env.EnableToolBaker ?? true),
                InventorYear = o.Year,
                TargetId = descriptor.TargetId,
                Application = _app,
                Commands = dispatcher.Commands,
                StaQueue = _sta!.Stats,
                DeadlineUtc = DateTime.UtcNow.AddMilliseconds(Math.Max(0, env.TimeoutMs - clock.ElapsedMilliseconds)),
            };

            // STA-independent commands (report_task_result) touch no Inventor API: dispatch them on
            // this listener thread so a report still lands while the STA is jammed behind a timed-out
            // send_code. Notify runs BEFORE the response so the agent can see whether its card posted.
            if (dispatcher.Commands.TryGetValue(env.Command ?? "", out var direct) && direct is IStaIndependentCommand)
            {
                var directResult = dispatcher.Dispatch(ctx, env);
                var shown = RecordOutcome(env, dispatcher, directResult.Ok, directResult.Data,
                    directResult.Error?.Code, directResult.Error?.Message, clock.ElapsedMilliseconds);
                if (directResult.Data is JObject directData) directData["toast_shown"] = shown;
                tcs.TrySetResult(JsonConvert.SerializeObject(directResult));
                return;
            }

            // Marshal the actual API work onto the STA thread. task.Wait is the single owner of
            // the timeout (spec F2-b): nothing else can interrupt work running on the STA thread.
            // Host busy (FC-BUSY-01): a modal dialog is waiting for the user. Refuse before queueing,
            // so the command neither times out behind the dialog nor runs later.
            if (HostBusyPolicy.RefusesForModal(env.Command, ModalDialogProbe.IsOpen(out var dialogTitle)))
            {
                var busy = HostBusyPolicy.ModalMessage(env.Command, dialogTitle);
                tcs.TrySetResult(Err(env.Id, InventorErrorCodes.HOST_BUSY, busy, meta));
                RecordOutcome(env, dispatcher, false, null, InventorErrorCodes.HOST_BUSY, busy, clock.ElapsedMilliseconds);
                return;
            }

            using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping, clientDisconnected);
            var breadcrumb = env.RecordCalls && !EnvFlag("BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_CALL_LOG") ? _inflight : null;
            var task = _sta!.TryInvokeAsync(() =>
            {
                // Marker on the STA, right before the API work: commands run one at a time here.
                // Document target (family contract FC-DOC-04): checked on the STA right before the handler.
                var command = env.Command ?? "";
                // A dialog's own message loop can run queued work: never start a command inside it.
                if (HostBusyPolicy.RefusesForModal(command, ModalDialogProbe.IsOpen(out var staDialogTitle)))
                    return InventorCommandResult.Fail(env.Id, InventorErrorCodes.HOST_BUSY, HostBusyPolicy.ModalMessage(command, staDialogTitle),
                        new InventorResponseMeta { TargetId = descriptor.TargetId, InventorYear = o.Year });
                var isReadOnly = !dispatcher.Commands.TryGetValue(command, out var handler) || handler.IsReadOnly;
                var before = ActiveDocumentStamp.Read(_app);
                var refusal = DocumentTargetPolicy.Check(command, isReadOnly, env.Params, env.DocumentTarget, before.Id, before.Title);
                if (refusal is { } refused)
                {
                    var rm = new InventorResponseMeta { TargetId = descriptor.TargetId, InventorYear = o.Year, DocumentId = before.Id, DocumentTitle = before.Title };
                    return InventorCommandResult.Fail(env.Id, refused.Code, refused.Message, rm);
                }
                breadcrumb?.Begin(env.Id.ToString("N"), command, env.Params?.ToString(Formatting.None));
                try
                {
                    var r = dispatcher.Dispatch(ctx, env);
                    var after = ActiveDocumentStamp.Read(_app);
                    r.Meta.DocumentId = after.Id;
                    r.Meta.DocumentTitle = after.Title;
                    if (r.Ok)
                    {
                        var pinned = env.DocumentTarget?.ExpectedDocumentId;
                        r.Meta.RepinDocumentId = DocumentTargetPolicy.Repin(command, env.DocumentTarget, before.Id, after.Id,
                            pinnedDocumentOpen: string.IsNullOrEmpty(pinned) || DocumentIdTable.Shared.IsOpen(pinned!));
                    }
                    RefreshToastSnapshot();   // still on the STA: cheap HWND/visibility read for toast placement
                    PushReportsDocument(after);
                    return r;
                }
                finally { breadcrumb?.End(); }
            }, requestCancellation.Token);
            if (task == null)
            {
                if (env.Command == "health")
                {
                    var busyData = BusyHealthData(o, healthIsQueued: false);
                    if (descriptor.SetupIdentity != null) busyData["setup_plugin"] = descriptor.SetupIdentity.DeepClone();
                    tcs.TrySetResult(JsonConvert.SerializeObject(InventorCommandResult.Success(env.Id, busyData, meta)));
                    RecordOutcome(env, dispatcher, true, busyData, null, null, clock.ElapsedMilliseconds);
                }
                else
                {
                    var message = HostBusyPolicy.QueueFullMessage(env.Command);
                    tcs.TrySetResult(Err(env.Id, InventorErrorCodes.HOST_BUSY, message, meta));
                    RecordOutcome(env, dispatcher, false, null, InventorErrorCodes.HOST_BUSY, message, clock.ElapsedMilliseconds);
                }
                return;
            }

            // A liveness probe must still answer when the STA thread is jammed, so `health`
            // gets a short fast-path wait and then a synthesized busy response built purely
            // from the queue counters (the dispatched item stays queued and completes unseen).
            var waitMs = env.Command == "health" ? Math.Min(env.TimeoutMs, HealthFastPathMs) : env.TimeoutMs;
            var finished = task.Wait(waitMs, requestCancellation.Token);
            if (!finished) requestCancellation.Cancel(); // Only queued work is cancellable; running COM retains its outcome.
            if (finished)
            {
                var result = task.Result;
                if (env.Command == "health" && result.Data is JObject healthData && descriptor.SetupIdentity != null)
                    healthData["setup_plugin"] = descriptor.SetupIdentity.DeepClone();
                tcs.TrySetResult(JsonConvert.SerializeObject(result));
                RecordOutcome(env, dispatcher, result.Ok, result.Data, result.Error?.Code, result.Error?.Message, clock.ElapsedMilliseconds);
            }
            else if (env.Command == "health")
            {
                var busyData = BusyHealthData(o, healthIsQueued: !task.IsCanceled);
                if (descriptor.SetupIdentity != null) busyData["setup_plugin"] = descriptor.SetupIdentity.DeepClone();
                tcs.TrySetResult(JsonConvert.SerializeObject(
                    InventorCommandResult.Success(env.Id, busyData, meta)));
                RecordOutcome(env, dispatcher, true, busyData, null, null, clock.ElapsedMilliseconds);
            }
            else if (task.IsCanceled)
            {
                var expired = HostBusyPolicy.ExpiredMessage(env.Command, env.TimeoutMs);
                tcs.TrySetResult(Err(env.Id, InventorErrorCodes.HOST_BUSY, expired, meta));
                RecordOutcome(env, dispatcher, false, null, InventorErrorCodes.HOST_BUSY, expired, clock.ElapsedMilliseconds);
            }
            else if (env.Command == "send_code" || env.Command == "ilogic_run_snippet")
            {
                tcs.TrySetResult(Err(env.Id, InventorErrorCodes.TIMEOUT,
                    $"{env.Command} exceeded {env.TimeoutMs} ms. The script MAY STILL BE RUNNING on Inventor's STA thread " +
                    "and later commands will queue behind it. Call inventor_health to check sta_busy before retrying; " +
                    "do not resend the same script." + ModalDialogProbe.TimeoutSuffix(), meta));
                RecordOutcome(env, dispatcher, false, null, InventorErrorCodes.TIMEOUT,
                    $"Script still running after {env.TimeoutMs} ms", clock.ElapsedMilliseconds);
            }
            else
            {
                tcs.TrySetResult(Err(env.Id, InventorErrorCodes.TIMEOUT,
                    $"{env.Command} did not finish within {env.TimeoutMs} ms; it may still complete on Inventor's STA thread." +
                    HostBusyPolicy.StartedTimeoutNote + ModalDialogProbe.TimeoutSuffix(), meta));
                RecordOutcome(env, dispatcher, false, null, InventorErrorCodes.TIMEOUT,
                    $"Inventor did not answer within {env.TimeoutMs} ms", clock.ElapsedMilliseconds);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested || clientDisconnected.IsCancellationRequested)
        {
            // Release the listener before Deactivate disposes the STA marshal, or when the client disconnected
            // before the queued command started. Running work is not aborted.
            tcs.TrySetCanceled();
        }
        catch (Exception ex)
        {
            // task.Wait surfaces STA-side failures as AggregateException — unwrap for a useful message.
            var inner = ex is AggregateException agg ? agg.GetBaseException() : ex;
            tcs.TrySetResult(Err(envId, InventorErrorCodes.API_ERROR, inner.Message, meta));
            if (authorized != null)
                RecordOutcome(authorized, dispatcher, false, null, InventorErrorCodes.API_ERROR, inner.Message, clock.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Command outcome fan-out (rvt-mcp parity): every authorized wire command is journaled to
    /// mcp-calls.jsonl, appended to the session log behind the History window, and (for
    /// send_code) offered to the opt-in send-code journal — then toasted. Returns the toast_shown
    /// value for STA-independent commands. Never throws; never changes a command's outcome.
    /// </summary>
    private bool RecordOutcome(
        InventorCommandEnvelope env, CommandDispatcher dispatcher, bool ok, JToken? data, string? code, string? message, long ms)
    {
        if (data is JObject payload && payload.Value<bool?>("ok") == false)
        {
            ok = false;
            var error = payload["error"] as JObject;
            code ??= error?.Value<string>("code") ?? payload.Value<string>("error_code");
            message ??= error?.Value<string>("message") ?? payload.Value<string>("message") ?? payload["error"]?.ToString();
        }
        LogCall(env, dispatcher, ok, data, code, message, ms);
        return NotifyToast(env, dispatcher, ok, data, code, message, ms);
    }

    /// <summary>Journal + session-log side of <see cref="RecordOutcome"/>. Best effort, swallows everything.</summary>
    private void LogCall(
        InventorCommandEnvelope env, CommandDispatcher dispatcher, bool ok, JToken? data, string? code, string? message, long ms)
    {
        try
        {
            if (env.Tool != null)
                ToolCatalogStore.RecordFromToolMetadata(env.Tool);

            var tool = env.Command ?? "";
            var paramsJson = env.Params != null ? JsonConvert.SerializeObject(env.Params, Formatting.None) : null;
            var handler = dispatcher.Commands.TryGetValue(tool, out var h) ? h : null;
            var error = ok ? null : (message ?? code ?? "failed");
            string? codeSnippet = null;
            if (tool == "send_code" || tool == "ilogic_run_snippet")
            {
                try { codeSnippet = env.Params?.Value<string>("code"); } catch { }
            }
            string? resultJson = null;
            try { resultJson = data != null ? JsonConvert.SerializeObject(data, Formatting.None) : null; } catch { }

            var rawSpillPath = ActivityCodeFormatter.ExtractSpillPath(data as JObject);
            var outputSpilled = !string.IsNullOrWhiteSpace(rawSpillPath);
            var inputBytes = Encoding.UTF8.GetByteCount(paramsJson ?? string.Empty);
            int outputBytes;
            if (outputSpilled && data is JObject spillObj)
            {
                var origToken = spillObj["result_bytes"] ?? spillObj["original_response_byte_count"];
                if (origToken != null && origToken.Type == JTokenType.Integer)
                {
                    var rawCount = origToken.Value<long>();
                    outputBytes = rawCount < 0 ? 0 : rawCount > int.MaxValue ? int.MaxValue : (int)rawCount;
                }
                else
                {
                    var safeSpill = ActivityCodeFormatter.TryResolveSafeSpillPath(rawSpillPath);
                    if (!string.IsNullOrEmpty(safeSpill) && File.Exists(safeSpill))
                        outputBytes = (int)Math.Min(int.MaxValue, new FileInfo(safeSpill).Length);
                    else
                        outputBytes = Encoding.UTF8.GetByteCount(resultJson ?? string.Empty);
                }
            }
            else
            {
                outputBytes = Encoding.UTF8.GetByteCount((ok ? resultJson : error) ?? string.Empty);
            }

            var outputTruncated = ok && !outputSpilled && resultJson != null && resultJson.Length > 10240;
            var sessionResult = resultJson != null && resultJson.Length > 10240
                ? resultJson.Substring(0, 10240) : resultJson;
            var callId = env.Id != Guid.Empty ? env.Id.ToString("N") : Guid.NewGuid().ToString("N");
            var catalogTool = ToolCatalogStore.FindTool(tool);

            var recordCalls = env.RecordCalls && !EnvFlag("BIMWRIGHT_INVENTOR_PLUGIN_DISABLE_CALL_LOG");
            McpLogger.Log(tool, paramsJson, ok, ms, error, codeSnippet, resultJson, enabled: recordCalls,
                callId: callId, inputBytes: inputBytes, outputBytes: outputBytes,
                outputTruncated: outputTruncated, outputSpilled: outputSpilled);
            if (recordCalls) SendCodeJournalGate.OnSendCodeLogged(tool, paramsJson, codeSnippet, ok, ms, error, resultJson);
            _sessionLog?.Add(new McpCallEntry
            {
                CallId = callId,
                ToolName = tool,
                ParamsJson = paramsJson,
                Success = ok,
                DurationMs = ms,
                ErrorMessage = error,
                CodeSnippet = codeSnippet,
                ResultJson = sessionResult,
                ToolDescription = env.Tool?.Description ?? catalogTool?.ShortDescriptionEn,
                ServerDescription = env.Tool?.FullDescriptionEn ?? catalogTool?.FullDescriptionEn,
                InputBytes = inputBytes,
                OutputBytes = outputBytes,
                OutputTruncated = outputTruncated,
                OutputSpilled = outputSpilled,
                SpillPath = rawSpillPath,
                IsReadOnly = env.Tool?.ReadOnly ?? handler?.IsReadOnly,
                Summary = SummaryGenerator.Generate(tool, paramsJson, sessionResult, ok, error),
            });
        }
        catch
        {
            // history is best effort — never disturb the command path
        }
    }

    /// <summary>
    /// Re-run executor for the History window (rvt-mcp parity: their window re-enqueues through
    /// the event handler + ExternalEvent; Inventor marshals through <see cref="InventorStaDispatcher"/>).
    /// Re-runs have no server call-log authorization. The window adds the in-memory
    /// session entry itself (marked re-run of #N), without persisting call or body logs.
    /// </summary>
    private async Task<InventorCommandResult> ReRunCommandAsync(string toolName, string? paramsJson)
    {
        JObject p;
        try { p = WireJson.LoadObject(paramsJson ?? "{}"); } catch { p = new JObject(); }
        var env = new InventorCommandEnvelope
        {
            Id = Guid.NewGuid(),
            Command = toolName,
            Params = p,
            TimeoutMs = 60000,
        };
        var ctx = new InventorCommandContext
        {
            ReadOnly = _options?.ReadOnly ?? false,
            EnableSendCode = _options?.EnableSendCode ?? false,
            EnableToolBaker = _options?.EnableToolBaker ?? true,
            InventorYear = _year,
            TargetId = _descriptor?.TargetId,
            Application = _app,
            Commands = _dispatcher?.Commands,
            StaQueue = _sta?.Stats,
            DeadlineUtc = DateTime.UtcNow.AddMilliseconds(env.TimeoutMs),
        };
        return await _sta!.InvokeAsync(() => _dispatcher!.Dispatch(ctx, env));
    }

    /// <summary>Ribbon or toast callback (any thread): show-or-focus on the history dispatcher; no COM access.</summary>
    private void ShowOrFocusHistoryWindow()
    {
        TriggerUpdateNoticeFromUi();
        var host = _historyHost;
        var log = _sessionLog;
        var dispatcher = _dispatcher;
        if (host == null || log == null || dispatcher == null) return;
        host.ShowOrFocus(() => new HistoryWindow(new HistoryRuntime(log, dispatcher, ReRunCommandAsync)));
    }

    /// <summary>
    /// Ribbon (any report) or a toast report row (that report): show-or-focus the Reports window on the history
    /// dispatcher. It reads the report files the server saved and never touches COM.
    /// </summary>
    private void ShowOrFocusReportsWindow(string? reportId) => _reports?.ShowOrFocus(reportId);

    /// <summary>STA: tell the Reports window which document is active, so "Open document" filters by it.</summary>
    private void PushReportsDocument() => PushReportsDocument(ActiveDocumentStamp.Read(_app));

    private void PushReportsDocument((string Id, string? Title, string? Path) stamp)
    {
        try { _reports?.SetActiveDocument(stamp.Title, stamp.Path); } catch { }
    }

    /// <summary>Any thread: process id and listener endpoint for the Reports window caption.</summary>
    private ReportHostStatus ReportsHostStatus()
    {
        var descriptor = _descriptor;
        var running = _server != null && descriptor != null;
        string? endpoint = null;
        if (descriptor != null)
            endpoint = string.Equals(descriptor.Transport, "pipe", StringComparison.OrdinalIgnoreCase)
                ? "Pipe:" + descriptor.PipeName
                : "TCP:127.0.0.1:" + descriptor.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new ReportHostStatus(OwnPid, running, endpoint);
    }

    /// <summary>
    /// Session log change → ribbon "History (N)". EntryAdded/Cleared fire on the history
    /// UI thread; the label update marshals to Inventor's STA, coalesced so bursts cost
    /// one hop.
    /// </summary>
    private void OnSessionEntryAdded(McpCallEntry entry) => PostHistoryCount();

    private void PostHistoryCount()
    {
        var sta = _sta;
        var ribbon = _ribbon;
        if (sta == null || ribbon == null) return;
        if (System.Threading.Interlocked.Exchange(ref _historyCountQueued, 1) != 0) return;
        try
        {
            _ = sta.InvokeAsync(() =>
            {
                System.Threading.Interlocked.Exchange(ref _historyCountQueued, 0);
                try { ribbon.SetHistoryCount(_sessionLog?.Count ?? 0); } catch { }
                return true;
            });
        }
        catch
        {
            System.Threading.Interlocked.Exchange(ref _historyCountQueued, 0);
        }
    }

    /// <summary>
    /// Listener thread, after the response was handed back. A toast must never change a command's outcome.
    /// <c>health</c> is a liveness probe, not agent work, so it gets no toast. Returns whether a card
    /// was retained for display — STA-independent commands report it as <c>toast_shown</c>.
    /// </summary>
    private bool NotifyToast(
        InventorCommandEnvelope env, CommandDispatcher dispatcher, bool ok, JToken? data, string? code, string? message, long ms)
    {
        var toasts = _toasts;
        if (toasts is null || env.Command == "health") return false;
        try
        {
            bool? isReadOnly = env.Tool?.ReadOnly ?? (dispatcher.Commands.TryGetValue(env.Command ?? "", out var handler) ? handler.IsReadOnly : null);
            return toasts.Notify(new ToastEvent(env.Command ?? "", ok, data, code, message, ms, isReadOnly,
                env.Tool?.Name, env.Tool?.Toolset, env.Tool?.Description, env.Tool?.TimeoutMs));
        }
        catch
        {
            return false;   // best effort
        }
    }

    /// <summary>STA only. Refreshes what the toast thread needs; skipped entirely while toasts are off.</summary>
    private void RefreshToastSnapshot(bool force = false)
    {
        var toasts = _toasts;
        if (toasts is null || (!force && !toasts.Enabled)) return;
        try
        {
            toasts.UpdateSnapshot(InventorUiSnapshotReader.Read(_app));
        }
        catch
        {
            // best effort
        }
    }

    private void OnCloseDocument(InvApi._Document document, string fullDocumentName, InvApi.EventTimingEnum timing,
        InvApi.NameValueMap context, out InvApi.HandlingCodeEnum handling)
    {
        handling = InvApi.HandlingCodeEnum.kEventNotHandled;
        if (timing == InvApi.EventTimingEnum.kAfter) { PushReportsDocument(); return; }   // e.g. the last document closed
        if (timing != InvApi.EventTimingEnum.kBefore) return;
        if (document is not null)
        {
            lock (_saveKeysGate) _pendingSaveKeys.Remove(document);
        }
        try { if (Bimwright.Ipt.Shared.Handlers.Core.ActiveDocumentStamp.KeyOf((InvApi.Document)document!) is { } key) DocumentIdTable.Shared.Forget(key); } catch { }
    }

    private void OnSaveDocument(InvApi._Document document, InvApi.EventTimingEnum timing,
        InvApi.NameValueMap context, out InvApi.HandlingCodeEnum handling)
    {
        handling = InvApi.HandlingCodeEnum.kEventNotHandled;
        if (document is null) return;
        if (timing == InvApi.EventTimingEnum.kBefore)
        {
            try
            {
                var beforeKey = ActiveDocumentStamp.KeyOf((InvApi.Document)document);
                if (!string.IsNullOrEmpty(beforeKey))
                {
                    lock (_saveKeysGate) _pendingSaveKeys[document] = beforeKey!;
                }
            }
            catch { }
            return;
        }

        if (timing == InvApi.EventTimingEnum.kAbort)
        {
            lock (_saveKeysGate) _pendingSaveKeys.Remove(document);
            return;
        }

        if (timing != InvApi.EventTimingEnum.kAfter) return;

        string? beforeKeySaved;
        lock (_saveKeysGate)
        {
            if (!_pendingSaveKeys.TryGetValue(document, out beforeKeySaved)) return;
            _pendingSaveKeys.Remove(document);
        }

        try
        {
            var afterKey = ActiveDocumentStamp.KeyOf((InvApi.Document)document);
            if (string.IsNullOrEmpty(afterKey) || string.Equals(beforeKeySaved, afterKey, StringComparison.Ordinal))
                return;

            var openKeys = CollectOpenDocumentKeys();
            if (openKeys is null) return;
            DocumentIdTable.Shared.HandleSaveTransition(beforeKeySaved, afterKey, openKeys);
        }
        catch { }
    }

    private List<string>? CollectOpenDocumentKeys()
    {
        try
        {
            var docs = _app?.Documents;
            if (docs is null) return null;
            var keys = new List<string>();
            foreach (InvApi.Document openDoc in docs)
            {
                var key = ActiveDocumentStamp.KeyOf(openDoc);
                if (!string.IsNullOrEmpty(key)) keys.Add(key!);
            }
            return keys;
        }
        catch { return null; }
    }

    /// <summary>A different view means a different anchor.</summary>
    private void OnActivateView(
        InvApi.View view, InvApi.EventTimingEnum timing, InvApi.NameValueMap context, out InvApi.HandlingCodeEnum handling)
    {
        handling = InvApi.HandlingCodeEnum.kEventNotHandled;
        if (timing != InvApi.EventTimingEnum.kAfter) return;
        try
        {
            RefreshToastSnapshot();
        }
        catch { }
        PushReportsDocument();
    }

    /// <summary>
    /// Health payload for the fast path: the STA thread did not answer in time, so report the
    /// queue counters without touching <c>Inventor.Application</c> (spec F2-b).
    /// </summary>
    private Newtonsoft.Json.Linq.JObject BusyHealthData(PluginOptions o, bool healthIsQueued = true)
        => new Newtonsoft.Json.Linq.JObject
        {
            ["inventor_year"] = o.Year,
            ["process_id"] = System.Diagnostics.Process.GetCurrentProcess().Id,
            ["has_active_document"] = null,
            ["document_type"] = null,
            ["display_unit_system"] = JValue.CreateNull(),
            ["sta_busy"] = true,
            // The queued health item itself still holds a slot — subtract it (same convention
            // as HealthHandler) so this reports *other* work backed up on the STA thread.
            ["pending_commands"] = Math.Max(0, (_sta?.Stats.PendingCommands ?? 0) - (healthIsQueued ? 1 : 0)),
            ["answered_without_sta"] = true,
            ["modal_dialog"] = ModalDialogProbe.Probe(),
        }.WithHostBusy(staBusy: true);

    /// <summary>Reads the active document's display name and full path (best effort) off the STA thread.</summary>
    private void ReadActiveDocument(out string? title, out string? path)
    {
        title = null;
        path = null;
        try
        {
            var doc = _app.ActiveDocument;
            if (doc != null)
            {
                title = doc.DisplayName;
                try { var p = doc.FullFileName; path = string.IsNullOrEmpty(p) ? null : p; } catch { }
            }
        }
        catch
        {
            // no active document / API not ready — leave nulls.
        }
    }

    public void Deactivate()
    {
        StopToastSnapshotTimer();
        try { _connectionWatch?.Dispose(); } catch { }   // 0. stop the attach watch before the transport dies
        _server?.Dispose();                             // Refuse teardown/reuse if the listener failed to stop.
        try
        {
            if (_appEvents != null)
            {
                _appEvents.OnActivateView -= OnActivateView;
                if (_closeDocumentHooked) _appEvents.OnCloseDocument -= OnCloseDocument;
                _closeDocumentHooked = false;
                if (_saveDocumentHooked) _appEvents.OnSaveDocument -= OnSaveDocument;
                _saveDocumentHooked = false;
            }
        }
        catch { }
        lock (_saveKeysGate) _pendingSaveKeys.Clear();
        try { _toasts?.Dispose(); } catch { }            // 2. close toast windows on their thread, stop it
        _reports?.Dispose();
        _reports = null;                                // no new Reports window once the history thread stops
        try { _historyHost?.Shutdown(); } catch { }      // 3. close history window on its thread, stop it
        try { _ribbon?.Remove(); } catch { }             // 4. ribbon (STA)
        try { _descriptorWriter?.Dispose(); } catch { }
        try { _sta?.Dispose(); } catch { }
        if (_sessionLog != null)
        {
            _sessionLog.EntryAdded -= OnSessionEntryAdded;
            _sessionLog.Cleared -= PostHistoryCount;
            _sessionLog.Refreshed -= PostHistoryCount;
        }
        _server = null;
        _connectionWatch = null;
        _descriptorWriter = null;
        _sta = null;
        _descriptor = null;
        _toasts = null;
        _ribbon = null;
        _historyHost = null;
        _sessionLog = null;
        _dispatcher = null;
        _appEvents = null;
        _app = null!;
        GC.Collect();
    }

    public object Automation => null!;

    public void ExecuteCommand(int commandID) { }   // legacy no-op

    private static string Err(Guid id, string code, string message, InventorResponseMeta meta)
        => JsonConvert.SerializeObject(InventorCommandResult.Fail(id, code, Bimwright.Ipt.Shared.Security.ErrorSanitizer.Sanitize(message), meta));

    private static bool EnvFlag(string name)
    {
        var v = Environment.GetEnvironmentVariable(name);
        return !string.IsNullOrEmpty(v) &&
            (v!.Equals("1", StringComparison.OrdinalIgnoreCase) ||
             v.Equals("true", StringComparison.OrdinalIgnoreCase) ||
             v.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
             v.Equals("on", StringComparison.OrdinalIgnoreCase));
    }
}
#endif
