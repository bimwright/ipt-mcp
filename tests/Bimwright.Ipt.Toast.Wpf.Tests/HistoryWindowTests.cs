using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Infrastructure.UI;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Presentation;
using Bimwright.Ipt.Shared.Presentation.History;
using Bimwright.Ipt.Shared.Views;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Toast.Wpf.Tests;

public sealed class HistoryWindowTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ipt-history-wpf-" + Guid.NewGuid().ToString("N"));

    public HistoryWindowTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        McpLogger.LocalAppDataOverride = null;
        try { Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void HistoryWindow_renders_4_cards_server_toggle_batch_filtering_special_keys_spill_and_rerun_error_chrome()
        => Sta.Run(() =>
        {
            using var bindings = new WpfBindingErrors();
            var runtime = new FakeHistoryRuntime();
            var dialogs = new FakeHistoryDialogs();

            var readEntry = new McpCallEntry
            {
                Index = 1,
                ToolName = "list_parameters",
                ToolDescription = "List document parameters.",
                IsReadOnly = true,
                ParamsJson = "{}",
                ResultJson = "{\"count\":0}",
                Success = true,
                DurationMs = 18,
                Timestamp = DateTime.Now.AddMinutes(-12)
            };
            var extrudeEntry = new McpCallEntry
            {
                Index = 2,
                ToolName = "extrude",
                ToolDescription = "Extrude a sketch profile.",
                IsReadOnly = false,
                ParamsJson = "{\"profile\":\"Sketch1\",\"distance_mm\":15}",
                ResultJson = "{\"feature\":\"Extrusion1\"}",
                Success = true,
                DurationMs = 240,
                Timestamp = DateTime.Now
            };
            var ilogicRedacted = new McpCallEntry
            {
                Index = 3,
                ToolName = "ilogic_run_snippet",
                ToolDescription = "Run an iLogic snippet.",
                IsReadOnly = false,
                ParamsJson = "{\"code_hash\":\"abc\",\"code_length\":12}",
                SourceBodyRedacted = true,
                Success = false,
                ErrorMessage = "RULE_FAILED",
                DurationMs = 55,
                Timestamp = DateTime.Now.AddSeconds(5)
            };

            runtime.Entries.Add(readEntry);
            runtime.Entries.Add(extrudeEntry);
            runtime.Entries.Add(ilogicRedacted);

            var window = new HistoryWindow(runtime, dialogs);
            try
            {
                window.Show();
                Pump();

                var vm = (ActivityHistoryViewModel)window.DataContext;
                var view = Field<ActivityHistoryView>(window, "_activitiesView");
                var grid = Field<DataGrid>(view, "_grid");
                var rerunButton = Field<Button>(view, "_rerunButton");
                var status = Field<TextBlock>(window, "_shellStatus");

                Assert.Equal(status.Text, vm.StatusText);
                Assert.Contains("BIMwright", window.Title);

                // Authoritative IsReadOnly drives KindFilter and iLogic redacted cannot rerun.
                vm.KindFilter = "write";
                Pump();
                var writeVisible = grid.Items.OfType<McpCallEntry>().ToList();
                Assert.DoesNotContain(readEntry, writeVisible);
                Assert.Contains(extrudeEntry, writeVisible);
                vm.KindFilter = "all";
                Pump();

                grid.SelectedItem = ilogicRedacted;
                Pump();
                Assert.False(vm.CanRerun(ilogicRedacted));
                Assert.False(rerunButton.IsEnabled);

                // Left header shows Commands (N).
                var activityGroup = Field<GroupBox>(view, "_activityGroup");
                Assert.Equal(L.T("history.group.commands", ("count", 3)), activityGroup.Header);

                // WHAT card starts with Server row collapsed; clicking _whatName toggles it.
                grid.SelectedItem = extrudeEntry;
                Pump();
                var whatName = Field<TextBlock>(view, "_whatName");
                var whatDesc = Field<TextBox>(view, "_whatDesc");
                var serverRow = Field<Grid>(view, "_serverDescRow");
                var serverDescBox = Field<TextBox>(view, "_serverDescBox");
                var serverBadge = Field<Border>(view, "_serverBadge");

                Assert.False(vm.ShowServerDescription);
                Assert.Equal(Visibility.Collapsed, serverRow.Visibility);
                Assert.True(whatDesc.IsReadOnly);
                Assert.Equal("Extrude a sketch profile.", whatDesc.Text);

                whatName.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                });
                Pump();
                Assert.True(vm.ShowServerDescription);
                Assert.Equal(Visibility.Visible, serverRow.Visibility);
                Assert.True(serverDescBox.IsReadOnly);
                Assert.Equal("Full server description for inventor_extrude.", serverDescBox.Text);
                Assert.Equal(Visibility.Visible, whatDesc.Visibility);
                Assert.IsType<ToolTip>(serverBadge.ToolTip);

                grid.SelectedItem = ilogicRedacted;
                Pump();
                Assert.Equal(L.T("history.what.serverUnavailable"), serverDescBox.Text);

                whatName.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent
                });
                Pump();
                Assert.False(vm.ShowServerDescription);
                Assert.Equal(Visibility.Collapsed, serverRow.Visibility);

                // All 4 cards (WHAT, INPUT, RUN, OUTPUT) collapse and re-expand independently.
                foreach (var sectionField in new[] { "_whatCardSection", "_inputCardSection", "_runCardSection", "_outputCardSection" })
                {
                    var sec = Field<object>(view, sectionField);
                    var toggle = (Button)sec.GetType().GetField("Toggle")!.GetValue(sec)!;
                    var content = (Border)sec.GetType().GetField("Content")!.GetValue(sec)!;
                    Assert.Equal(Visibility.Visible, content.Visibility);
                    InvokeClick(toggle);
                    Pump();
                    Assert.Equal(Visibility.Collapsed, content.Visibility);
                    InvokeClick(toggle);
                    Pump();
                    Assert.Equal(Visibility.Visible, content.Visibility);
                }

                // RUN card sits between INPUT and OUTPUT and includes Est. tokens.
                var runCard = Field<Border>(view, "_runCard");
                var runGrid = Field<Grid>(view, "_runGrid");
                Assert.Equal(Visibility.Visible, runCard.Visibility);
                Assert.True(runGrid.Children.Count >= 12);
                Assert.Contains("Est. tokens", CollectText(runGrid));

                // Burst grouping splits >= 5 min gap into 2 groups.
                var viewSource = Field<CollectionViewSource>(view, "_viewSource");
                Assert.NotNull(viewSource.View.Groups);
                Assert.Equal(2, viewSource.View.Groups.Count);
                Assert.Equal(nameof(McpCallEntry.Timestamp), Field<DataGridColumn>(view, "_colTime").SortMemberPath);

                // INPUT renders "No input needed" for zero-param schema and typed signature + defaults for schema tools.
                grid.SelectedItem = readEntry;
                Pump();
                Assert.Contains(L.T("history.input.noInputNeeded"),
                    CollectText(Field<ContentControl>(view, "_inputContent").Content as DependencyObject));

                grid.SelectedItem = extrudeEntry;
                Pump();
                var extrudeInputText = CollectText(Field<ContentControl>(view, "_inputContent").Content as DependencyObject);
                Assert.Contains("profile", extrudeInputText);
                Assert.Contains("\"Sketch1\"", extrudeInputText);
                Assert.Contains("operation", extrudeInputText);
                Assert.Contains("\"join\"", extrudeInputText);

                // P2 regression: successful rerun followed by throwing rerun clears RerunOutput, green pill, and stale RUN metadata.
                runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
                var okRerunTask = vm.RerunCommand.ExecuteAsync();
                runtime.Complete();
                PumpUntil(okRerunTask);
                Assert.NotNull(vm.RerunOutput);
                Assert.True(Field<bool>(view, "_detailShowsRerun"));

                runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
                var errRerunTask = vm.RerunCommand.ExecuteAsync();
                runtime.Next.SetException(new InvalidOperationException("fixture rerun exception"));
                PumpUntil(errRerunTask);

                var crimson = Color.FromRgb(0xC5, 0x30, 0x30);
                var roseBg = Color.FromRgb(0xFE, 0xF2, 0xF2);
                var greenBg = Color.FromRgb(0xEC, 0xFD, 0xF5);
                var runCardSec = Field<object>(view, "_runCardSection");
                var outCardSec = Field<object>(view, "_outputCardSection");
                var runAccent = (SolidColorBrush)((Border)runCardSec.GetType().GetField("AccentBar")!.GetValue(runCardSec)!).BorderBrush;
                var outAccent = (SolidColorBrush)((Border)outCardSec.GetType().GetField("AccentBar")!.GetValue(outCardSec)!).BorderBrush;
                var runMeta = ((TextBlock)runCardSec.GetType().GetField("Meta")!.GetValue(runCardSec)!).Text;
                var outMeta = ((TextBlock)outCardSec.GetType().GetField("Meta")!.GetValue(outCardSec)!).Text;
                var failText = L.T("history.footer.fail");
                var expectedErr = L.T("history.rerun.failed", ("message", "fixture rerun exception"));

                Assert.Null(vm.RerunOutput);
                Assert.Equal(expectedErr, vm.RerunError);
                Assert.Equal(UiTone.Error, vm.StatusTone);
                Assert.Equal(expectedErr, vm.StatusText);
                Assert.Equal(crimson, runAccent.Color);
                Assert.Equal(crimson, outAccent.Color);
                Assert.Contains(failText, runMeta);
                Assert.DoesNotContain(L.T("history.footer.ok"), runMeta);
                Assert.Equal(failText, outMeta);

                var errOutText = CollectText(Field<StackPanel>(view, "_outputContainer"));
                var headerPrefix = L.T("history.rerun.resultHeader", ("time", "__TIME__"))
                    .Split(new[] { "__TIME__" }, StringSplitOptions.None)[0];
                Assert.DoesNotContain(headerPrefix, errOutText);
                Assert.Contains(expectedErr, errOutText);

                // Detach/reattach (OnUnloaded -> OnLoaded) preserves RerunError chrome instead of wiping it.
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Pump();
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Pump();
                outMeta = ((TextBlock)outCardSec.GetType().GetField("Meta")!.GetValue(outCardSec)!).Text;
                Assert.Equal(failText, outMeta);
                Assert.Contains(expectedErr, CollectText(Field<StackPanel>(view, "_outputContainer")));

                // Non-throwing failed rerun (Success = false) renders rose pill instead of green.
                grid.SelectedItem = extrudeEntry;
                Pump();
                runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
                var softFailTask = vm.RerunCommand.ExecuteAsync();
                runtime.CompleteFailed("command failed");
                PumpUntil(softFailTask);
                var rerunPill = Field<StackPanel>(view, "_outputContainer")
                    .Children.OfType<WrapPanel>().FirstOrDefault()?
                    .Children.OfType<Border>().FirstOrDefault();
                var rerunPillColor = (rerunPill?.Background as SolidColorBrush)?.Color;
                Assert.NotNull(rerunPill);
                Assert.Equal(roseBg, rerunPillColor);
                Assert.NotEqual(greenBg, rerunPillColor);

                // Batch expand, hierarchical numbering, back-to-batch, failed filter, jump chip, and tie-breaker sort.
                var batchCall = new McpCallEntry
                {
                    Index = 4,
                    ToolName = "batch_execute",
                    IsReadOnly = false,
                    ParamsJson = "{\"commands\":[{\"command\":\"extrude\",\"params\":{\"profile\":\"S1\"}},{\"command\":\"extrude\",\"params\":{\"profile\":\"S2\"}}],\"continue_on_error\":true}",
                    ResultJson = "{\"ok\":false,\"results\":[{\"index\":0,\"ok\":true,\"data\":{\"feature\":\"E1\"}},{\"index\":1,\"ok\":false,\"error\":\"boom\"}],\"rolled_back\":false}",
                    Success = false,
                    Timestamp = DateTime.Now.AddSeconds(20)
                };
                runtime.Entries.Add(batchCall);
                Pump();
                view.ToggleBatchExpanded(batchCall);
                Pump();
                var batchChildren = grid.Items.OfType<McpCallEntry>().Where(e => e.IsBatchChild && e.BatchParent == batchCall).ToList();
                Assert.Equal(2, batchChildren.Count);
                var rowLabels = Field<Dictionary<McpCallEntry, string>>(view, "_rowNumberLabels");
                Assert.Equal("1", rowLabels[batchCall]);
                Assert.Equal("1.1", rowLabels[batchChildren[0]]);
                Assert.Equal("1.2", rowLabels[batchChildren[1]]);

                vm.ResultFilter = "failed";
                Pump();
                var visibleFailed = grid.Items.OfType<McpCallEntry>().ToList();
                Assert.Contains(batchCall, visibleFailed);
                var failedChild = visibleFailed.FirstOrDefault(e => e.IsBatchChild && e.BatchParent == batchCall && !e.Success);
                Assert.NotNull(failedChild);
                Assert.False(Field<Dictionary<McpCallEntry, string>>(view, "_rowNumberLabels")[failedChild!].StartsWith("0.", StringComparison.Ordinal));

                grid.SelectedItem = failedChild;
                Pump();
                Assert.False(vm.CanRerun(failedChild));
                var backBtn = Field<Button>(view, "_backToBatchButton");
                Assert.Equal(Visibility.Visible, backBtn.Visibility);
                InvokeClick(backBtn);
                Pump();
                Assert.Same(batchCall, grid.SelectedItem);

                vm.ResultFilter = "all";
                Pump();
                view.ToggleBatchExpanded(batchCall);
                Pump();

                // Clicking jump chip while sorted by ToolName restores Time sort (Timestamp -> Index -> BatchChildOrder).
                grid.SelectedItem = batchCall;
                Pump();
                viewSource.View.SortDescriptions.Clear();
                viewSource.View.SortDescriptions.Add(new SortDescription(nameof(McpCallEntry.ToolName), ListSortDirection.Ascending));
                typeof(ActivityHistoryView).GetMethod("RefreshViewWithGrouping", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, null);
                Pump();
                var firstChip = FindVisualDescendant<Button>(Field<ContentControl>(view, "_inputContent"));
                Assert.NotNull(firstChip);
                InvokeClick(firstChip!);
                Pump();
                Assert.True(grid.SelectedItem is McpCallEntry jumped && jumped.IsBatchChild && jumped.BatchParent == batchCall);
                Assert.Equal(3, viewSource.View.SortDescriptions.Count);
                Assert.Equal(nameof(McpCallEntry.Timestamp), viewSource.View.SortDescriptions[0].PropertyName);
                Assert.Equal(nameof(McpCallEntry.Index), viewSource.View.SortDescriptions[1].PropertyName);
                Assert.Equal(nameof(McpCallEntry.BatchChildOrder), viewSource.View.SortDescriptions[2].PropertyName);

                // Special-key DataGrid (brackets, commas, underscores) binds with 0 WPF binding errors & literal TextBlock header.
                var specialKeysEntry = new McpCallEntry
                {
                    Index = 5,
                    ToolName = "list_parameters",
                    IsReadOnly = true,
                    ParamsJson = "{}",
                    ResultJson = "{\"rows\":[{\"Area [m²]\":\"42.5\",\"Cost, Total\":\"1000\",\"element_id\":77}]}",
                    Success = true,
                    Timestamp = DateTime.Now.AddSeconds(30)
                };
                runtime.Entries.Add(specialKeysEntry);
                Pump();
                grid.SelectedItem = specialKeysEntry;
                Pump();
                var outGrid = FindVisualDescendant<DataGrid>(Field<StackPanel>(view, "_outputContainer"));
                Assert.NotNull(outGrid);
                Assert.Equal(3, outGrid!.Columns.Count);
                var hdr = Assert.IsType<TextBlock>(outGrid.Columns[2].Header);
                Assert.Equal("element_id", hdr.Text);

                // Spill banner security: Open folder appears only when SpillPath is inside trusted local spill root and exists.
                var localRoot = Path.Combine(_tempRoot, "local");
                var safeSpill = Path.Combine(localRoot, "Bimwright", "ipt-mcp", "spill", "send_code-result-1.json");
                Directory.CreateDirectory(Path.GetDirectoryName(safeSpill)!);
                File.WriteAllText(safeSpill, "{}");
                McpLogger.LocalAppDataOverride = localRoot;

                var trustedSpillEntry = new McpCallEntry
                {
                    Index = 6,
                    ToolName = "send_code",
                    IsReadOnly = false,
                    ParamsJson = "{\"code\":\"return 1;\"}",
                    CodeSnippet = "return 1;",
                    ResultJson = "{\"result\":null,\"result_truncated\":true,\"result_file\":\"[REDACTED]\",\"result_bytes\":70000}",
                    OutputSpilled = true,
                    SpillPath = safeSpill,
                    Success = true,
                    Timestamp = DateTime.Now.AddSeconds(35)
                };
                runtime.Entries.Add(trustedSpillEntry);
                Pump();
                grid.SelectedItem = trustedSpillEntry;
                Pump();
                Assert.Contains(L.T("history.output.openFolder"), CollectText(Field<StackPanel>(view, "_outputContainer")));

                var untrustedSpillEntry = new McpCallEntry
                {
                    Index = 7,
                    ToolName = "send_code",
                    IsReadOnly = false,
                    ParamsJson = "{\"code\":\"return 1;\"}",
                    CodeSnippet = "return 1;",
                    ResultJson = "{\"result\":null,\"result_truncated\":true,\"result_file\":\"\\\\\\\\attacker\\\\share\\\\x.json\"}",
                    OutputSpilled = true,
                    SpillPath = "\\\\attacker\\share\\x.json",
                    Success = true,
                    Timestamp = DateTime.Now.AddSeconds(36)
                };
                runtime.Entries.Add(untrustedSpillEntry);
                Pump();
                grid.SelectedItem = untrustedSpillEntry;
                Pump();
                var untrustedOutText = CollectText(Field<StackPanel>(view, "_outputContainer"));
                Assert.Contains(L.T("history.output.copyPath"), untrustedOutText);
                Assert.DoesNotContain(L.T("history.output.openFolder"), untrustedOutText);
            }
            finally
            {
                window.CloseForShutdown();
                Pump();
            }

            bindings.AssertClean();
        });

    [Fact]
    public void HistoryRuntime_Rerun_redacts_send_code_result_fields_and_runs_inside_HistoryWindow()
        => Sta.Run(() =>
        {
            var log = new McpSessionLog();
            var dispatcher = new CommandDispatcher(new Dictionary<string, IInventorCommand>(), 5_000_000);
            var realRuntime = new HistoryRuntime(log, dispatcher, (_, _) =>
                Task.FromResult(InventorCommandResult.Success(Guid.NewGuid(), new JObject
                {
                    ["result"] = "secret_output_text",
                    ["stdout"] = "user C:\\Users\\Alice\\secret.ipt"
                }, new InventorResponseMeta())));

            var window = new HistoryWindow(realRuntime, new FakeHistoryDialogs());
            try
            {
                window.Show();
                Pump();

                var rerunTask = realRuntime.Rerun(new HistoryRerunRequest
                {
                    OriginalIndex = 1,
                    ToolName = "send_code",
                    ParamsJson = "{\"code\":\"return 1;\"}"
                });
                PumpUntil(rerunTask);
                var rerunOut = rerunTask.GetAwaiter().GetResult();
                Assert.NotNull(rerunOut.Entry.ResultJson);
                Assert.DoesNotContain("secret_output_text", rerunOut.Entry.ResultJson);
                Assert.DoesNotContain("Alice", rerunOut.Entry.ResultJson);

                window.Close();
                Pump();
                Assert.False(window.IsVisible);
            }
            finally
            {
                window.CloseForShutdown();
                Pump();
            }
        });

    [Fact]
    public void HistoryWindow_blocks_compile_only_send_code_rerun_and_isolates_inflight_rerun_per_row()
        => Sta.Run(() =>
        {
            using var bindings = new WpfBindingErrors();
            McpSessionLog.ConfigLoader = () => new IptPrivacyConfig(_ => null);
            try
            {
                var log = new McpSessionLog();
                var compileEntry = new McpCallEntry
                {
                    ToolName = "send_code",
                    ToolDescription = "Execute C# in Inventor.",
                    ParamsJson = "{\"code\":\"return 1;\",\"compile_only\":true}",
                    CodeSnippet = "return 1;",
                    ResultJson = "{\"ok\":true}",
                    Success = true,
                    DurationMs = 15,
                    Timestamp = DateTime.Now.AddSeconds(-20)
                };
                log.Add(compileEntry);

                var rowA = new McpCallEntry
                {
                    Index = 2,
                    ToolName = "extrude",
                    ToolDescription = "Extrude sketch.",
                    IsReadOnly = false,
                    ParamsJson = "{\"profile\":\"Sketch1\",\"distance_mm\":10}",
                    ResultJson = "{\"feature\":\"Extrusion1\"}",
                    Success = true,
                    DurationMs = 100,
                    Timestamp = DateTime.Now.AddSeconds(-10)
                };
                var rowB = new McpCallEntry
                {
                    Index = 3,
                    ToolName = "list_parameters",
                    ToolDescription = "List document parameters.",
                    IsReadOnly = true,
                    ParamsJson = "{}",
                    ResultJson = "{\"count\":0}",
                    Success = true,
                    DurationMs = 12,
                    Timestamp = DateTime.Now
                };

                var runtime = new FakeHistoryRuntime();
                runtime.Entries.Add(compileEntry);
                runtime.Entries.Add(rowA);
                runtime.Entries.Add(rowB);

                var window = new HistoryWindow(runtime, new FakeHistoryDialogs());
                try
                {
                    window.Show();
                    Pump();

                    var vm = (ActivityHistoryViewModel)window.DataContext;
                    var view = Field<ActivityHistoryView>(window, "_activitiesView");
                    var grid = Field<DataGrid>(view, "_grid");
                    var rerunButton = Field<Button>(view, "_rerunButton");
                    var warningLabel = Field<TextBlock>(view, "_warningLabel");
                    var runGrid = Field<Grid>(view, "_runGrid");
                    var outContainer = Field<StackPanel>(view, "_outputContainer");
                    var outCardSec = Field<object>(view, "_outputCardSection");
                    var runCardSec = Field<object>(view, "_runCardSection");

                    // 1. Redacted compile_only send_code sets Script, blocks rerun, shows freshInputs warning and Mode in RUN.
                    grid.SelectedItem = compileEntry;
                    Pump();
                    Assert.NotNull(compileEntry.Script);
                    Assert.False(vm.CanRerun(compileEntry));
                    Assert.False(rerunButton.IsEnabled);
                    Assert.Equal(Visibility.Visible, warningLabel.Visibility);
                    Assert.Equal(L.T("script.history.freshInputs"), warningLabel.Text.Replace("\u200B", ""));
                    var runText = CollectText(runGrid);
                    Assert.Contains(L.T("history.run.mode"), runText);
                    Assert.Contains("script · compile_only", runText);

                    // 2. Selecting row B while row A's rerun is in flight does NOT write row A's RerunOutput onto row B.
                    grid.SelectedItem = rowA;
                    Pump();
                    runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
                    var inflightOk = vm.RerunCommand.ExecuteAsync();
                    grid.SelectedItem = rowB;
                    Pump();
                    runtime.Complete();
                    PumpUntil(inflightOk);

                    Assert.Null(vm.RerunOutput);
                    Assert.Null(vm.RerunError);
                    Assert.False(Field<bool>(view, "_detailShowsRerun"));
                    var headerPrefix = L.T("history.rerun.resultHeader", ("time", "__TIME__"))
                        .Split(new[] { "__TIME__" }, StringSplitOptions.None)[0];
                    Assert.DoesNotContain(headerPrefix, CollectText(outContainer));
                    Assert.Contains("12ms", vm.StatusText);

                    // 3. Selecting row B while row A's rerun faults does NOT write row A's RerunError onto row B.
                    grid.SelectedItem = rowA;
                    Pump();
                    runtime.Next = new TaskCompletionSource<HistoryRerunOutput>();
                    var inflightErr = vm.RerunCommand.ExecuteAsync();
                    grid.SelectedItem = rowB;
                    Pump();
                    runtime.Next.SetException(new InvalidOperationException("row A boom"));
                    PumpUntil(inflightErr);

                    Assert.Null(vm.RerunOutput);
                    Assert.Null(vm.RerunError);
                    Assert.DoesNotContain("row A boom", CollectText(outContainer));
                    var outMeta = ((TextBlock)outCardSec.GetType().GetField("Meta")!.GetValue(outCardSec)!).Text;
                    Assert.NotEqual(L.T("history.footer.fail"), outMeta);
                    var runAccent = (SolidColorBrush)((Border)runCardSec.GetType().GetField("AccentBar")!.GetValue(runCardSec)!).BorderBrush;
                    Assert.NotEqual(Color.FromRgb(0xC5, 0x30, 0x30), runAccent.Color);
                    Assert.Contains("12ms", vm.StatusText);
                }
                finally
                {
                    window.CloseForShutdown();
                    Pump();
                }
            }
            finally
            {
                McpSessionLog.ConfigLoader = IptPrivacyConfig.Load;
            }

            bindings.AssertClean();
        });

    private static T Field<T>(object value, string name) =>
        (T)value.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(value)!;

    private static void InvokeClick(Button button) =>
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    private static T? FindVisualDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null) return null;
        if (root is T match) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep)
            {
                var found = FindVisualDescendant<T>(dep);
                if (found != null) return found;
            }
        }
        if (root is Visual)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var found = FindVisualDescendant<T>(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
        }
        return null;
    }

    private static string CollectText(DependencyObject? root)
    {
        if (root == null) return string.Empty;
        var parts = new List<string>();
        void Walk(DependencyObject? node)
        {
            if (node == null) return;
            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) parts.Add(tb.Text);
            else if (node is TextBox box && !string.IsNullOrEmpty(box.Text)) parts.Add(box.Text);
            else if (node is ContentControl cc && cc.Content is string textContent && !string.IsNullOrEmpty(textContent)) parts.Add(textContent);
            else if (node is RichTextBox rtb && rtb.Document != null)
            {
                var text = new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text.Trim();
                if (!string.IsNullOrEmpty(text)) parts.Add(text);
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject dep) Walk(dep);
        }
        Walk(root);
        return string.Join(" | ", parts).Replace("\u200B", "");
    }

    private static void Pump() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void PumpUntil(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(5))
            Pump();
        Assert.True(task.IsCompleted, "async fixture completed within timeout");
        task.GetAwaiter().GetResult();
    }

    private sealed class FakeHistoryDialogs : IHistoryDialogs
    {
        public bool Accept = true;
        public bool ConfirmNewSession() => Accept;
        public bool ConfirmRerun(bool redacted) => Accept;
    }

    private sealed class FakeHistoryRuntime : IHistoryRuntime
    {
        public ObservableCollection<McpCallEntry> Entries { get; } = new ObservableCollection<McpCallEntry>();
        public event EventHandler? LanguageChanged { add { } remove { } }
        public int LanguageVersion => 1;
        public HistoryRerunRequest? LastRequest;
        public TaskCompletionSource<HistoryRerunOutput> Next = new TaskCompletionSource<HistoryRerunOutput>();

        public Task<HistoryRerunOutput> Rerun(HistoryRerunRequest request)
        {
            LastRequest = request;
            return Next.Task;
        }

        public void Complete() => Next.SetResult(new HistoryRerunOutput
        {
            OriginalIndex = LastRequest!.OriginalIndex,
            Entry = new McpCallEntry { Success = true, ToolName = LastRequest.ToolName, IsReadOnly = false, ResultJson = "{}" },
            CompletedAt = DateTime.Now
        });

        public void CompleteFailed(string error) => Next.SetResult(new HistoryRerunOutput
        {
            OriginalIndex = LastRequest!.OriginalIndex,
            Entry = new McpCallEntry { Success = false, ToolName = LastRequest.ToolName, IsReadOnly = false, ErrorMessage = error },
            CompletedAt = DateTime.Now
        });

        public void Activate() { }
        public void Deactivate() { }
        public int LoadPastSessions() => 0;
        public void ClearSession() => Entries.Clear();
        public void RefreshSummaries() { }
        public string? Description(string? toolName) => toolName;
        public string? ServerDescription(string? toolName) =>
            toolName == "extrude" ? "Full server description for inventor_extrude." : null;
        public string? ParametersSchema(string? toolName) => toolName == "list_parameters"
            ? "{\"type\":\"object\",\"properties\":{}}"
            : toolName == "extrude"
                ? "{\"type\":\"object\",\"properties\":{\"profile\":{\"type\":\"string\"},\"distance_mm\":{\"type\":\"number\",\"default\":10},\"operation\":{\"type\":\"string\",\"enum\":[\"join\",\"cut\",\"intersect\"],\"default\":\"join\"}},\"required\":[\"profile\"]}"
                : null;
        public bool? IsReadOnly(string? toolName) => toolName == "list_parameters";
        public string? FindCode(string hash) => hash == "fixture" ? "return 2;" : null;
        public void OpenLogs() { }
        public void Dispose() { }
    }

    private sealed class WpfBindingErrors : IDisposable
    {
        private readonly SourceLevels _previousLevel;
        private readonly BindingErrorListener _listener;

        public WpfBindingErrors()
        {
            PresentationTraceSources.Refresh();
            var source = PresentationTraceSources.DataBindingSource;
            _previousLevel = source.Switch.Level;
            source.Switch.Level = SourceLevels.Error;
            _listener = new BindingErrorListener();
            source.Listeners.Add(_listener);
        }

        public void AssertClean()
        {
            Assert.True(_listener.Messages.Count == 0,
                "Unexpected WPF data-binding errors:\n" + string.Join("\n", _listener.Messages));
        }

        public void Dispose()
        {
            var source = PresentationTraceSources.DataBindingSource;
            source.Listeners.Remove(_listener);
            source.Switch.Level = _previousLevel;
            _listener.Dispose();
        }

        private sealed class BindingErrorListener : TraceListener
        {
            public List<string> Messages { get; } = new List<string>();
            public override void Write(string? message) { }
            public override void WriteLine(string? message)
            {
                if (!string.IsNullOrWhiteSpace(message))
                    Messages.Add(message!);
            }
        }
    }
}
