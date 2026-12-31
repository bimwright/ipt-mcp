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
using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Reports.Host;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Reports.Views;
using Bimwright.Ipt.Shared.Update;
using Bimwright.Ipt.Shared.Views;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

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

        private FakeStatusRuntime Runtime() => new()
        {
            OnLanguage = value =>
            {
                L.SetPreference(value);
                return ToastConfigStore.SaveLanguage(Config, value);
            },
        };

        private static IEnumerable<DependencyObject> Tree(DependencyObject root) =>
            LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(child => new[] { child }.Concat(Tree(child)));

        private static string Shown(StatusWindow window) => string.Join("\n", Tree(window).OfType<TextBlock>()
            .Select(text => string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text)))
            .Concat(Tree(window).OfType<Button>().Select(button => button.Content as string)));

        [Fact]
        public void The_language_choice_saves_and_relabels_the_open_Status_window() => Sta.Run(() =>
        {
            var runtime = Runtime();
            var window = StatusWindowTests.Show(runtime);
            try
            {
                var language = StatusWindowTests.Field<ComboBox>(window, "_language");
                var horizontal = StatusWindowTests.Field<ComboBox>(window, "_horizontal");
                Assert.Equal(new object[] { "Automatic (Inventor)", "English", "Español" },
                    language.Items.Cast<ComboBoxItem>().Select(item => item.Content));
                Assert.Equal(1, language.SelectedIndex);
                // The two notes the old dialog had wrong, and the privacy promise.
                Assert.Contains("Lets the agent run C# in this Inventor. On by default.", Shown(window));
                Assert.Contains("Off by default. An MCP client turns them on with --enable-call-log", Shown(window));
                Assert.Contains("Nothing is sent anywhere.", Shown(window));

                runtime.CanSave = false;
                horizontal.SelectedIndex = 1;                   // this one is not saved: an error line shows
                Assert.StartsWith("Preference could not be saved", StatusWindowTests.Error(window, "_horizontal"));

                language.SelectedIndex = 2;
                Assert.Equal(("es", "es"), (ToastConfigStore.LoadLanguage(Config), L.Language));
                Assert.Equal("ipt-mcp · Estado", window.Title);
                var shown = Shown(window);
                Assert.Contains("Idioma / Language", shown);    // the choice can be found from either language
                Assert.Contains("Destino: inventor-2026-4242", shown);
                Assert.Contains("la próxima vez que inicies Inventor", shown);
                Assert.Contains("Restablecer", shown);
                Assert.StartsWith("No se pudo guardar la preferencia", StatusWindowTests.Error(window, "_horizontal"));
                Assert.Equal("Automático (Inventor)", ((ComboBoxItem)language.Items[0]).Content);
                Assert.Equal(2, language.SelectedIndex);
                Assert.Equal("Derecha", horizontal.SelectionBoxItem);
                Assert.Equal(1, horizontal.SelectedIndex);

                language.SelectedIndex = 1;
                Assert.Equal("en", ToastConfigStore.LoadLanguage(Config));
                Assert.Contains("Target: inventor-2026-4242", Shown(window));
                language.SelectedIndex = 0;
                Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
            }
            finally { window.Close(); }
        });

        [Fact]
        public void A_language_that_cannot_be_saved_is_said_in_the_chosen_language() => Sta.Run(() =>
        {
            var window = StatusWindowTests.Show(new FakeStatusRuntime { CanSave = false });
            try
            {
                StatusWindowTests.Field<ComboBox>(window, "_language").SelectedIndex = 2;
                Assert.StartsWith("No se pudo guardar la preferencia", StatusWindowTests.Error(window, "_language"));
            }
            finally { window.Close(); }
        });

        /// <summary>At the smallest size of the window. Set IPT_UI_CAPTURE_DIR to keep the pictures.</summary>
        [Theory]
        [MemberData(nameof(All))]
        public void Labels_fit_the_Status_window(string code) => Sta.Run(() =>
        {
            L.SetPreference(code);
            var window = StatusWindowTests.Show(new FakeStatusRuntime());
            try
            {
                (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
                foreach (var tab in new[] { "_general", "_toast", "_about" })
                {
                    StatusWindowTests.Field<TabItem>(window, tab).IsSelected = true;
                    Sta.Pump(50);
                    Capture(window, $"status{tab}-{L.Language}.png");
                    var page = (ScrollViewer)StatusWindowTests.Field<TabItem>(window, tab).Content;
                    foreach (var control in Tree(page).OfType<FrameworkElement>().Where(e => e is TextBlock or Button or ComboBox && e.IsVisible))
                    {
                        var left = control.TranslatePoint(new Point(0, 0), page).X;
                        Assert.True(left >= 0 && left + control.ActualWidth <= page.ViewportWidth + 0.5, $"Outside the page: {control} {control.Tag}");
                        if (control is TextBlock text) AssertFits(text);
                        if (control is not ComboBox combo) continue;
                        foreach (var item in combo.Items)
                        {
                            var caption = new TextBlock { FontFamily = window.FontFamily, FontSize = window.FontSize, Text = item is ComboBoxItem i ? (string)i.Content : item + " s" };
                            caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            Assert.True(caption.DesiredSize.Width <= combo.ActualWidth - 40, "Cut off: " + caption.Text);   // 40: its padding and arrow
                        }
                    }
                }
            }
            finally { window.Close(); }
        });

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
