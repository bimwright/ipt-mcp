using System;
using System.Globalization;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Shared.Presentation.Status;

/// <summary>Everything the Status window shows, read at one moment.</summary>
public sealed record StatusSnapshot(
    string TargetId,
    bool ListenerRunning,
    DateTime? LastCall,
    string Transport,
    string? PipeName,
    int Port,
    bool SendCodeEnabled,
    bool ReadOnly,
    string ConfigPath,
    string Language,
    bool ToastsOn,
    bool ToastsSetByEnvironment,
    bool Paused,
    bool ShowBranding,
    string Theme,
    int Opacity,
    ToastPositionOptions Position,
    int IdleSeconds);

/// <summary>
/// The host side of the Status window. Every member is called on the window's own thread and returns without waiting
/// for Inventor. A setter returns false when the choice could not be saved.
/// </summary>
public interface IStatusRuntime
{
    StatusSnapshot Read();
    bool SetLanguage(string preference);
    bool SetToastsOn(bool on);
    bool SetPaused(bool paused);
    bool SetBranding(bool show);
    bool SetTheme(string theme);
    /// <summary>Shows the glass opacity on the card while the slider moves; nothing is saved.</summary>
    void PreviewOpacity(int percent);
    bool SaveOpacity(int percent);
    bool SetPosition(ToastPositionOptions position);
    bool SetIdleSeconds(int seconds);
}

/// <summary>Copy of the Status window that depends on the state. Host-free so it is unit-tested.</summary>
public static class StatusText
{
    public static string State(StatusSnapshot s) => L.T(s.ListenerRunning ? "status.state.ready" : "status.state.stopped");

    /// <summary>
    /// The gateway opens a connection for each call and closes it, so "connected" would nearly always read as no.
    /// The time of the last call is what tells the user that an agent reaches this Inventor.
    /// </summary>
    public static string LastCall(StatusSnapshot s, DateTime now) =>
        s.LastCall is not { } call ? L.T("status.lastCall.none")
        : call.Date == now.Date ? call.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
        : L.Date(call) + call.ToString(" HH:mm", CultureInfo.InvariantCulture);

    public static bool IsPipe(StatusSnapshot s) =>
        string.Equals(s.Transport, "pipe", StringComparison.OrdinalIgnoreCase);

    public static string TransportKind(StatusSnapshot s) => IsPipe(s) ? L.T("status.transport.pipe") : "TCP";

    public static string EndpointLabel(StatusSnapshot s) => L.T(IsPipe(s) ? "status.transport.pipeName" : "status.transport.port");

    public static string Endpoint(StatusSnapshot s) =>
        IsPipe(s) ? s.PipeName ?? "" : s.Port.ToString(CultureInfo.InvariantCulture);

    /// <summary>"2.6.2+4b95fdcb66…" as "2.6.2 (4b95fdc)": a build from master carries the last release number, so the commit tells them apart.</summary>
    public static string Version(string informationalVersion)
    {
        var plus = informationalVersion.IndexOf('+');
        if (plus < 0) return informationalVersion;
        var commit = informationalVersion.Substring(plus + 1);
        return informationalVersion.Substring(0, plus) + " (" + commit.Substring(0, Math.Min(7, commit.Length)) + ")";
    }

    public static string OnOff(bool on) => L.T(on ? "status.on" : "status.off");
}
