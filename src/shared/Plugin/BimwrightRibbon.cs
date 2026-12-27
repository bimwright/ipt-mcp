#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bimwright.Ipt.Shared.Localization;
using InvApi = global::Inventor;

namespace Bimwright.Ipt.Shared.Plugin;

/// <summary>
/// "Bimwright ▸ MCP" ribbon panel in ZeroDoc/Part/Assembly/Drawing (spike 1a verified these four), laid out
/// like rvt-mcp's: small buttons with drawn icons in two stacks, <b>Toasts</b> (ButtonDefinition.Pressed, no idle
/// polling) / <b>History</b> (the session call count) / <b>Toast Brand</b>, then <b>Reports</b> (saved agent
/// reports) / <b>Status</b>.
/// Inventor STA only. Rebuilt when the user resets the ribbon.
/// </summary>
internal sealed class BimwrightRibbon
{
    private static readonly string[] RibbonNames = { "ZeroDoc", "Part", "Assembly", "Drawing" };
    private const string TabId = "Bimwright_Ipt_Tab";
    private const string PanelId = "Bimwright_Ipt_Panel";
    private const string ToggleId = "Bimwright_Ipt_ToastToggle";
    private const string StatusId = "Bimwright_Ipt_Status";
    private const string BrandId = "Bimwright_Ipt_ToastBrand";
    private const string HistoryId = "Bimwright_Ipt_History";
    private const string ReportsId = "Bimwright_Ipt_Reports";

    private readonly InvApi.Application _app;
    private readonly string _clientId;
    private readonly Func<bool> _isOn;
    private readonly Action<bool> _setOn;
    private readonly Func<string> _statusText;
    private readonly Action _onHistory;
    private readonly Func<int> _historyCount;
    private readonly Func<bool> _isBrandOn;
    private readonly Action<bool> _setBrandOn;
    private readonly Func<Bimwright.Ipt.Shared.Views.Toast.ToastPositionOptions>? _position;
    private readonly Func<Bimwright.Ipt.Shared.Views.Toast.ToastPositionOptions, bool>? _savePosition;
    private readonly Func<int>? _idleSeconds;
    private readonly Func<int, bool>? _saveIdleSeconds;
    private readonly Func<bool>? _isPaused;
    private readonly Func<bool, bool>? _setPaused;
    private readonly Action? _onReports;
    private readonly ToastAppearanceControls? _appearance;
    private readonly LanguageControls? _languageControls;

    /// <summary>
    /// Inventor sets a button's caption only when the definition is created, so the whole panel keeps the language it
    /// was built in until Inventor restarts. The History button is recreated on every count change; reading the live
    /// language there would leave one button in another language than the rest.
    /// </summary>
    private readonly string _language = L.Language;
    private InvApi.ButtonDefinition? _brand;
    private InvApi.ButtonDefinition? _reports;
    private InvApi.ButtonDefinition? _toggle;
    private InvApi.ButtonDefinition? _status;
    private InvApi.ButtonDefinition? _history;
    private readonly List<InvApi.CommandControl> _historyControls = new();
    private int _lastHistoryCount = -1;
    private InvApi.UserInterfaceEvents? _uiEvents;

    public BimwrightRibbon(InvApi.Application app, string clientId, Func<bool> isOn, Action<bool> setOn,
        Func<string> statusText, Action onHistory, Func<int> historyCount,
        Func<bool> isBrandOn, Action<bool> setBrandOn,
        Func<Bimwright.Ipt.Shared.Views.Toast.ToastPositionOptions>? position = null,
        Func<Bimwright.Ipt.Shared.Views.Toast.ToastPositionOptions, bool>? savePosition = null,
        Func<int>? idleSeconds = null, Func<int, bool>? saveIdleSeconds = null,
        Func<bool>? isPaused = null, Func<bool, bool>? setPaused = null,
        Action? onReports = null, ToastAppearanceControls? appearance = null,
        LanguageControls? language = null)
    {
        _app = app;
        _clientId = clientId;
        _isOn = isOn;
        _setOn = setOn;
        _statusText = statusText;
        _onHistory = onHistory;
        _historyCount = historyCount;
        _isBrandOn = isBrandOn;
        _setBrandOn = setBrandOn;
        _position = position;
        _savePosition = savePosition;
        _idleSeconds = idleSeconds;
        _saveIdleSeconds = saveIdleSeconds;
        _isPaused = isPaused;
        _setPaused = setPaused;
        _onReports = onReports;
        _appearance = appearance;
        _languageControls = language;
    }

    /// <summary>Idempotent: also used after a ribbon reset.</summary>
    public void Build()
    {
        var defs = _app.CommandManager.ControlDefinitions;
        if (_toggle == null)
        {
            _toggle = Existing(defs, ToggleId) ?? defs.AddButtonDefinition(
                Text("ribbon.toasts.text"), ToggleId, InvApi.CommandTypesEnum.kQueryOnlyCmdType, _clientId,
                Text("ribbon.toasts.description"),
                Text("ribbon.toasts.tooltip"),
                RibbonIcons.Picture(RibbonIconArt.Toasts, 16), RibbonIcons.Picture(RibbonIconArt.Toasts, 32),
                InvApi.ButtonDisplayEnum.kAlwaysDisplayText);
            _toggle.OnExecute += OnToggle;
        }
        if (_brand == null)
        {
            _brand = Existing(defs, BrandId) ?? defs.AddButtonDefinition(
                Text("ribbon.brand.text"), BrandId, InvApi.CommandTypesEnum.kQueryOnlyCmdType, _clientId,
                Text("ribbon.brand.description"),
                Text("ribbon.brand.tooltip"),
                RibbonIcons.Picture(RibbonIconArt.Brand, 16), RibbonIcons.Picture(RibbonIconArt.Brand, 32),
                InvApi.ButtonDisplayEnum.kAlwaysDisplayText);
            _brand.OnExecute += OnBrand;
        }
        _brand.Pressed = _isBrandOn();
        _brand.Enabled = _isOn();
        if (_status == null)
        {
            _status = Existing(defs, StatusId) ?? defs.AddButtonDefinition(
                Text("ribbon.settings.text"), StatusId, InvApi.CommandTypesEnum.kQueryOnlyCmdType, _clientId,
                Text("ribbon.status.description"),
                Text("ribbon.status.tooltip"),
                RibbonIcons.Picture(RibbonIconArt.Status, 16), RibbonIcons.Picture(RibbonIconArt.Status, 32),
                InvApi.ButtonDisplayEnum.kAlwaysDisplayText);
            _status.OnExecute += OnStatus;
        }
        if (_reports == null && _onReports != null)
        {
            _reports = Existing(defs, ReportsId) ?? defs.AddButtonDefinition(
                Text("ribbon.reports.text"), ReportsId, InvApi.CommandTypesEnum.kQueryOnlyCmdType, _clientId,
                Text("ribbon.reports.description"),
                Text("ribbon.reports.tooltip"),
                RibbonIcons.Picture(RibbonIconArt.Reports, 16), RibbonIcons.Picture(RibbonIconArt.Reports, 32),
                InvApi.ButtonDisplayEnum.kAlwaysDisplayText);
            _reports.OnExecute += OnReports;
        }
        // History caption carries the live count ("History (N)"). Inventor DisplayName is
        // creation-time only, so the definition is (re)made with the current count baked in.
        _historyControls.Clear();
        RebuildHistoryDefinition(HistoryCaption(_historyCount()));
        _toggle.Pressed = _isOn();
        _lastHistoryCount = _historyCount();

        var ui = _app.UserInterfaceManager;
        foreach (var name in RibbonNames)
        {
            try
            {
                var tabs = ui.Ribbons[name].RibbonTabs;
                var tab = FindTab(tabs, TabId + "_" + name) ?? tabs.Add("Bimwright", TabId + "_" + name, _clientId, "", false, false);
                var panel = FindPanel(tab.RibbonPanels, PanelId + "_" + name) ?? tab.RibbonPanels.Add("MCP", PanelId + "_" + name, _clientId, "", false);
                if (panel.CommandControls.Count == 0)
                {
                    // Small buttons stack three to a column: Toasts / History / Toast Brand, then Reports / Status.
                    panel.CommandControls.AddButton(_toggle, false, true, "", false);
                    _historyControls.Add(panel.CommandControls.AddButton(_history, false, true, "", false));
                    panel.CommandControls.AddButton(_brand, false, true, "", false);
                    if (_reports != null) panel.CommandControls.AddButton(_reports, false, true, "", false);
                    panel.CommandControls.AddButton(_status, false, true, "", false);
                }
            }
            catch
            {
                // one environment failing must not block the others
            }
        }

        if (_uiEvents == null)
        {
            _uiEvents = ui.UserInterfaceEvents;
            _uiEvents.OnResetRibbonInterface += OnResetRibbonInterface;
        }
    }

    public void Remove()
    {
        try { if (_uiEvents != null) _uiEvents.OnResetRibbonInterface -= OnResetRibbonInterface; } catch { }
        foreach (var name in RibbonNames)
        {
            try { FindTab(_app.UserInterfaceManager.Ribbons[name].RibbonTabs, TabId + "_" + name)?.Delete(); } catch { }
        }
        try { if (_toggle != null) { _toggle.OnExecute -= OnToggle; _toggle.Delete(); } } catch { }
        try { if (_status != null) { _status.OnExecute -= OnStatus; _status.Delete(); } } catch { }
        try { if (_history != null) { _history.OnExecute -= OnHistory; _history.Delete(); } } catch { }
        try { if (_brand != null) { _brand.OnExecute -= OnBrand; _brand.Delete(); } } catch { }
        try { if (_reports != null) { _reports.OnExecute -= OnReports; _reports.Delete(); } } catch { }
        _brand = null;
        _reports = null;
        _toggle = null;
        _status = null;
        _history = null;
        _historyControls.Clear();
        _lastHistoryCount = -1;
        _uiEvents = null;
    }

    private void OnToggle(InvApi.NameValueMap context)
    {
        try
        {
            if (_isOn() && _isPaused?.Invoke() == true)
            {
                _toggle!.Pressed = true;
                _setPaused?.Invoke(false);
                if (_brand != null) _brand.Enabled = true;
                return;
            }
            var on = !_toggle!.Pressed;
            _toggle.Pressed = on;
            _setOn(on);
            if (_brand != null) _brand.Enabled = on;
        }
        catch { }
    }

    private void OnBrand(InvApi.NameValueMap context)
    {
        try
        {
            var show = !_brand!.Pressed;
            _brand.Pressed = show;
            _setBrandOn(show);
        }
        catch { }
    }

    private void OnStatus(InvApi.NameValueMap context) => ShowStatus();

    private bool _statusOpen;

    /// <summary>
    /// Inventor STA only: the Status dialog, from the ribbon button or the toast's Settings gear (posted to the STA).
    /// A second request while it is open does nothing: the dialog's modal loop also runs posted STA work.
    /// </summary>
    public void ShowStatus()
    {
        if (_statusOpen) return;
        _statusOpen = true;
        try
        {
            using var dialog = new ToastPositionForm(_statusText(), _position, _savePosition,
                _idleSeconds, _saveIdleSeconds, _isOn, _isPaused, _setPaused, _appearance, _languageControls);
            dialog.ShowDialog(new Win32Owner(new IntPtr(_app.MainFrameHWND)));
        }
        catch { }
        finally { _statusOpen = false; }
    }

    /// <summary>"History (N)" — the live session call count, like rvt-mcp's ribbon label.
    /// Inventor has no settable caption on a ribbon control, so the definition + its bound
    /// controls are recreated in place on each count change (STA thread, cheap COM calls).</summary>
    public void SetHistoryCount(int count)
    {
        if (count == _lastHistoryCount) return;
        _lastHistoryCount = count;
        try
        {
            var caption = HistoryCaption(count);
            foreach (var c in _historyControls) { try { c.Delete(); } catch { } }
            _historyControls.Clear();
            RebuildHistoryDefinition(caption);
            foreach (var name in RibbonNames)
            {
                try
                {
                    var tab = FindTab(_app.UserInterfaceManager.Ribbons[name].RibbonTabs, TabId + "_" + name);
                    var panel = tab == null ? null : FindPanel(tab.RibbonPanels, PanelId + "_" + name);
                    if (panel != null) _historyControls.Add(AddHistoryAfterToasts(panel));
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>The recreated History button goes back to its place in the stack, right after Toasts.</summary>
    private InvApi.CommandControl AddHistoryAfterToasts(InvApi.RibbonPanel panel)
    {
        try { return panel.CommandControls.AddButton(_history, false, true, ToggleId, false); }
        catch { return panel.CommandControls.AddButton(_history, false, true, "", false); }
    }

    private string HistoryCaption(int count) => count > 0
        ? L.TIn(_language, "ribbon.history.text.count", ("count", count))
        : Text("ribbon.history.text");

    private string Text(string key) => L.TIn(_language, key);

    private void RebuildHistoryDefinition(string caption)
    {
        var defs = _app.CommandManager.ControlDefinitions;
        var old = _history ?? Existing(defs, HistoryId);
        if (old != null)
        {
            try { old.OnExecute -= OnHistory; old.Delete(); } catch { }
            _history = null;
        }
        _history = defs.AddButtonDefinition(
            caption, HistoryId, InvApi.CommandTypesEnum.kQueryOnlyCmdType, _clientId,
            Text("ribbon.history.description"),
            Text("ribbon.history.tooltip"),
            RibbonIcons.Picture(RibbonIconArt.History, 16), RibbonIcons.Picture(RibbonIconArt.History, 32),
            InvApi.ButtonDisplayEnum.kAlwaysDisplayText);
        _history.OnExecute += OnHistory;
    }

    private void OnHistory(InvApi.NameValueMap context)
    {
        try { _onHistory(); } catch { }
    }

    private void OnReports(InvApi.NameValueMap context)
    {
        try { _onReports?.Invoke(); } catch { }
    }

    private void OnResetRibbonInterface(InvApi.NameValueMap context)
    {
        try { Build(); } catch { }
    }

    private static InvApi.ButtonDefinition? Existing(InvApi.ControlDefinitions defs, string id)
    {
        try { return (InvApi.ButtonDefinition)defs[id]; } catch { return null; }
    }

    private static InvApi.RibbonTab? FindTab(InvApi.RibbonTabs tabs, string id)
    {
        foreach (InvApi.RibbonTab t in tabs)
            if (t.InternalName == id) return t;
        return null;
    }

    private static InvApi.RibbonPanel? FindPanel(InvApi.RibbonPanels panels, string id)
    {
        foreach (InvApi.RibbonPanel p in panels)
            if (p.InternalName == id) return p;
        return null;
    }

    private sealed class Win32Owner : IWin32Window
    {
        public Win32Owner(IntPtr handle) => Handle = handle;
        public IntPtr Handle { get; }
    }
}

/// <summary>
/// Ribbon icons as OLE IPictureDisp via OleCreatePictureIndirect (spike 1a: the same code renders on
/// net48 / net8 / net10, with no WinForms helper subclass). An icon picture keeps the artwork's transparency.
/// </summary>
internal static class RibbonIcons
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PICTDESC
    {
        public int cbSizeOfStruct;
        public int picType;
        public IntPtr handle;                 // PICTYPE_ICON: the HICON
        public IntPtr unused;
    }

    [DllImport("oleaut32.dll", PreserveSig = false)]
    private static extern void OleCreatePictureIndirect(
        ref PICTDESC desc, ref Guid riid, bool fOwn, [MarshalAs(UnmanagedType.IUnknown)] out object pic);

    private static Guid _iidPictureDisp = new("7BF80981-BF32-101A-8BBB-00AA00300CAB");

    public static object Picture(Func<int, Bitmap> art, int size)
    {
        using var bitmap = art(size);
        var desc = new PICTDESC
        {
            cbSizeOfStruct = Marshal.SizeOf(typeof(PICTDESC)),
            picType = 3,                      // PICTYPE_ICON
            handle = bitmap.GetHicon(),       // the picture owns it (fOwn = true)
        };
        OleCreatePictureIndirect(ref desc, ref _iidPictureDisp, true, out var pic);
        return pic;
    }
}
#endif
