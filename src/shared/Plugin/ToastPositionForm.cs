#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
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

/// <summary>Status and toast preferences. Position, appearance and pause apply immediately; duration needs Apply.</summary>
internal sealed class ToastPositionForm : Form
{
    public ToastPositionForm(string status, Func<ToastPositionOptions>? read,
        Func<ToastPositionOptions, bool>? save, Func<int>? readIdleSeconds = null,
        Func<int, bool>? saveIdleSeconds = null, Func<bool>? readToastEnabled = null,
        Func<bool>? readPaused = null, Func<bool, bool>? setPaused = null,
        ToastAppearanceControls? appearance = null)
    {
        Text = "Bimwright Inventor MCP";
        Size = new Size(540, 620);
        MinimumSize = new Size(420, 340);
        StartPosition = FormStartPosition.CenterParent;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(16) };
        Controls.Add(panel);
        panel.Controls.Add(new Label { Text = status, AutoSize = true, MaximumSize = new Size(475, 0) });
        panel.Controls.Add(new Label { Text = "Toast position", AutoSize = true, Margin = new Padding(3, 16, 3, 4) });
        var horizontal = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        horizontal.Items.AddRange(new object[] { "Left", "Right" });
        var vertical = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
        vertical.Items.AddRange(new object[] { "Top", "Bottom" });
        var drag = new CheckBox { Text = "Allow dragging by the title row", AutoSize = true };
        var reset = new Button { Text = "Reset position", AutoSize = true };
        var feedback = new Label { AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        var options = read?.Invoke() ?? new ToastPositionOptions();
        horizontal.SelectedIndex = options.Right ? 1 : 0;
        vertical.SelectedIndex = options.Bottom ? 1 : 0;
        drag.Checked = options.DragEnabled;
        void Apply(ToastPositionOptions value)
        {
            options = value;
            feedback.Text = save?.Invoke(value) == true ? "" : "Preference could not be saved; this session uses the new position.";
        }
        horizontal.SelectedIndexChanged += (_, _) => Apply(options.WithCorner(horizontal.SelectedIndex == 1, vertical.SelectedIndex == 1));
        vertical.SelectedIndexChanged += (_, _) => Apply(options.WithCorner(horizontal.SelectedIndex == 1, vertical.SelectedIndex == 1));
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
        var applyIdle = new Button { Name = "ApplyToastIdle", Text = "Apply", AutoSize = true, Enabled = false };
        var idleError = new Label { Name = "ToastIdleError", AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        idle.SelectedIndexChanged += (_, _) => applyIdle.Enabled = (int)idle.SelectedItem != savedIdle;
        applyIdle.Click += (_, _) =>
        {
            var seconds = (int)idle.SelectedItem;
            if (saveIdleSeconds?.Invoke(seconds) != true)
            {
                idleError.Text = "Toast duration could not be saved. The previous duration is still active. Try Apply again.";
                return;
            }
            savedIdle = seconds;
            idleError.Text = "";
            applyIdle.Enabled = false;
        };
        panel.Controls.Add(new Label { Text = "Toast duration (seconds)", AutoSize = true, Margin = new Padding(3, 16, 3, 4) });
        panel.Controls.Add(idle);
        panel.Controls.Add(new Label { Text = "After Apply, the next result or pointer leave uses this duration.", AutoSize = true, MaximumSize = new Size(475, 0) });
        panel.Controls.Add(applyIdle);
        panel.Controls.Add(idleError);

        var snooze = new CheckBox
        {
            Name = "PauseToastsForToday",
            Text = L.T("settings.toast.snooze"),
            AutoSize = true,
            Margin = new Padding(3, 16, 3, 2),
            Enabled = readToastEnabled?.Invoke() ?? true,
            Checked = readPaused?.Invoke() ?? false,
        };
        var snoozeHelp = new Label
        {
            Name = "ToastSnoozeHelp",
            Text = L.T("settings.toast.snooze.help"),
            AutoSize = true,
            MaximumSize = new Size(475, 0),
        };
        var snoozeError = new Label
        {
            Name = "ToastSnoozeError",
            AutoSize = true,
            MaximumSize = new Size(475, 0),
            ForeColor = Color.Firebrick,
        };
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
            snoozeError.Text = saved ? "" : L.T("toast.status.saveFailed");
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
                e.Cancel = MessageBox.Show(this, "Discard the unapplied toast duration change?", Text,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes;
        };
    }

    private Action? _commitOpacity;

    // Light (default) and Dark only: Inventor's UI theme is not followed (Q11-Toast).
    private static readonly string[] Themes =
    {
        PreferenceValues.ToastThemeLight, PreferenceValues.ToastThemeDark,
    };

    private void AddAppearance(FlowLayoutPanel panel, ToastAppearanceControls appearance)
    {
        var error = new Label { Name = "ToastAppearanceError", AutoSize = true, MaximumSize = new Size(475, 0), ForeColor = Color.Firebrick };
        var theme = new ComboBox { Name = "ToastTheme", DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        foreach (var value in Themes) theme.Items.Add(L.T("settings.toast.theme." + value));
        theme.SelectedIndex = Math.Max(0, Array.IndexOf(Themes, PreferenceValues.ToastTheme(appearance.ReadTheme())));
        theme.SelectedIndexChanged += (_, _) =>
            error.Text = appearance.SaveTheme(Themes[theme.SelectedIndex]) ? "" : L.T("toast.status.saveFailed");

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
            if (appearance.SaveOpacity(percent)) { saved = percent; error.Text = ""; }
            else error.Text = L.T("toast.status.saveFailed");
        };
        opacity.MouseUp += (_, _) => _commitOpacity();
        opacity.KeyUp += (_, _) => _commitOpacity();
        opacity.Leave += (_, _) => _commitOpacity();

        panel.Controls.Add(new Label { Text = L.T("settings.toast.theme"), AutoSize = true, Margin = new Padding(3, 16, 3, 4) });
        panel.Controls.Add(theme);
        panel.Controls.Add(new Label { Text = L.T("settings.toast.theme.help"), AutoSize = true, MaximumSize = new Size(475, 0) });
        panel.Controls.Add(new Label { Text = L.T("settings.toast.opacity"), AutoSize = true, Margin = new Padding(3, 12, 3, 0) });
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        row.Controls.Add(opacity);
        row.Controls.Add(opacityValue);
        panel.Controls.Add(row);
        panel.Controls.Add(new Label { Text = L.T("settings.toast.opacity.help"), AutoSize = true, MaximumSize = new Size(475, 0) });
        panel.Controls.Add(error);
    }
}
#endif
