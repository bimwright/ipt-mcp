#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Views;

namespace Bimwright.Ipt.Shared.Reports.Views
{
    /// <summary>Share, Import and imported-report pieces of the Inventor Reports window (BW-REPORT-001 RC-UI).</summary>
    internal static class ReportShareViews
    {
        internal const string ShareGlyph = "\uE72D";
        internal const string ImportGlyph = "\uE8B5";

        /// <summary>Share, placed first in the action bar [Share] [Copy] [Delete] (RC-UI-01).</summary>
        public static Button ShareButton(ICommand command, ReportsPalette palette)
        {
            var button = new Button
            {
                Command = command, Content = ShareGlyph, ToolTip = L.T("reports.share.button"), Tag = "ShareButton",
                Style = (Style)ReportsStyles.DictionaryFor(palette)[BimwrightStyles.IconButtonKey],
                Margin = new Thickness(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, L.T("reports.share.button"));
            return button;
        }

        /// <summary>Import, in the list header of both modes so it stays visible with an empty list (RC-UI-02).</summary>
        public static Button ImportButton(ICommand command, ReportsPalette palette)
        {
            var button = new Button
            {
                Command = command, Content = ImportGlyph, ToolTip = L.T("reports.import.tooltip"), Tag = "ImportButton",
                Style = (Style)ReportsStyles.DictionaryFor(palette)[BimwrightStyles.IconButtonKey],
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, L.T("reports.import.tooltip"));
            return button;
        }

        /// <summary>"Shared" and "From …" chips for an imported report; nothing for a local one (RC-UI-03).</summary>
        public static IEnumerable<FrameworkElement> Chips(ReportDetailViewModel detail, ReportsPalette palette)
        {
            if (detail == null || !detail.IsImported) yield break;
            yield return Chip(L.T("reports.shared.chip"), palette, "SharedChip");
            if (!string.IsNullOrEmpty(detail.SharedBy))
                yield return Chip(L.T("reports.shared.from", ("name", detail.SharedBy)), palette, "SharedFrom");
        }

        /// <summary>The sender's note as plain text above the body; null when there is none (RC-UI-03).</summary>
        public static Border NoteBox(ReportDetailViewModel detail, ReportsPalette palette)
        {
            if (detail == null || !detail.IsImported || string.IsNullOrEmpty(detail.SharedNote)) return null;
            return new Border
            {
                Background = palette.SelfChipBackground, BorderBrush = palette.SelfChipBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 8), Tag = "SharedNote",
                Child = new TextBlock { Text = detail.SharedNote, TextWrapping = TextWrapping.Wrap, Foreground = palette.Text, FontSize = 12.5 }
            };
        }

        private static Border Chip(string text, ReportsPalette palette, string tag) => new Border
        {
            Background = palette.PrimarySoft, BorderBrush = palette.PrimaryBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 1), VerticalAlignment = VerticalAlignment.Center, Tag = tag, ToolTip = text,
            Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = palette.Text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 }
        };
    }

    /// <summary>
    /// RC-UI-01: From (blank by default, remembered after export), Note (500 characters),
    /// then Export… opens the save dialog; the file is written off the UI thread by <see cref="ReportsViewModel.ExportAsync"/>.
    /// </summary>
    internal sealed class ReportShareDialog : Window
    {
        private readonly ReportsViewModel _vm;
        private readonly ReportsPalette _palette;
        private readonly AgentReport _report;
        private readonly TextBox _from, _note;
        private readonly Button _export, _cancel;

        public ReportShareDialog(ReportsViewModel viewModel, ReportsPalette palette)
        {
            _vm = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _palette = palette = palette ?? ReportsPalette.Light;
            Title = L.T("reports.share.title");
            Icon = ReportAssets.Report;
            Width = 380;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = ReportsStyles.Ui;
            FontSize = 12.5;
            Background = palette.Surface;
            Foreground = palette.Text;
            Resources.MergedDictionaries.Add(ReportsStyles.DictionaryFor(palette));

            var report = _report = _vm.SelectedReport?.Report;
            _from = new TextBox
            {
                Text = _vm.SharedBy, MaxLength = 80, Margin = new Thickness(0, 3, 0, 10),
                Background = palette.CardBackground, Foreground = palette.Text, BorderBrush = palette.BorderStrongBrush,
                CaretBrush = palette.Text, SelectionBrush = palette.Primary
            };
            _note = new TextBox
            {
                MaxLength = 500, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 72,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 3, 0, 12),
                Background = palette.CardBackground, Foreground = palette.Text, BorderBrush = palette.BorderStrongBrush,
                CaretBrush = palette.Text, SelectionBrush = palette.Primary
            };
            _export = new Button
            {
                Content = L.T("reports.share.export"), IsDefault = true, IsEnabled = report != null, MinWidth = 88, Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)Resources[BimwrightStyles.ToolbarButtonKey]
            };
            _cancel = new Button
            {
                Content = L.T("reports.share.cancel"), IsCancel = true, MinWidth = 88, Margin = new Thickness(0),
                Style = (Style)Resources[BimwrightStyles.ToolbarButtonKey]
            };
            _export.Click += (s, e) => ChooseFileAndExport();
            AutomationProperties.SetName(_from, L.T("reports.share.from"));
            AutomationProperties.SetName(_note, L.T("reports.share.note"));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(_export);
            buttons.Children.Add(_cancel);
            var stack = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
            stack.Children.Add(new TextBlock
            {
                Text = report?.Summary ?? "", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            stack.Children.Add(new TextBlock { Text = L.T("reports.share.from"), Foreground = palette.TextSecondary });
            stack.Children.Add(_from);
            stack.Children.Add(new TextBlock { Text = L.T("reports.share.note"), Foreground = palette.TextSecondary });
            stack.Children.Add(_note);
            stack.Children.Add(buttons);
            Content = stack;
            Loaded += (s, e) => _from.Focus();
        }

        internal TextBox FromBox => _from;
        internal TextBox NoteBox => _note;
        internal Button ExportButton => _export;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ReportsScreen.ApplyThemeChrome(this, _palette.IsDark);
        }

        /// <summary>Starts the export to <paramref name="path"/> with the dialog's values (the save dialog is skipped in tests).</summary>
        internal System.Threading.Tasks.Task Export(string path) =>
            _vm.ExportAsync(_report, path, SanitizeFrom(_from.Text), _note.Text);

        private static string SanitizeFrom(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var builder = new StringBuilder(value.Length);
            var prevSpace = false;
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (c == '\r' || c == '\n' || c == '\t' || c == '\u2028' || c == '\u2029')
                {
                    if (!prevSpace) { builder.Append(' '); prevSpace = true; }
                    continue;
                }
                if (char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
                builder.Append(c);
                prevSpace = c == ' ';
            }
            var clean = builder.ToString().Trim();
            return clean.Length > 80 ? clean.Substring(0, char.IsHighSurrogate(clean[79]) ? 79 : 80).TrimEnd() : clean;
        }

        private void ChooseFileAndExport()
        {
            if (_report == null) return;
            var save = new Microsoft.Win32.SaveFileDialog
            {
                FileName = _vm.ShareFileNameFor(_report),
                DefaultExt = ".bwreport",
                AddExtension = true,
                OverwritePrompt = true,
                Filter = L.T("reports.share.fileType") + " (*.bwreport)|*.bwreport"
            };
            if (save.ShowDialog(this) != true) return;
            _ = Export(save.FileName);
            DialogResult = true;
        }
    }
}
#endif
