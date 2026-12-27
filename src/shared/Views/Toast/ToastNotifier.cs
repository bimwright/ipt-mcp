#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Localization;

namespace Bimwright.Ipt.Shared.Views.Toast;

/// <summary>
/// Listener-side front door. All host data is captured as a DTO on Inventor's STA; notifications
/// and task reports never wait for the Inventor command queue.
/// </summary>
internal sealed class ToastNotifier : IDisposable
{
    private const int ConnectionSeconds = 6;
    private const int ToggleSeconds = 3;
    private const int PreviewSeconds = 4;

    private readonly object _gate = new();
    private readonly ActivityAggregator _activity;
    private volatile int _idleSeconds;
    private readonly string _identity;
    private readonly Action<string> _openReport;
    private readonly Action? _openSettings;
    private readonly object _positionSaveGate = new();
    private int _positionSaveGeneration;
    private volatile int _glassOpacity = PreferenceValues.DefaultToastOpacityPercent;
    private volatile string _toastTheme = PreferenceValues.DefaultToastTheme;
    private readonly string? _configPath;
    private volatile string? _agentName;
    private ToastHost? _host;
    private bool _disposed;
    private volatile bool _enabled;
    private volatile bool _showBranding;
    private ToastPositionOptions _position = new();
    public Func<ToastPositionOptions, bool>? SavePosition { get; set; }
    public ToastPositionOptions Position
    {
        get => _position;
        set { lock (_gate) { _position = value; _host?.SetPosition(value); } }
    }

    public bool SetPosition(ToastPositionOptions value)
    {
        // A pending drag-release save is older than this choice; invalidate it before waiting on the lock.
        Interlocked.Increment(ref _positionSaveGeneration);
        lock (_positionSaveGate)
        {
            Position = value;
            return SavePosition?.Invoke(value) ?? false;
        }
    }

    /// <summary>
    /// A drag dropped the card. Saved off the toast thread so the drop never stalls the card's animations;
    /// only the newest drop is written.
    /// </summary>
    internal void SetPositionFromCard(ToastPositionOptions value)
    {
        Position = value;
        var save = SavePosition;
        if (save == null) return;
        var generation = Interlocked.Increment(ref _positionSaveGeneration);
        Task.Run(() =>
        {
            lock (_positionSaveGate)
            {
                if (generation != Volatile.Read(ref _positionSaveGeneration)) return;
                if (!save(value))
                    System.Diagnostics.Trace.WriteLine($"[ipt-mcp] Toast position could not be saved to '{_configPath}'.");
            }
        });
    }

    /// <summary>Glass opacity in percent (50-100, step 2).</summary>
    public int GlassOpacity => _glassOpacity;

    /// <summary>
    /// Applies the glass opacity now. With <paramref name="showPreview"/> an open card stays open (a status card
    /// shows the new value) or a short preview card opens, so the user judges it over Inventor. Not saved here.
    /// </summary>
    public void SetGlassOpacity(int percent, bool showPreview = false)
    {
        _glassOpacity = PreferenceValues.ToastOpacityPercent(percent);
        _host?.SetGlassOpacity(_glassOpacity);
        if (showPreview)
            ShowPreview(() => new ActivityStatusText(L.T("settings.toast.opacity"), _glassOpacity + "%"));
    }

    /// <summary>"light" (default) or "dark"; legacy "auto" reads as "light".</summary>
    public string ToastTheme => _toastTheme;

    /// <summary>Applies the glass theme now; <paramref name="showPreview"/> as for <see cref="SetGlassOpacity"/>.</summary>
    public void SetToastTheme(string theme, bool showPreview = false)
    {
        _toastTheme = PreferenceValues.ToastTheme(theme);
        _host?.SetToastTheme(_toastTheme);
        if (showPreview)
            ShowPreview(() => new ActivityStatusText(L.T("settings.toast.theme"), L.T("settings.toast.theme." + _toastTheme)));
    }

    /// <summary>Like <see cref="NotifyToggle"/>: allowed while notifications are off, never covers activity.</summary>
    private void ShowPreview(Func<ActivityStatusText> text)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || !CanCreate()) return;
                var host = EnsureHost();
                var copy = text();
                if (_activity.IsShowingStatus)
                {
                    if (_activity.UpdateVisibleStatus(copy.Title, copy.Body, PreviewSeconds, text)) host.RequestRender();
                    return;
                }
                if (_activity.HasVisibleCard)
                {
                    _activity.RearmVisible();
                    return;
                }
                if (_activity.ShowStatus(copy.Title, copy.Body, PreviewSeconds, text)) host.RequestRender();
            }
        }
        catch { }
    }
    private volatile InventorUiSnapshot _ui = InventorUiSnapshot.Empty;
    private string? _pendingConnection;
    private DailyReadyNotice? _ready;   // null once this session is decided

    /// <param name="openSettings">
    /// The expanded card's Settings gear (toast thread): the host opens the Status dialog the way the ribbon
    /// Status button does. Null hides the gear.
    /// </param>
    /// <param name="ready">Tests pass their own state file; null uses the one all Inventor sessions share.</param>
    public ToastNotifier(bool enabled, string identity, Action<string> openReport,
        int idleSeconds = ToastConfigStore.DefaultIdleSeconds, string? configPath = null,
        Action? openSettings = null, DailyReadyNotice? ready = null)
    {
        _idleSeconds = ToastConfigStore.NormalizeIdleSeconds(idleSeconds);
        _activity = new ActivityAggregator(() => _idleSeconds);
        _enabled = enabled;
        _identity = identity;
        _openReport = openReport;
        _openSettings = openSettings;
        _configPath = configPath;
        _ready = ready ?? new DailyReadyNotice();
    }

    public int IdleSeconds => _idleSeconds;
    public bool IsPaused => ToastSnooze.IsActive(_configPath);
    private bool IsActiveGate => _enabled && !IsPaused;

    /// <summary>
    /// Agent of the MCP call about to run, from the gateway's clientInfo.name ("claude-code" -> "Claude").
    /// A gateway that sends no name clears it, so the title never shows a stale agent.
    /// </summary>
    public void SetAgent(string? clientName)
    {
        var agent = AgentDisplayName.For(clientName);
        _agentName = agent;
        _host?.SetAgentName(agent);
    }

    /// <summary>Status "Pause for today": saved for every Inventor on this machine; the open card closes now.</summary>
    public bool PauseForToday()
    {
        var saved = ToastSnooze.PauseForToday(_configPath);
        lock (_gate)
        {
            if (_disposed) return saved;
            _pendingConnection = null;
            ResetCard();
        }
        return saved;
    }

    /// <summary>
    /// The expanded card's Pause / Resume: saved for every Inventor on this machine. The open card stays, so a
    /// mis-click can be undone with Resume; while paused, new results do not reach it.
    /// </summary>
    private bool SetPausedFromCard(bool paused)
    {
        var saved = paused ? ToastSnooze.PauseForToday(_configPath) : ToastSnooze.Resume(_configPath);
        if (!saved)
            System.Diagnostics.Trace.WriteLine(
                $"[ipt-mcp] Toast {(paused ? "pause" : "resume")} could not be saved to '{_configPath}'.");
        return ToastSnooze.IsActive(_configPath);
    }

    /// <summary>Ends a pause early (Status checkbox, or ribbon toggle while paused).</summary>
    public bool ResumeFromPause()
    {
        var saved = ToastSnooze.Resume(_configPath);
        NotifyToggle(saved);
        return saved;
    }

    // The card reads the setting when a result or pointer leave rearms its deadline.
    public void SetIdleSeconds(int seconds) => _idleSeconds = ToastConfigStore.NormalizeIdleSeconds(seconds);

    public bool Enabled
    {
        get => _enabled;
        set
        {
            lock (_gate)
            {
                if (_disposed) return;
                _enabled = value;
                _pendingConnection = null;
                ResetCard();
            }
        }
    }

    /// <summary>
    /// Closes the card now. Reset returns false while a burst still holds the render claim, so always post:
    /// otherwise the card would stay until that burst's trailing render.
    /// </summary>
    private void ResetCard()
    {
        _activity.Reset();
        _host?.RequestRender();
    }
    public bool ShowBranding
    {
        get => _showBranding;
        set { lock (_gate) { _showBranding = value; _host?.SetShowBranding(value); } }
    }
    public bool HasVisibleSnapshot => _ui.AppVisible && _ui.MainHwnd != 0;

    public void UpdateSnapshot(InventorUiSnapshot ui)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _ui = ui;
            _host?.SetSnapshot(ui);
            if (_pendingConnection != null && CanShowStatus())
            {
                var info = _pendingConnection;
                _pendingConnection = null;
                NotifyConnection(info);
            }
        }
    }

    /// <summary>Separate status, never an operation count and never covers open activity.</summary>
    public bool NotifyConnection(string connectionInfo)
    {
        try
        {
            lock (_gate)
            {
                if (!IsActiveGate || _disposed) return false;
                if (!CanShowStatus()) { _pendingConnection = connectionInfo; return false; }
                var host = EnsureHost();
                ActivityStatusText Copy() => new(L.T("toast.connected.title"),
                    L.T("toast.connected.summary") + " · " + connectionInfo);
                var copy = Copy();
                var post = _activity.ShowStatus(copy.Title, copy.Body, ConnectionSeconds, Copy);
                if (post) host.RequestRender();
                return post;
            }
        }
        catch { return false; }
    }

    /// <summary>
    /// "ipt-mcp is ready" in the first Inventor session of the day; see <see cref="DailyReadyNotice"/>. Called about
    /// once a second off Inventor's STA. Like every status card it never covers open activity, and a connection
    /// replaces it.
    /// </summary>
    public void ShowReadyOncePerDay(string host, bool mcpRunning)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || _ready == null) return;
                // While notifications are off the window snapshot is not refreshed, so waiting for a usable frame would
                // leave this session undecided and open the card late, when they are turned on again. Decide now: silent.
                var active = IsActiveGate;
                var frameUsable = !active || CanShowStatus();
                var show = _ready.ShouldShow(mcpRunning, frameUsable, () => active);
                if (mcpRunning && frameUsable) _ready = null; // decided: no need to read the pause setting every second
                // An "Agent connected" card that waited for this window already says that ipt-mcp is ready.
                if (!show || _activity.IsShowingStatus) return;
                var toast = EnsureHost();
                ActivityStatusText Copy() => new(L.T("toast.connected.summary"), host);
                if (_activity.ShowStatus(Copy().Title, host, DailyReadyNotice.Seconds, Copy)) toast.RequestRender();
            }
        }
        catch { }
    }

    /// <summary>One on/off confirmation is allowed even when notifications have just been disabled.</summary>
    public void NotifyToggle(bool persisted)
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || !CanCreate()) return;
                var host = EnsureHost();
                var key = _enabled ? "toast.status.enabled" : "toast.status.disabled";
                ActivityStatusText Copy() => new(L.T(key),
                    L.T(key + ".summary") + (persisted ? "" : " · " + L.T("toast.status.saveFailed")));
                var copy = Copy();
                _activity.ShowStatus(copy.Title, copy.Body, ToggleSeconds, Copy);
                // Reset and status can share one coalesced render, but startup may not have had a host
                // when Reset claimed it. Always post here so the status cannot get stranded.
                host.RequestRender();
            }
        }
        catch { }
    }

    /// <summary>
    /// True means retained for display (including while minimized/modal/background), not already painted.
    /// This is the wire contract of report_task_result.toast_shown. Off/invisible/disposed returns false.
    /// </summary>
    public bool Notify(ToastEvent e)
    {
        if (!IsActiveGate || e.Command == "health") return false;
        try
        {
            lock (_gate)
            {
                if (!IsActiveGate || _disposed || !CanCreate()) return false;
                var model = ToastContentBuilder.Build(e); // includes soft-failure normalization
                var host = EnsureHost();
                if (_activity.Record(model, ToastHost.FrameUsable(_ui))) host.RequestResultRender();
                return true;
            }
        }
        catch { return false; }
    }

    private bool CanCreate() => ToastVisibility.ShouldCreate(_ui.AppVisible, _ui.MainHwnd,
        ToastNative.MainState(new IntPtr(_ui.MainHwnd)));

    /// <summary>A status card is not parked, so it waits for a frame that is on screen and usable.</summary>
    private bool CanShowStatus() => CanCreate() && ToastHost.FrameUsable(_ui);

    private ToastHost EnsureHost()
    {
        if (_host != null) return _host;
        _host = new ToastHost(_ui, _activity, _identity, _openReport, _showBranding,
            agentName: _agentName,
            isPaused: _configPath == null ? null : () => ToastSnooze.IsActive(_configPath),
            setPaused: _configPath == null ? null : SetPausedFromCard,
            openSettings: _openSettings);
        _host.SetPosition(_position, SetPositionFromCard);
        _host.SetGlassOpacity(_glassOpacity);
        _host.SetToastTheme(_toastTheme);
        _host.RequestRender(); // drains a Reset that claimed the render slot before the host existed
        return _host;
    }

    public void Dispose()
    {
        ToastHost? host;
        lock (_gate)
        {
            _disposed = true;
            _pendingConnection = null;
            _activity.Reset();
            host = _host;
            _host = null;
        }
        host?.Shutdown();
    }
}
#endif
