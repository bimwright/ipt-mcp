using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Presentation.Status;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

/// <summary>An add-in in memory. With <see cref="CanSave"/> false it behaves like a config file that cannot be written.</summary>
internal sealed class FakeStatusRuntime : IStatusRuntime
{
    public StatusSnapshot State = new("inventor-2026-4242", true, null, "pipe", "BimwrightInventor-4242", 0, true, false,
        @"C:\Users\user\AppData\Local\Bimwright\ipt-mcp\iptmcp.config.json", L.English, true, false, false, false,
        PreferenceValues.ToastThemeLight, 80, new ToastPositionOptions(), 20);

    public bool CanSave = true;
    /// <summary>Every setter the window called, in order.</summary>
    public readonly List<string> Calls = new();
    public readonly List<int> Previews = new();
    public readonly List<int> SavedOpacity = new();
    public Func<string, bool>? OnLanguage;
    public Func<bool, bool>? OnPaused;
    public Func<bool>? ReadPaused;
    public Func<int, bool>? OnIdleSeconds;
    public Func<int>? ReadIdleSeconds;

    public StatusSnapshot Read() => State with
    {
        Paused = ReadPaused?.Invoke() ?? State.Paused,
        IdleSeconds = ReadIdleSeconds?.Invoke() ?? State.IdleSeconds,
    };

    public bool SetLanguage(string preference)
    {
        Calls.Add(nameof(SetLanguage));
        State = State with { Language = preference };
        if (OnLanguage != null) return OnLanguage(preference);
        L.SetPreference(preference);
        return CanSave;
    }

    public bool SetToastsOn(bool on) { Calls.Add(nameof(SetToastsOn)); State = State with { ToastsOn = on }; return CanSave; }

    // A pause and a duration that cannot be saved do not take effect; the other choices last for the session.
    public bool SetPaused(bool paused)
    {
        Calls.Add(nameof(SetPaused));
        if (OnPaused != null) return OnPaused(paused);
        if (CanSave) State = State with { Paused = paused };
        return CanSave;
    }

    public bool SetIdleSeconds(int seconds)
    {
        Calls.Add(nameof(SetIdleSeconds));
        if (OnIdleSeconds != null) return OnIdleSeconds(seconds);
        if (CanSave) State = State with { IdleSeconds = seconds };
        return CanSave;
    }

    public bool SetBranding(bool show) { Calls.Add(nameof(SetBranding)); State = State with { ShowBranding = show }; return CanSave; }
    public bool SetTheme(string theme) { Calls.Add(nameof(SetTheme)); State = State with { Theme = theme }; return CanSave; }
    public void PreviewOpacity(int percent) { Calls.Add(nameof(PreviewOpacity)); Previews.Add(percent); State = State with { Opacity = percent }; }
    public bool SaveOpacity(int percent) { Calls.Add(nameof(SaveOpacity)); SavedOpacity.Add(percent); return CanSave; }
    public bool SetPosition(ToastPositionOptions position) { Calls.Add(nameof(SetPosition)); State = State with { Position = position }; return CanSave; }
}
