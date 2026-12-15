#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Xunit;

namespace Bimwright.Ipt.Tests.Reports
{
    /// <summary>BW-REPORT-001 (Wave 2C): Share and Import in the ipt-mcp Reports view model.</summary>
    public sealed class ReportsShareViewModelTests
    {
        private static AgentReport Local(string id, string token) => new AgentReport
        {
            ReportId = id, TaskId = "task-" + id, Summary = id, Outcome = "completed", CreatedUtc = "2026-12-15T09:00:00Z",
            Documents = { new ReportDocument { Ref = "d1", Token = token, Title = token } }
        };

        private static AgentReport Imported(string id, string matchName) => new AgentReport
        {
            ReportId = id, TaskId = "task-" + id, Summary = id, Outcome = "completed", CreatedUtc = "2026-12-15T09:00:00Z",
            Documents = { new ReportDocument { Ref = "d1", Title = matchName + ".ipt", MatchName = matchName } },
            Share = new ReportShare
            {
                SourceProduct = "ipt-mcp", SourceReportId = "source-" + id, SharedBy = "Nguyen Van A",
                SharedNote = "Check flange thickness", ImportedUtc = "2026-12-15T10:00:00.0000000Z"
            }
        };

        // RC-UI-02, RC-UI-04: import runs off caller thread, opens the imported report and switches filter to All.
        [Fact]
        public async Task Import_runs_in_background_and_opens_imported_report_under_All()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "Local.ipt", Title = "Local.ipt", MatchName = "Local" },
                Reports = new[] { Local("one", "Local.ipt") }
            };
            using var gate = new ManualResetEventSlim();
            using var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
            await vm.RefreshAsync();
            runtime.Importer = _ =>
            {
                gate.Wait(TimeSpan.FromSeconds(5));
                runtime.Reports = new[] { Local("one", "Local.ipt"), Imported("imp", "Other") };
                return new ReportImportOutcome { ReportId = "imp" };
            };
            var caller = Thread.CurrentThread.ManagedThreadId;
            var import = vm.ImportAsync(new[] { @"C:\Synthetic\a.bwreport" });
            Assert.False(import.IsCompleted);
            gate.Set();
            await import.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.NotEqual(caller, runtime.ImportThreadId);
            Assert.Equal("imp", vm.SelectedReport.ReportId);
            Assert.Equal(ReportFilter.All, vm.Filter);
            Assert.Equal(ReportStatusTone.Success, vm.StatusTone);
            Assert.True(vm.SelectedDetail.IsImported);
            Assert.Equal("Check flange thickness", vm.SelectedDetail.SharedNote);
        }

        // RC-SHR-04: re-import with same UpdatedUtc refreshes SelectedDetail when ImportedUtc changes.
        [Fact]
        public async Task Reimport_with_same_UpdatedUtc_refreshes_selected_detail()
        {
            var initial = Imported("imp", "Bracket");
            initial.UpdatedUtc = "2026-12-15T09:05:00.0000000Z";
            var updated = Imported("imp", "Bracket");
            updated.UpdatedUtc = "2026-12-15T09:05:00.0000000Z";
            updated.Share.SharedBy = "Reviewer B";
            updated.Share.SharedNote = "Updated note";
            updated.Share.ImportedUtc = "2026-12-15T11:00:00.0000000Z";

            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "Bracket.ipt", Title = "Bracket.ipt", MatchName = "Bracket" },
                Reports = new[] { initial }
            };
            runtime.Importer = _ =>
            {
                runtime.Reports = new[] { updated };
                return new ReportImportOutcome { ReportId = "imp", Replaced = true };
            };
            using var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
            await vm.RefreshAsync();
            Assert.Equal("Check flange thickness", vm.SelectedDetail.SharedNote);

            await vm.ImportAsync(new[] { @"C:\Synthetic\reimport.bwreport" });
            await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal("Reviewer B", vm.SelectedDetail.SharedBy);
            Assert.Equal("Updated note", vm.SelectedDetail.SharedNote);
        }

        // RC-UI-02: at most 20 files per import; extras and refused files count as skipped.
        [Fact]
        public async Task Import_caps_at_20_files_and_reports_specific_refusal_reasons()
        {
            var runtime = new FakeReportsRuntime();
            runtime.Importer = path => path.EndsWith("bad", StringComparison.Ordinal)
                ? new ReportImportOutcome { Error = ReportShareError.WrongProduct, SourceHost = "Revit" }
                : new ReportImportOutcome { ReportId = "id-" + path };
            using var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);

            var paths = Enumerable.Range(0, 22).Select(i => i < 2 ? "file" + i + ".bad" : "file" + i).ToList();
            await vm.ImportAsync(paths);
            Assert.Equal(20, runtime.ImportedPaths.Count);
            Assert.Equal(ReportStatusTone.Warning, vm.StatusTone);

            await vm.ImportAsync(new[] { "only.bad" });
            Assert.Contains("Revit", vm.StatusText);
            Assert.Equal(ReportStatusTone.Error, vm.StatusTone);
        }

        // RC-UI-01, RC-UI-04: export runs off caller thread, pins snapshot, masks From and remembers only on success.
        [Fact]
        public async Task Export_pins_snapshot_masks_from_and_remembers_only_on_success()
        {
            var first = Local("one", "Bracket.ipt");
            var second = Local("two", "Bracket.ipt");
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "Bracket.ipt", Title = "Bracket.ipt", MatchName = "Bracket" },
                Reports = new[] { first, second }
            };
            using var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
            await vm.RefreshAsync();
            vm.SelectedReport = vm.Reports.Single(r => r.ReportId == "two");

            using var gate = new ManualResetEventSlim();
            runtime.Exporter = () => gate.Wait(TimeSpan.FromSeconds(5));
            var caller = Thread.CurrentThread.ManagedThreadId;
            var export = vm.ExportAsync(first, @"C:\Synthetic\out\pinned.bwreport", "Nguyen Van A", "Check");
            Assert.False(export.IsCompleted);
            gate.Set();
            await export.WaitAsync(TimeSpan.FromSeconds(5));
            runtime.Exporter = null;

            Assert.NotEqual(caller, runtime.ExportThreadId);
            Assert.Equal("one", Assert.Single(runtime.Exports).Report.ReportId);
            Assert.Equal("Nguyen Van A", vm.SharedBy);
            Assert.Equal(ReportStatusTone.Success, vm.StatusTone);

            await vm.ExportAsync(first, @"C:\Synthetic\out\secret.bwreport", "Lead ghp_1234567890abcdef1234567890abcdef1234", "");
            Assert.DoesNotContain("ghp_1234567890", vm.SharedBy, StringComparison.Ordinal);

            runtime.ExportResult = ReportShareError.WriteFailed;
            var remembered = vm.SharedBy;
            await vm.ExportAsync(@"C:\Synthetic\out\fail.bwreport", "Should Not Save", "");
            Assert.Equal(remembered, vm.SharedBy);
            Assert.Equal(ReportStatusTone.Error, vm.StatusTone);

            runtime.ExportResult = ReportShareError.TooLarge;
            await vm.ExportAsync(@"C:\Synthetic\out\big.bwreport", "", "");
            Assert.Contains("2 MB", vm.StatusText);
        }

        // RC-UI-02: _revealKeepsStatus resets on failed refresh and ShowReport.
        [Fact]
        public async Task Reveal_status_flag_resets_after_failed_refresh_and_show_report()
        {
            var runtime = new FakeReportsRuntime
            {
                ActiveDocument = new ActiveDocumentIdentity { Token = "a" },
                Reports = new[] { Local("one", "a"), Local("two", "a") },
                Importer = _ => new ReportImportOutcome { ReportId = "imp" }
            };
            using var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
            await vm.RefreshAsync();
            runtime.LoadError = new IOException("disk busy");
            await vm.ImportAsync(new[] { "x.bwreport" });
            await vm.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ReportStatusTone.Error, vm.StatusTone);

            vm.ShowReport("two");
            Assert.Equal("two", vm.SelectedReport.ReportId);
            Assert.Equal("", vm.StatusText);
        }

        // RC-UI-04: overlapping ImportAsync calls serialize in order and skip queued work after Dispose.
        [Fact]
        public async Task Overlapping_imports_serialize_and_skip_queued_work_after_dispose()
        {
            using var gate = new ManualResetEventSlim();
            var started = new ManualResetEventSlim();
            var runtime = new FakeReportsRuntime
            {
                Importer = path =>
                {
                    if (path == "first.bwreport") { started.Set(); gate.Wait(TimeSpan.FromSeconds(5)); }
                    return new ReportImportOutcome { ReportId = "id-" + path };
                }
            };
            var vm = new ReportsViewModel(runtime, new FakeNavigation(), DisplayMode.Wide);
            var first = vm.ImportAsync(new[] { "first.bwreport" });
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            var second = vm.ImportAsync(new[] { "second.bwreport" });
            vm.Dispose();
            gate.Set();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { "first.bwreport" }, runtime.ImportedPaths);
        }
    }
}
