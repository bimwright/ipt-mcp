using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Infrastructure.UI;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Plugin;
using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Reports.Host;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Reports.Views;
using Bimwright.Ipt.Shared.Update;
using Bimwright.Ipt.Shared.Views;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;
using Forms = System.Windows.Forms;

namespace Bimwright.Ipt.Toast.Wpf.Tests
{
    /// <summary>The language selector and the live refresh of each window (tests in this assembly never run in parallel).</summary>
    public sealed class LanguageTests : IDisposable
    {
        public static IEnumerable<object[]> All => L.Languages.Select(language => new object[] { language.Code });

        public static IEnumerable<object[]> Translations => All.Where(language => (string)language[0] != L.English);

        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-language-ui-" + Guid.NewGuid().ToString("N"));
        private string Config => Path.Combine(_dir, ToastConfigStore.FileName);

        public LanguageTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            L.SetPreference(L.English);
            try { Directory.Delete(_dir, true); } catch { }
        }

        private static T Field<T>(object owner, string name) =>
            (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

        private string Status() => StatusText.Build(new StatusInfo("inventor-2023-4242", 2023, "tcp", null, 50123, true, false,
            new ToastSettings(true, "config"), true, @"C:\Users\user\AppData\Local\Bimwright\ipt-mcp\iptmcp.config.json"));

        private ToastPositionForm Dialog(Func<string, bool>? save = null) => new(Status(), () => new ToastPositionOptions(), _ => false,
            () => 20, _ => false, () => true, () => false, _ => true,
            new ToastAppearanceControls(() => "light", _ => true, () => 80, _ => { }, _ => true),
            new LanguageControls(() => L.Preference, save ?? (value =>
            {
                L.SetPreference(value);
                return ToastConfigStore.SaveLanguage(Config, value);
            }), Status));

        private static IEnumerable<Forms.Control> Tree(Forms.Control root) =>
            root.Controls.Cast<Forms.Control>().SelectMany(c => new[] { c }.Concat(Tree(c)));

        [Fact]
        public void Selector_is_on_top_saves_on_selection_and_relabels_the_open_dialog() => Sta.Run(() =>
        {
            using var form = Dialog();
            form.Show();
            var panel = (Forms.FlowLayoutPanel)form.Controls[0];
            Assert.Equal("Language", panel.Controls[0].Text);
            var language = Assert.IsType<Forms.ComboBox>(panel.Controls[1]);
            Assert.Equal(new object[] { "Automatic (Inventor)", "English", "Español" }, language.Items.Cast<object>());
            Assert.Equal(1, language.SelectedIndex);

            var horizontal = panel.Controls.OfType<Forms.ComboBox>().ElementAt(1);
            horizontal.SelectedIndex = 1;                       // this fixture refuses the save: an error line shows
            Assert.Contains(Tree(form), c => c.Text.StartsWith("Preference could not be saved", StringComparison.Ordinal));

            language.SelectedIndex = 2;
            Assert.Equal("Idioma / Language", panel.Controls[0].Text);
            Assert.Equal("Automático (Inventor)", language.Items[0]);
            Assert.Equal(2, language.SelectedIndex);
            Assert.Equal("es", ToastConfigStore.LoadLanguage(Config));
            Assert.Equal("es", L.Language);
            var shown = string.Join("\n", Tree(form).Select(c => c.Text));
            Assert.Contains("Destino: inventor-2023-4242", shown);
            Assert.Contains("Posición del aviso", shown);
            Assert.Contains("No se pudo guardar la preferencia; esta sesión usa la nueva posición.", shown);
            Assert.Contains("la próxima vez que inicies Inventor", shown);
            Assert.Equal(new object[] { "Izquierda", "Derecha" }, horizontal.Items.Cast<object>());
            Assert.Equal(1, horizontal.SelectedIndex);

            language.SelectedIndex = 1;
            Assert.Equal("en", ToastConfigStore.LoadLanguage(Config));
            Assert.Contains("Target: inventor-2023-4242", string.Join("\n", Tree(form).Select(c => c.Text)));
            language.SelectedIndex = 0;
            Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
        });

        [Fact]
        public void A_language_that_cannot_be_saved_is_said_in_the_chosen_language() => Sta.Run(() =>
        {
            using var form = Dialog(value => { L.SetPreference(value); return false; });
            form.Show();
            var panel = (Forms.FlowLayoutPanel)form.Controls[0];
            ((Forms.ComboBox)panel.Controls["Language"]!).SelectedIndex = 2;
            Assert.StartsWith("No se pudo guardar la preferencia", panel.Controls["LanguageError"]!.Text);
        });

        /// <summary>Set IPT_UI_CAPTURE_DIR to keep the pictures.</summary>
        [Theory]
        [MemberData(nameof(All))]
        public void Labels_fit_the_dialog(string code) => Sta.Run(() =>
        {
            L.SetPreference(code);
            using var form = Dialog();
            form.Show();
            Forms.Application.DoEvents();
            var panel = (Forms.FlowLayoutPanel)form.Controls[0];
            Capture(form, panel);
            Assert.False(panel.HorizontalScroll.Visible);
            foreach (var control in Tree(form))
            {
                if (control is Forms.ComboBox combo)
                    foreach (var item in combo.Items)
                        Assert.True(Forms.TextRenderer.MeasureText(combo.GetItemText(item), combo.Font).Width
                            <= combo.ClientSize.Width - Forms.SystemInformation.VerticalScrollBarWidth, "Cut off: " + item);
                else if (control is Forms.Label or Forms.Button or Forms.CheckBox && control.Text.Length > 0)
                {
                    var need = control.GetPreferredSize(new System.Drawing.Size(control.MaximumSize.Width, 0));
                    Assert.True((control.MaximumSize.Width > 0 || control.Width >= need.Width) && control.Height >= need.Height, $"Cut off, {control.Size} < {need}: {control.Text}");
                    Assert.True(control.Right <= control.Parent!.ClientSize.Width, "Outside the dialog: " + control.Text);
                }
            }
        });

        private static void Capture(Forms.Form form, Forms.FlowLayoutPanel panel)
        {
            var directory = Environment.GetEnvironmentVariable("IPT_UI_CAPTURE_DIR");
            if (string.IsNullOrEmpty(directory)) return;
            Directory.CreateDirectory(directory);
            for (var page = 1; page <= 2; page++)
            {
                if (page == 2) panel.AutoScrollPosition = new System.Drawing.Point(0, 10000);
                Forms.Application.DoEvents();
                using var image = new System.Drawing.Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                image.Save(Path.Combine(directory, $"status-dialog-{L.Language}-{page}.png"), ImageFormat.Png);
            }
            panel.AutoScrollPosition = new System.Drawing.Point(0, 0);
        }

        private static void Capture(Window window, string name)
        {
            var directory = Environment.GetEnvironmentVariable("IPT_UI_CAPTURE_DIR");
            if (string.IsNullOrEmpty(directory)) return;
            Directory.CreateDirectory(directory);
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth + root.Margin.Left + root.Margin.Right),
                (int)Math.Ceiling(root.ActualHeight + root.Margin.Top + root.Margin.Bottom), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name));
            encoder.Save(file);
        }

        [Fact]
        public void The_update_card_is_Spanish_and_the_agent_prompt_stays_English() => Sta.Run(() =>
        {
            L.SetPreference("es");
            var info = new UpdateInfo { CurrentVersion = "2.6.1", LatestVersion = "2.7.0", ReleaseUrl = "https://example.invalid" };
            var window = new UpdateNoticeWindow(info, Path.Combine(_dir, "update-check.json"));
            try
            {
                window.Show();
                Sta.Pump(100);
                Capture(window, "update-card-es.png");
                var shown = Text(window);
                Assert.Equal("Actualización de ipt-mcp disponible", window.Title);
                Assert.Contains("Omitir esta versión", shown);
                Assert.Contains("Copiar mensaje", shown);
                Assert.Equal(UpdateNoticeText.BuildAgentPrompt(info), Field<string>(window, "_prompt"));
            }
            finally { window.Close(); }
        });

        private static string Text(DependencyObject root)
        {
            var text = new System.Text.StringBuilder();
            void Walk(DependencyObject node)
            {
                if (node is TextBlock block) text.AppendLine(block.Text);
                if (node is RichTextBox rich) text.AppendLine(new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text);
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
            }
            Walk(root);
            return text.ToString();
        }

        private static void ChangeFromAnotherThread(string language)
        {
            var other = new Thread(() => L.SetPreference(language));
            other.Start();
            other.Join();
        }

        [Fact]
        public void An_open_Reports_window_changes_language_and_keeps_the_selection()
        {
            const string first = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", second = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
            foreach (var (stamp, id) in new[] { ("20261210T080000000Z", first), ("20261210T090000000Z", second) })
                File.WriteAllText(Path.Combine(_dir, stamp + "-" + id + ".json"), new JObject
                {
                    ["schema"] = 1, ["report_id"] = id, ["task_id"] = id, ["outcome"] = "completed", ["summary"] = "Agent summary",
                    ["body"] = "Agent body", ["agent_reported"] = true, ["source"] = new JObject { ["target_id"] = "inventor-2023-1" },
                    ["calls"] = new JArray(new JObject { ["tool"] = "inventor_extrude", ["document_title"] = "Bracket.ipt", ["utc"] = "2026-12-10T08:00:00.0000000Z" }),
                    ["calls_truncated"] = false, ["created_utc"] = "2026-12-10T08:00:00.0000000Z", ["updated_utc"] = "2026-12-10T08:00:00.0000000Z",
                }.ToString());
            var host = new HistoryHost();
            using var module = new IptReportsModule(host, _dir, Config, () => IntPtr.Zero, () => new ReportHostStatus(1, true, "TCP:127.0.0.1:1"));
            try
            {
                module.SetActiveDocument("Bracket.ipt", null);
                module.ShowOrFocus(first);
                var dispatcher = Field<Dispatcher>(host, "_dispatcher");
                var windows = Field<Dictionary<string, Window>>(host, "_windows");
                string Shown() => dispatcher.Invoke(() => windows.TryGetValue("reports", out var w) ? Text(w) : "");
                bool Eventually(Func<bool> condition)
                {
                    for (var i = 0; i < 100 && !condition(); i++) Thread.Sleep(50);
                    return condition();
                }
                Assert.True(Eventually(() => Shown().Contains("Recorded writes (1)")));

                L.SetPreference("es");
                Assert.True(Eventually(() => Shown().Contains("Escrituras registradas (1)")));
                var shown = Shown();
                Assert.Contains("Completado", shown);
                dispatcher.Invoke(() => Capture(windows["reports"], "reports-es.png"));
                Assert.Contains("Agent body", shown);           // the agent's own text is never translated
                Assert.DoesNotContain("Recorded writes", shown);
                Assert.Equal(first, dispatcher.Invoke(() => Field<ReportsViewModel>(windows["reports"], "_vm").SelectedReport?.ReportId));
            }
            finally { host.Shutdown(); }
        }

        [Fact]
        public void An_open_History_window_changes_language() => Sta.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var log = new McpSessionLog(null);
            log.Add(new McpCallEntry { ToolName = "extrude", Success = true, DurationMs = 1500, ParamsJson = "{}", ResultJson = "{}", Timestamp = DateTime.Now });
            var window = new HistoryWindow(new HistoryRuntime(log, new CommandDispatcher(new Dictionary<string, IInventorCommand>(), 100000),
                (_, _) => Task.FromResult<Bimwright.Ipt.Shared.Contracts.InventorCommandResult>(null!)));
            try
            {
                window.Show();
                Sta.Pump(100);
                Assert.Contains("Command History", window.Title);
                ChangeFromAnotherThread("es");
                Assert.True(Sta.PumpUntil(() => window.Title.Contains("Historial de comandos"), 3000));
                var shown = Text(window);
                Assert.Contains("Abrir registros", shown);
                Assert.Contains("Duración", shown);
                Assert.Contains("extrude", shown);
                Capture(window, "history-es.png");
            }
            finally { window.CloseForShutdown(); }
        });

        [Theory]
        [MemberData(nameof(All))]
        public void Every_column_of_the_History_list_is_visible_at_the_default_size(string code) => Sta.Run(() =>
        {
            L.SetPreference(code);
            var log = new McpSessionLog(null);
            log.Add(new McpCallEntry { ToolName = "extrude", Success = true, ParamsJson = "{}", ResultJson = "{}", Timestamp = DateTime.Now });
            var window = new HistoryWindow(new HistoryRuntime(log, new CommandDispatcher(new Dictionary<string, IInventorCommand>(), 100000),
                (_, _) => Task.FromResult<Bimwright.Ipt.Shared.Contracts.InventorCommandResult>(null!)));
            try
            {
                window.Show();
                Sta.Pump(100);
                var grid = Visuals<DataGrid>(window).First();
                var viewer = Visuals<ScrollViewer>(grid).First();
                Assert.True(viewer.ExtentWidth <= viewer.ViewportWidth + .5, $"the list needs {viewer.ExtentWidth:0} DIP and has {viewer.ViewportWidth:0}");
                foreach (var header in Visuals<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid).Where(h => h.Content is string))
                    foreach (var text in Visuals<TextBlock>(header))
                        AssertFits(text);
            }
            finally { window.CloseForShutdown(); }
        });

        /// <summary>The 300 DIP card: every line that comes from the catalog fits, resting, open and paused.</summary>
        [Theory]
        [MemberData(nameof(All))]
        public void Fixed_labels_fit_the_toast_card(string code) => Sta.Run(() =>
        {
            L.SetPreference(code);
            foreach (var dark in new[] { false, true })
            {
                var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
                void Add(string command, JObject data, bool ok = true) => activity.Record(ToastContentBuilder.Build(
                    new ToastEvent(command, ok, data, ok ? null : "API_ERROR", ok ? null : "Sketch1 was not found.", 240, true)), true);
                Add("list_parameters", new JObject { ["parameters"] = new JArray(Enumerable.Range(0, 12)) });
                Add("extrude", new JObject(), ok: false);
                Add("capture_view", new JObject { ["base64"] = "x", ["width"] = 1600, ["height"] = 900 });
                Add("report_task_result", new JObject { ["task_id"] = "bracket", ["outcome"] = "completed", ["summary"] = "Bracket ready", ["report_id"] = new string('a', 32) });
                var suffix = "-" + code + (dark ? "-dark" : "") + ".png";
                WithCard(activity, dark, window =>
                {
                    CheckCard(window, "toast-compact" + suffix);
                    Invoke(window, "BeginDetailsReveal");
                    Sta.Pump(100);
                    CheckCard(window, "toast-open" + suffix);
                    Invoke(window, "ShowPauseState", Field<Border>(window, "_snoozeButton"), true);
                    Sta.Pump(50);
                    CheckCard(window, "toast-paused" + suffix);
                });
            }
        });

        /// <summary>The title and the pill share one row, so a translation has to be short. English cuts its on/off texts.</summary>
        [Theory]
        [MemberData(nameof(Translations))]
        public void Fixed_labels_fit_the_status_card(string code) => Sta.Run(() =>
        {
            L.SetPreference(code);
            var cards = new Dictionary<string, (string Title, string Body)>
            {
                ["ready"] = (L.T("toast.connected.summary"), "Inventor 2027"),
                ["connected"] = (L.T("toast.connected.title"), L.T("toast.connected.summary")),
                ["on"] = (L.T("toast.status.enabled"), L.T("toast.status.enabled.summary")),
                ["off"] = (L.T("toast.status.disabled"), L.T("toast.status.disabled.summary")),
                ["opacity"] = (L.T("settings.toast.opacity"), "100%"),
                ["theme"] = (L.T("settings.toast.theme"), L.T("settings.toast.theme.dark")),
            };
            foreach (var card in cards)
            {
                var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
                activity.ShowStatus(card.Value.Title, card.Value.Body, 60);
                WithCard(activity, false, window =>
                {
                    window.UpdateLayout();
                    Capture(window, "toast-status-" + card.Key + "-" + code + ".png");
                    AssertFits(Field<TextBlock>(window, "_toolText"));
                    AssertFits(Field<TextBlock>(window, "_bodyText"));
                });
            }
        });

        private static void WithCard(ActivityAggregator activity, bool dark, Action<McpToastWindow> body)
        {
            var window = new McpToastWindow(activity.TakeRender().Card, null, null, null, null, null, () => new Point(-500, -500),
                () => false, "Inventor 2027 \u00B7 Claude", () => false, paused => paused, () => { }, isDark: dark, showBranding: false);
            try
            {
                window.SetPosition(50, 50);
                window.Show();
                window.PlayEnterAnimation();
                Sta.Pump(100);
                body(window);
            }
            finally { window.CloseImmediate(); }
        }

        private static void CheckCard(Window window, string picture)
        {
            window.UpdateLayout();
            Capture(window, picture);
            foreach (var text in Visuals<TextBlock>(window)) AssertFits(text);
        }

        private static void Invoke(object owner, string name, params object[] args) =>
            owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(owner, args);

        private static void AssertFits(TextBlock line)
        {
            if (!line.IsVisible || line.ActualWidth <= 0 || line.TextWrapping != TextWrapping.NoWrap) return;
            var text = new TextRange(line.ContentStart, line.ContentEnd).Text;
            var full = new TextBlock { Text = text, FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight };
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(full.DesiredSize.Width <= line.ActualWidth + 1
                && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(line) == null,
                $"'{text}' is cut off ({line.ActualWidth:0} of {full.DesiredSize.Width:0} DIP)");
        }

        private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in Visuals<T>(child)) yield return below;
            }
        }

        [Fact]
        public void An_open_toast_changes_language() => Sta.Run(() =>
        {
            var activity = new ActivityAggregator(now: () => TimeSpan.Zero);
            var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity,
                geometry: () => Tuple.Create(new ToastBounds(0, 0, 900, 600), new ToastBounds(0, 0, 1200, 800)));
            try
            {
                activity.ShowStatus(L.T("toast.connected.title"), "", 60, () => new ActivityStatusText(L.T("toast.connected.title"), ""));
                manager.Render();
                var window = Field<McpToastWindow>(manager, "_window");
                Assert.Equal("Agent connected", Field<ToastCardViewModel>(window, "_card").Title);
                ChangeFromAnotherThread("es");
                Assert.True(Sta.PumpUntil(() => Field<ToastCardViewModel>(window, "_card").Title == "Conectado", 3000));
            }
            finally { manager.DismissAllImmediate(); manager.Dispose(); }
        });
    }
}
