#if INVENTOR2022 || INVENTOR2023 || INVENTOR2024 || INVENTOR2025 || INVENTOR2026 || INVENTOR2027
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Reports;

namespace Bimwright.Ipt.Shared.Views
{
    /// <summary>
    /// "Agent reports": the reports the MCP server saved (<c>inventor_report_task_result</c>), newest first, with the
    /// body (Markdown subset) and the writes recorded for each. Read-only: never writes or deletes a report, never opens
    /// a URL, never touches Inventor COM. Lives on the history UI thread (<see cref="HistoryHost"/>); a toast report row
    /// and the ribbon open it at a given report. Light or dark like the toast glass.
    /// </summary>
    internal sealed class ReportsWindow : Window
    {
        private sealed class Palette
        {
            public Brush Background = null!, Panel = null!, Text = null!, Secondary = null!, Border = null!, Code = null!;
            public static Palette For(bool dark) => dark
                ? new Palette { Background = Hex("#1E1F22"), Panel = Hex("#26282C"), Text = Hex("#E8EAED"), Secondary = Hex("#9AA0A6"),
                    Border = Hex("#3A3D42"), Code = Hex("#2E3035") }
                : new Palette { Background = Hex("#FFFFFF"), Panel = Hex("#F5F6F8"), Text = Hex("#1F2328"), Secondary = Hex("#5B6470"),
                    Border = Hex("#D8DCE2"), Code = Hex("#F0F1F3") };
        }

        private static readonly Brush Completed = Hex("#2E9E5B"), Failed = Hex("#D64545"), Cancelled = Hex("#8A8F98"), Accent = Hex("#7C5CFF");

        private readonly string _directory;
        private readonly Palette _p;
        private readonly ListBox _list;
        private readonly FlowDocumentScrollViewer _detail;
        private readonly TextBlock _count;
        private readonly DispatcherTimer _reloadTimer;
        private FileSystemWatcher? _watcher;
        private IReadOnlyList<ReportItem> _items = Array.Empty<ReportItem>();
        private string? _wanted;
        private int _generation;

        public ReportsWindow(string directory, bool dark, string? reportId = null)
        {
            _directory = directory;
            _p = Palette.For(dark);
            _wanted = reportId;
            Title = BrandAssets.Wordmark + " · " + L.T("reports.title");
            Width = 980;
            Height = 640;
            MinWidth = 640;
            MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            Background = _p.Background;
            Foreground = _p.Text;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var bar = new DockPanel { Margin = new Thickness(14, 10, 14, 10), LastChildFill = false };
            var heading = new TextBlock { Text = L.T("reports.title"), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            _count = new TextBlock { Foreground = _p.Secondary, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(heading);
            bar.Children.Add(_count);
            foreach (var (label, action) in new (string, Action)[]
                     { (L.T("reports.openFolder"), OpenFolder), (L.T("reports.copy"), CopySelected), (L.T("reports.refresh"), () => Reload()) })
            {
                var button = new Button { Content = label, Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(8, 0, 0, 0),
                    Background = _p.Panel, Foreground = _p.Text, BorderBrush = _p.Border };
                button.Click += (_, _) => action();
                DockPanel.SetDock(button, Dock.Right);
                bar.Children.Add(button);
            }
            root.Children.Add(bar);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340), MinWidth = 220 });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            _list = new ListBox { Background = _p.Panel, Foreground = _p.Text, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.SelectionChanged += (_, _) => ShowSelected();
            body.Children.Add(_list);

            var splitter = new GridSplitter { Width = 4, Background = _p.Border, HorizontalAlignment = HorizontalAlignment.Stretch };
            Grid.SetColumn(splitter, 1);
            body.Children.Add(splitter);

            _detail = new FlowDocumentScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsToolBarVisible = false };
            Grid.SetColumn(_detail, 2);
            body.Children.Add(_detail);
            Content = root;

            ScrollBarFadeBehavior.SetIsEnabled(this, true);
            _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); Reload(); };
            Loaded += (_, _) => { Watch(); Reload(); };
            Closed += (_, _) => { _reloadTimer.Stop(); _watcher?.Dispose(); _watcher = null; };
        }

        /// <summary>Selects a report (a toast row was clicked); reloads first, since it may have just been saved.</summary>
        public void Select(string? reportId)
        {
            _wanted = reportId;
            Reload();
        }

        private void Reload()
        {
            var generation = Interlocked.Increment(ref _generation);
            var directory = _directory;
            Task.Run(() => ReportFiles.List(directory)).ContinueWith(task =>
            {
                if (task.IsFaulted) return;
                try { Dispatcher.BeginInvoke(new Action(() => Apply(task.Result, generation))); } catch { }
            }, TaskScheduler.Default);
        }

        private void Apply(IReadOnlyList<ReportItem> items, int generation)
        {
            if (generation != _generation || !IsLoaded) return;
            var keep = _wanted ?? ((_list.SelectedItem as ListBoxItem)?.Tag as ReportItem)?.ReportId;
            _items = items;
            _list.Items.Clear();
            foreach (var item in items)
                _list.Items.Add(new ListBoxItem { Content = Row(item), Tag = item, Padding = new Thickness(10, 7, 10, 7) });
            _count.Text = items.Count.ToString(CultureInfo.CurrentCulture);
            var index = keep == null ? 0 : items.ToList().FindIndex(r => string.Equals(r.ReportId, keep, StringComparison.OrdinalIgnoreCase));
            if (_wanted != null && index < 0)
            {
                _list.SelectedIndex = -1;
                ShowMessage(L.T("reports.notFound"));
            }
            else if (items.Count == 0) ShowMessage(L.T("reports.empty"));
            else
            {
                _list.SelectedIndex = Math.Max(0, index);
                _list.ScrollIntoView(_list.SelectedItem);
            }
            _wanted = null;
        }

        private FrameworkElement Row(ReportItem item)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dot = new Ellipse { Width = 8, Height = 8, Fill = OutcomeBrush(item.Outcome), Margin = new Thickness(0, 6, 9, 0), VerticalAlignment = VerticalAlignment.Top };
            grid.Children.Add(dot);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = item.Summary, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Summary });
            text.Children.Add(new TextBlock { Text = item.TaskId + " · " + When(item.UpdatedUtc ?? item.CreatedUtc), Foreground = _p.Secondary,
                FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            return grid;
        }

        private void ShowSelected()
        {
            if ((_list.SelectedItem as ListBoxItem)?.Tag is not ReportItem item) return;
            var doc = NewDocument();
            doc.Blocks.Add(new Paragraph(new Run(item.Summary)) { FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            var meta = new Paragraph { Foreground = _p.Secondary, Margin = new Thickness(0, 0, 0, 2) };
            meta.Inlines.Add(new Run("● " + OutcomeLabel(item.Outcome)) { Foreground = OutcomeBrush(item.Outcome), FontWeight = FontWeights.SemiBold });
            meta.Inlines.Add(new Run("   " + When(item.CreatedUtc)));
            if (item.UpdatedUtc != null && item.UpdatedUtc != item.CreatedUtc)
                meta.Inlines.Add(new Run(" · " + L.T("reports.updated") + " " + When(item.UpdatedUtc)));
            meta.Inlines.Add(new LineBreak());
            meta.Inlines.Add(new Run(L.T("reports.task") + ": " + item.TaskId));
            if (!string.IsNullOrEmpty(item.TargetId)) meta.Inlines.Add(new Run(" · " + L.T("reports.target") + ": " + item.TargetId));
            doc.Blocks.Add(meta);
            doc.Blocks.Add(new Paragraph(new Italic(new Run(L.T("reports.agentReported")))) { Foreground = _p.Secondary, FontSize = 11, Margin = new Thickness(0, 0, 0, 12) });

            foreach (var block in MarkdownLite.Parse(item.Body)) doc.Blocks.Add(Build(block));

            doc.Blocks.Add(new Paragraph(new Run(L.T("reports.calls", ("count", item.Calls.Count))))
                { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 4) });
            if (item.Calls.Count == 0)
                doc.Blocks.Add(new Paragraph(new Run(L.T("reports.calls.none"))) { Foreground = _p.Secondary });
            else
            {
                var list = new List { MarkerStyle = TextMarkerStyle.None, Margin = new Thickness(0), Padding = new Thickness(0) };
                foreach (var call in item.Calls)
                {
                    var line = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
                    line.Inlines.Add(new Run(call.Tool) { FontFamily = new FontFamily("Consolas"), Background = _p.Code });
                    if (!string.IsNullOrEmpty(call.DocumentTitle)) line.Inlines.Add(new Run(" · " + call.DocumentTitle));
                    if (call.Utc != null) line.Inlines.Add(new Run(" · " + call.Utc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)) { Foreground = _p.Secondary });
                    if (call.UnconfirmedChange) line.Inlines.Add(new Run(" (" + L.T("reports.calls.unconfirmed") + ")") { Foreground = _p.Secondary });
                    list.ListItems.Add(new ListItem(line));
                }
                doc.Blocks.Add(list);
            }
            if (item.CallsTruncated)
                doc.Blocks.Add(new Paragraph(new Run(L.T("reports.calls.truncated"))) { Foreground = _p.Secondary });
            _detail.Document = doc;
        }

        private Block Build(MarkdownBlock block)
        {
            switch (block.Kind)
            {
                case MarkdownBlockKind.Heading:
                    return Inlines(new Paragraph { FontSize = block.Level <= 1 ? 17 : block.Level == 2 ? 15 : 13.5, FontWeight = FontWeights.SemiBold,
                        Margin = new Thickness(0, 10, 0, 4) }, block.Inlines);
                case MarkdownBlockKind.Bullet:
                    return Inlines(new Paragraph { Margin = new Thickness(14 + block.Level * 16, 0, 0, 2), TextIndent = -12 }, block.Inlines, "•  ");
                case MarkdownBlockKind.Numbered:
                    return Inlines(new Paragraph { Margin = new Thickness(14, 0, 0, 2), TextIndent = -14 }, block.Inlines,
                        block.Level.ToString(CultureInfo.InvariantCulture) + ". ");
                case MarkdownBlockKind.Quote:
                    return new Section(Inlines(new Paragraph { Margin = new Thickness(10, 0, 0, 0) }, block.Inlines))
                        { BorderBrush = Accent, BorderThickness = new Thickness(3, 0, 0, 0), Foreground = _p.Secondary, Margin = new Thickness(0, 4, 0, 6) };
                case MarkdownBlockKind.Code:
                    return new Paragraph(new Run(block.Code)) { FontFamily = new FontFamily("Consolas"), FontSize = 12, Background = _p.Code,
                        Padding = new Thickness(8), Margin = new Thickness(0, 4, 0, 8) };
                case MarkdownBlockKind.Rule:
                    return new BlockUIContainer(new Rectangle { Height = 1, Fill = _p.Border, Margin = new Thickness(0, 6, 0, 6) });
                case MarkdownBlockKind.Table:
                    return BuildTable(block);
                default:
                    return Inlines(new Paragraph { Margin = new Thickness(0, 0, 0, 8) }, block.Inlines);
            }
        }

        private Table BuildTable(MarkdownBlock block)
        {
            var table = new Table { CellSpacing = 0, BorderBrush = _p.Border, BorderThickness = new Thickness(1, 1, 0, 0), Margin = new Thickness(0, 4, 0, 10) };
            var columns = block.Rows.Max(r => r.Count);
            for (var i = 0; i < columns; i++) table.Columns.Add(new TableColumn());
            var group = new TableRowGroup();
            for (var r = 0; r < block.Rows.Count; r++)
            {
                var row = new TableRow();
                if (r == 0) { row.FontWeight = FontWeights.SemiBold; row.Background = _p.Panel; }
                for (var c = 0; c < columns; c++)
                {
                    var cell = c < block.Rows[r].Count ? block.Rows[r][c] : Array.Empty<MarkdownInline>();
                    row.Cells.Add(new TableCell(Inlines(new Paragraph { Margin = new Thickness(0) }, cell))
                        { BorderBrush = _p.Border, BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(6, 3, 6, 3) });
                }
                group.Rows.Add(row);
            }
            table.RowGroups.Add(group);
            return table;
        }

        private Paragraph Inlines(Paragraph paragraph, IReadOnlyList<MarkdownInline> inlines, string? prefix = null)
        {
            if (prefix != null) paragraph.Inlines.Add(new Run(prefix) { Foreground = _p.Secondary });
            foreach (var inline in inlines)
            {
                switch (inline.Kind)
                {
                    case MarkdownInlineKind.Strong: paragraph.Inlines.Add(new Bold(new Run(inline.Text))); break;
                    case MarkdownInlineKind.Emphasis: paragraph.Inlines.Add(new Italic(new Run(inline.Text))); break;
                    case MarkdownInlineKind.Code:
                        paragraph.Inlines.Add(new Run(inline.Text) { FontFamily = new FontFamily("Consolas"), Background = _p.Code }); break;
                    default: paragraph.Inlines.Add(new Run(inline.Text)); break;
                }
            }
            return paragraph;
        }

        private void ShowMessage(string message)
        {
            var doc = NewDocument();
            doc.Blocks.Add(new Paragraph(new Run(message)) { Foreground = _p.Secondary });
            _detail.Document = doc;
        }

        private FlowDocument NewDocument() => new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = 13, Background = _p.Background, Foreground = _p.Text,
            PagePadding = new Thickness(22, 16, 22, 16), TextAlignment = TextAlignment.Left,
        };

        private void CopySelected()
        {
            if ((_list.SelectedItem as ListBoxItem)?.Tag is not ReportItem item) return;
            var text = new StringBuilder()
                .AppendLine(item.Summary)
                .AppendLine(OutcomeLabel(item.Outcome) + " · " + When(item.CreatedUtc) + " · " + L.T("reports.task") + ": " + item.TaskId)
                .AppendLine();
            var body = MarkdownLite.ToPlainText(MarkdownLite.Parse(item.Body));
            if (body.Length > 0) text.AppendLine(body).AppendLine();
            text.AppendLine(L.T("reports.calls", ("count", item.Calls.Count)));
            foreach (var call in item.Calls)
                text.AppendLine("- " + call.Tool + (string.IsNullOrEmpty(call.DocumentTitle) ? "" : " · " + call.DocumentTitle));
            try { Clipboard.SetText(text.ToString().TrimEnd()); } catch { }
        }

        private void OpenFolder()
        {
            try
            {
                if (Directory.Exists(_directory))
                    Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _directory + "\"") { UseShellExecute = true })?.Dispose();
            }
            catch { }
        }

        /// <summary>Saves made while the window is open show up without a click (debounced).</summary>
        private void Watch()
        {
            try
            {
                if (!Directory.Exists(_directory)) return;
                _watcher = new FileSystemWatcher(_directory, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
                FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(new Action(() => { _reloadTimer.Stop(); _reloadTimer.Start(); }));
                _watcher.Created += changed;
                _watcher.Changed += changed;
                _watcher.Deleted += changed;
                _watcher.Renamed += (s, e) => changed(s, e);
                _watcher.EnableRaisingEvents = true;
            }
            catch { _watcher = null; }
        }

        private static string OutcomeLabel(string outcome) => outcome switch
        {
            "completed" => L.T("reports.outcome.completed"),
            "failed" => L.T("reports.outcome.failed"),
            "cancelled" => L.T("reports.outcome.cancelled"),
            _ => outcome,
        };

        private static Brush OutcomeBrush(string outcome) => outcome switch
        {
            "completed" => Completed,
            "failed" => Failed,
            _ => Cancelled,
        };

        private static string When(DateTimeOffset? utc) =>
            utc == null ? "" : utc.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

        private static Brush Hex(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }
}
#endif
