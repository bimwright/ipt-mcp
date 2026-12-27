#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Views.Toast;

namespace Bimwright.Ipt.Shared.Plugin;

/// <summary>
/// Glass appearance for the Status dialog (rvt-mcp parity): the theme (Light or Dark, shared by the toast and the
/// Reports window) is applied and saved on change; the opacity previews live while the slider moves and is saved on
/// release.
/// </summary>
internal sealed record ToastAppearanceControls(
    Func<string> ReadTheme,
    Func<string, bool> SaveTheme,
    Func<int> ReadOpacity,
    Action<int> PreviewOpacity,
    Func<int, bool> SaveOpacity);

/// <summary>
/// Language choice for the Status dialog: the saved preference ("auto" or a language code), a setter that applies and
/// saves it (false when it could not be saved), and the status text to show again in the new language.
/// </summary>
internal sealed record LanguageControls(Func<string> Read, Func<string, bool> Save, Func<string> StatusText);

/// <summary>Status, language and toast preferences. Language, position, appearance and pause apply immediately; duration needs Apply.</summary>
internal sealed class ToastPositionForm : Form
{
    public ToastPositionForm(string status, Func<ToastPositionOptions>? read,
        Func<ToastPositionOptions, bool>? save, Func<int>? readIdleSeconds = null,
        Func<int, bool>? saveIdleSeconds = null, Func<bool>? readToastEnabled = null,
        Func<bool>? readPaused = null, Func<bool, bool>? setPaused = null,
        ToastAppearanceControls? appearance = null, LanguageControls? language = null)
    {
        Text = "Bimwright Inventor MCP";
        Size = new Size(540, 620);
        MinimumSize = new Size(420, 340);
        StartPosition = FormStartPosition.CenterParent;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
        Controls.Add(panel);
        if (language != null) AddLanguage(panel, language);
        var statusLabel = new Label { Name = "StatusText", Text = status, AutoSize = true, MaximumSize = new Size(475, 0) };
        if (language != null) _localize.Add(() => statusLabel.Text = language.StatusText());
        panel.Controls.Add(statusLabel);
        panel.Controls.Add(Localized(new Label { AutoSize = true, Margin = new Padding(3, 16, 3, 4) }, "settings.position"));
        var horizontal = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        LocalizedItems(horizontal, "settings.position.left", "settings.position.right");
        var vertical = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        LocalizedItems(vertical, "settings.position.top", "settings.position.bottom");
        var drag = Localized(new CheckBox { AutoSize = true }, "settings.position.drag");
        var reset = Localized(new Button { AutoSize = true }, "settings.position.reset");
        var feedback = new Label { AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        var showFeedback = ErrorText(feedback);
        var options = read?.Invoke() ?? new ToastPositionOptions();
        horizontal.SelectedIndex = options.Right ? 1 : 0;
        vertical.SelectedIndex = options.Bottom ? 1 : 0;
        drag.Checked = options.DragEnabled;
        void Apply(ToastPositionOptions value)
        {
            options = value;
            showFeedback(save?.Invoke(value) == true ? null : "settings.position.saveFailed");
        }
        horizontal.SelectedIndexChanged += (_, _) => { if (!_localizing) Apply(options.WithCorner(horizontal.SelectedIndex == 1, vertical.SelectedIndex == 1)); };
        vertical.SelectedIndexChanged += (_, _) => { if (!_localizing) Apply(options.WithCorner(horizontal.SelectedIndex == 1, vertical.SelectedIndex == 1)); };
        drag.CheckedChanged += (_, _) => Apply(options.WithDrag(drag.Checked));
        reset.Click += (_, _) => Apply(options.WithOffset(null, null));
        panel.Controls.Add(horizontal);
        panel.Controls.Add(vertical);
        panel.Controls.Add(drag);
        panel.Controls.Add(reset);
        panel.Controls.Add(feedback);

        if (appearance != null) AddAppearance(panel, appearance);

        var savedIdle = ToastConfigStore.NormalizeIdleSeconds(readIdleSeconds?.Invoke() ?? ToastConfigStore.DefaultIdleSeconds);
        var idle = new ComboBox { Name = "ToastIdleSeconds", DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        foreach (var seconds in ToastConfigStore.IdleChoices) idle.Items.Add(seconds);
        idle.SelectedItem = savedIdle;
        var applyIdle = Localized(new Button { Name = "ApplyToastIdle", AutoSize = true, Enabled = false }, "settings.duration.apply");
        var idleError = new Label { Name = "ToastIdleError", AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        var showIdleError = ErrorText(idleError);
        idle.SelectedIndexChanged += (_, _) => applyIdle.Enabled = (int)idle.SelectedItem != savedIdle;
        applyIdle.Click += (_, _) =>
        {
            var seconds = (int)idle.SelectedItem;
            if (saveIdleSeconds?.Invoke(seconds) != true)
            {
                showIdleError("settings.duration.saveFailed");
                return;
            }
            savedIdle = seconds;
            showIdleError(null);
            applyIdle.Enabled = false;
        };
        panel.Controls.Add(Localized(new Label { AutoSize = true, Margin = new Padding(3, 16, 3, 4) }, "settings.duration"));
        panel.Controls.Add(idle);
        panel.Controls.Add(Localized(new Label { AutoSize = true, MaximumSize = new Size(475, 0) }, "settings.duration.help"));
        panel.Controls.Add(applyIdle);
        panel.Controls.Add(idleError);

        var snooze = Localized(new CheckBox
        {
            Name = "PauseToastsForToday",
            AutoSize = true,
            Margin = new Padding(3, 16, 3, 2),
            Enabled = readToastEnabled?.Invoke() ?? true,
            Checked = readPaused?.Invoke() ?? false,
        }, "settings.toast.snooze");
        var snoozeHelp = Localized(new Label
        {
            Name = "ToastSnoozeHelp",
            AutoSize = true,
            MaximumSize = new Size(475, 0),
        }, "settings.toast.snooze.help");
        var snoozeError = new Label
        {
            Name = "ToastSnoozeError",
            AutoSize = true,
            MaximumSize = new Size(475, 0),
            ForeColor = Color.Firebrick,
        };
        var showSnoozeError = ErrorText(snoozeError);
        var syncingSnooze = false;
        void SyncSnooze()
        {
            syncingSnooze = true;
            try
            {
                snooze.Enabled = readToastEnabled?.Invoke() ?? true;
                var paused = readPaused?.Invoke() ?? false;
                if (snooze.Checked != paused) snooze.Checked = paused;
            }
            finally { syncingSnooze = false; }
        }
        snooze.CheckedChanged += (_, _) =>
        {
            if (syncingSnooze) return;
            var saved = setPaused?.Invoke(snooze.Checked) ?? false;
            showSnoozeError(saved ? null : "toast.status.saveFailed");
            SyncSnooze();
        };
        Action onSnoozeChanged = () =>
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                if (!IsHandleCreated) return;
                try { BeginInvoke(new Action(() => { if (!IsDisposed && !Disposing) SyncSnooze(); })); }
                catch { }
            }
            else SyncSnooze();
        };
        ToastSnooze.Changed += onSnoozeChanged;
        Shown += (_, _) => SyncSnooze();
        FormClosed += (_, _) => ToastSnooze.Changed -= onSnoozeChanged;
        panel.Controls.Add(snooze);
        panel.Controls.Add(snoozeHelp);
        panel.Controls.Add(snoozeError);

        FormClosing += (_, e) =>
        {
            _commitOpacity?.Invoke();
            if ((int)idle.SelectedItem != savedIdle)
                e.Cancel = MessageBox.Show(this, L.T("settings.duration.discard"), Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        };
    }

    private Action? _commitOpacity;
    private readonly List<Action> _localize = new();
    private bool _localizing;   // combo items are being renamed: their selection events are not the user's

    private void AddLanguage(FlowLayoutPanel panel, LanguageControls language)
    {
        var choice = new ComboBox { Name = "Language", DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        // Each language is named in itself, so the choice can be found from any language.
        LocalizedItems(choice, "settings.language.auto");
        var codes = new List<string> { L.Auto };
        foreach (var (code, name) in L.Languages)
        {
            codes.Add(code);
            choice.Items.Add(name);
        }
        choice.SelectedIndex = Math.Max(0, codes.IndexOf(L.NormalizePreference(language.Read())));
        var error = new Label { Name = "LanguageError", AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        var showError = ErrorText(error);
        choice.SelectedIndexChanged += (_, _) =>
        {
            if (_localizing) return;
            var saved = language.Save(codes[choice.SelectedIndex]);
            RefreshLocalization();
            showError(saved ? null : "toast.status.saveFailed");
        };
        panel.Controls.Add(Localized(new Label { AutoSize = true, Margin = new Padding(3, 0, 3, 4) }, "settings.language"));
        panel.Controls.Add(choice);
        panel.Controls.Add(Localized(new Label { Name = "LanguageHelp", AutoSize = true, MaximumSize = new Size(475, 0) }, "settings.language.restart"));
        panel.Controls.Add(error);
    }

    private void RefreshLocalization()
    {
        _localizing = true;
        SuspendLayout();
        try { foreach (var apply in _localize) apply(); }
        finally
        {
            ResumeLayout(true);
            _localizing = false;
        }
    }

    /// <summary>Sets the control's text from the catalog now and again after a language change.</summary>
    private T Localized<T>(T control, string key) where T : Control
    {
        void Apply() => control.Text = L.T(key);
        Apply();
        _localize.Add(Apply);
        return control;
    }

    private void LocalizedItems(ComboBox combo, params string[] keys)
    {
        foreach (var key in keys) combo.Items.Add(L.T(key));
        _localize.Add(() =>
        {
            var selected = combo.SelectedIndex;
            for (var i = 0; i < keys.Length; i++) combo.Items[i] = L.T(keys[i]);
            combo.SelectedIndex = selected;
        });
    }

    /// <summary>An error line that keeps its catalog key, so a visible error follows a language change.</summary>
    private Action<string?> ErrorText(Label label)
    {
        string? shown = null;
        void Apply() => label.Text = shown == null ? "" : L.T(shown);
        _localize.Add(Apply);
        return key => { shown = key; Apply(); };
    }

    // Light (default) and Dark only: Inventor's UI theme is not followed (Q11-Toast).
    private static readonly string[] Themes =
    {
        PreferenceValues.ToastThemeLight, PreferenceValues.ToastThemeDark,
    };

    private void AddAppearance(FlowLayoutPanel panel, ToastAppearanceControls appearance)
    {
        var error = new Label { Name = "ToastAppearanceError", AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        var showError = ErrorText(error);
        var theme = new ComboBox { Name = "ToastTheme", DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        LocalizedItems(theme, Array.ConvertAll(Themes, value => "settings.toast.theme." + value));
        theme.SelectedIndex = Math.Max(0, Array.IndexOf(Themes, PreferenceValues.ToastTheme(appearance.ReadTheme())));
        theme.SelectedIndexChanged += (_, _) =>
        {
            if (_localizing) return;
            showError(appearance.SaveTheme(Themes[theme.SelectedIndex]) ? null : "toast.status.saveFailed");
        };

        // 35..50 ticks x 2 = 70..100 % in the 2 % step the card uses.
        var saved = PreferenceValues.ToastOpacityPercent(appearance.ReadOpacity());
        var opacity = new TrackBar
        {
            Name = "ToastOpacity", Minimum = PreferenceValues.MinToastOpacityPercent / 2, Maximum = PreferenceValues.MaxToastOpacityPercent / 2,
            SmallChange = 1, LargeChange = 5, TickFrequency = 5, Width = 260, Value = saved / 2,
        };
        var opacityValue = new Label { Name = "ToastOpacityValue", AutoSize = true, Text = saved + "%", Margin = new Padding(3, 14, 3, 3) };
        opacity.ValueChanged += (_, _) =>
        {
            opacityValue.Text = opacity.Value * 2 + "%";
            appearance.PreviewOpacity(opacity.Value * 2);
        };
        _commitOpacity = () =>
        {
            var percent = opacity.Value * 2;
            if (percent == saved) return;
            if (appearance.SaveOpacity(percent)) { saved = percent; showError(null); }
            else showError("toast.status.saveFailed");
        };
        opacity.MouseUp += (_, _) => _commitOpacity();
        opacity.KeyUp += (_, _) => _commitOpacity();
        opacity.Leave += (_, _) => _commitOpacity();

        panel.Controls.Add(Localized(new Label { AutoSize = true, Margin = new Padding(3, 16, 3, 4) }, "settings.toast.theme"));
        panel.Controls.Add(theme);
        panel.Controls.Add(Localized(new Label { AutoSize = true, MaximumSize = new Size(475, 0) }, "settings.toast.theme.help"));
        panel.Controls.Add(Localized(new Label { AutoSize = true, Margin = new Padding(3, 12, 3, 0) }, "settings.toast.opacity"));
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        row.Controls.Add(opacity);
        row.Controls.Add(opacityValue);
        panel.Controls.Add(row);
        panel.Controls.Add(Localized(new Label { AutoSize = true, MaximumSize = new Size(475, 0) }, "settings.toast.opacity.help"));
        panel.Controls.Add(error);
    }
}
#endif
