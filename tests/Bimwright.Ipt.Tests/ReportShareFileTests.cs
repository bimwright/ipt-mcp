#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Bimwright.Ipt.Server.Reports;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Reports;
using Bimwright.Ipt.Shared.Reports.Model;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Reports.Storage;
using Bimwright.Ipt.Shared.Security;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Ipt.Tests
{
    /// <summary>BW-REPORT-001 (Wave 2C): .bwreport export/import, security bounds, filename matching and server isolation for ipt-mcp.</summary>
    [Collection("Process-wide privacy state")]
    public sealed class ReportShareFileTests : IDisposable
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-report-share-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }

        private static ReportItem SampleItem(string body = "## Features\n- **Flange** 8 mm") => new ReportItem(
            "0123456789abcdef0123456789abcdef",
            "bracket-check-v2",
            "completed",
            "Checked bracket flange thickness",
            body,
            new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 15, 9, 5, 0, TimeSpan.Zero),
            "inventor-2026-4321",
            new[]
            {
                new ReportCall("inventor_extrude", "Bracket.ipt", new DateTimeOffset(2026, 12, 15, 9, 1, 0, TimeSpan.Zero), false),
                new ReportCall("inventor_fillet", "Bracket.ipt", new DateTimeOffset(2026, 12, 15, 9, 2, 0, TimeSpan.Zero), false),
                new ReportCall("inventor_place_occurrence", "Frame.iam", new DateTimeOffset(2026, 12, 15, 9, 3, 0, TimeSpan.Zero), false),
            },
            CallsTruncated: true);

        private static AgentReport SampleLocalReport(string body = "## Features\n- **Flange** 8 mm") =>
            IptReportAdapter.ToAgentReport(SampleItem(body), TimeZoneInfo.Utc);

        private static JObject ParseRaw(string json)
        {
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            return (JObject)JToken.ReadFrom(reader);
        }

        private static JObject Package(string product = "ipt-mcp", int formatVersion = 1, int schemaVersion = 1, string note = "Check flange")
        {
            var exported = ReportShareFile.Export(SampleLocalReport(), "Nguyen Van A", note, Now);
            Assert.Equal(ReportShareError.None, exported.Error);
            var root = ParseRaw(Encoding.UTF8.GetString(exported.Bytes));
            root["product"] = product;
            root["format_version"] = formatVersion;
            root["report"]["schema_version"] = schemaVersion;
            return root;
        }

        private static ReportImportResult Import(JObject root) =>
            ReportShareFile.Parse(new UTF8Encoding(false).GetBytes(root.ToString(Formatting.None)), Now);

        // RC-SHR-01, RC-SHR-03: export keeps agent body only (no Recorded writes), strips source/calls/tokens/paths, masks structured secrets without mangling identifiers.
        [Fact]
        public void Export_keeps_agent_body_only_strips_local_fields_and_masks_secrets()
        {
            var report = SampleLocalReport("ComponentOccurrencesEnumerator key ghp_1234567890abcdef1234567890abcdef1234(x) Bearer secretToken12345 password=shortpass");
            Assert.Contains("Recorded writes", report.Body);
            Assert.Contains("inventor_extrude", report.Body);
            report.Summary = "Checked ComponentOccurrencesEnumerator ghp_1234567890abcdef1234567890abcdef1234";

            var result = ReportShareFile.Export(report, "Lead ghp_1234567890abcdef1234567890abcdef1234", "Note", Now);

            Assert.Equal(ReportShareError.None, result.Error);
            Assert.NotNull(result.Bytes);
            Assert.False(result.Bytes.Length >= 3 && result.Bytes[0] == 0xEF && result.Bytes[1] == 0xBB && result.Bytes[2] == 0xBF);
            Assert.DoesNotContain("ghp_1234567890", result.SuggestedFileName, StringComparison.Ordinal);

            var text = Encoding.UTF8.GetString(result.Bytes);
            Assert.DoesNotContain("ghp_1234567890", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secretToken12345", text, StringComparison.Ordinal);
            Assert.DoesNotContain("shortpass", text, StringComparison.Ordinal);
            Assert.Contains("ComponentOccurrencesEnumerator", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Recorded writes", text, StringComparison.Ordinal);
            Assert.DoesNotContain("inventor_extrude", text, StringComparison.Ordinal);
            Assert.DoesNotContain("inventor-2026-4321", text, StringComparison.Ordinal);
            Assert.DoesNotContain("calls_truncated", text, StringComparison.Ordinal);

            var root = ParseRaw(text);
            Assert.Equal("bimwright-report", root.Value<string>("format"));
            Assert.Equal(1, root.Value<int>("format_version"));
            Assert.Equal("ipt-mcp", root.Value<string>("product"));
            Assert.Equal("2026-12-15T09:00:00.0000000Z", root["report"].Value<string>("created_utc"));
            Assert.Equal("2026-12-15T09:05:00.0000000Z", root["report"].Value<string>("updated_utc"));
            Assert.Equal(JTokenType.Null, root["report"]["source"].Type);
            Assert.Equal(JTokenType.Null, root["report"]["changes"].Type);
            Assert.Empty((JArray)root["report"]["links"]);
            var docs = (JArray)root["report"]["documents"];
            Assert.Equal(2, docs.Count);
            Assert.Equal("Bracket.ipt", docs[0].Value<string>("title"));
            Assert.Equal("Bracket", docs[0].Value<string>("match_name"));
            Assert.Null(docs[0]["token"]);
            Assert.Null(docs[0]["path"]);
            Assert.Equal("Frame", docs[1].Value<string>("match_name"));
            Assert.Contains(@"\[REDACTED\](x)", root["report"].Value<string>("body"));
        }

        // RC-SHR-03: ReportShareFile delegates to SecretMasker.MaskStructured, sharing prefixed-token and Bearer parity with SecretMasker.Mask without mangling PascalCase identifiers.
        [Theory]
        [InlineData("sk-live1234567890abcdef", "sk-live1234567890")]
        [InlineData("AKIAIOSFODNN7EXAMPLE", "AKIAIOSFODNN7EXAMPLE")]
        [InlineData("ASIAIOSFODNN7EXAMPLE", "ASIAIOSFODNN7EXAMPLE")]
        [InlineData("ghp_12345678901234567890abcd", "ghp_1234567890")]
        [InlineData("github_pat_12345678901234567890abcd", "github_pat_1234567890")]
        [InlineData("-----BEGIN RSA PRIVATE KEY-----", "BEGIN RSA PRIVATE KEY")]
        [InlineData("\"auth_token\": \"sessionSecret999\"", "sessionSecret999")]
        [InlineData("Authorization: Bearer tok_1234567890", "tok_1234567890")]
        public void MaskSecretText_shares_structured_credential_coverage_with_SecretMasker(string sample, string rawFragment)
        {
            var masked = ReportShareFile.MaskSecretText(sample + " ComponentOccurrencesEnumerator");
            Assert.Equal(SecretMasker.MaskStructured(sample + " ComponentOccurrencesEnumerator"), masked);
            Assert.DoesNotContain(rawFragment, masked, StringComparison.Ordinal);
            Assert.Contains("ComponentOccurrencesEnumerator", masked, StringComparison.Ordinal);
            Assert.DoesNotContain(rawFragment, SecretMasker.Mask(sample), StringComparison.Ordinal);
        }

        // RC-SHR-03, RC-MAT-03: path-like document_title never leaks directories and still matches by filename.
        [Fact]
        public void Export_strips_local_directory_when_document_title_is_full_path()
        {
            var item = new ReportItem(
                "0123456789abcdef0123456789abcdef", "path-title", "completed", "Checked bracket", "Body",
                new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero), null, "inventor-2026-1",
                new[] { new ReportCall("inventor_extrude", @"C:\Users\Alice\Projects\Bracket.ipt", null, false) }, false);
            var local = IptReportAdapter.ToAgentReport(item, TimeZoneInfo.Utc);

            var exported = ReportShareFile.Export(local, "Lead", "", Now);
            Assert.Equal(ReportShareError.None, exported.Error);
            var text = Encoding.UTF8.GetString(exported.Bytes);
            Assert.DoesNotContain(@"Users\\Alice", text, StringComparison.Ordinal);
            var root = ParseRaw(text);
            Assert.Equal("Bracket.ipt", root["report"]["documents"][0].Value<string>("title"));
            Assert.Equal("Bracket", root["report"]["documents"][0].Value<string>("match_name"));

            var imported = ReportShareFile.Parse(exported.Bytes, Now).Report;
            var active = new ActiveDocumentIdentity { Token = "Bracket.ipt", Path = @"D:\Other\Bracket.ipt", Title = "Bracket.ipt", MatchName = "Bracket" };
            Assert.True(ReportDocumentMatch.Matches(imported.Documents[0], active));
        }

        // RC-SHR-03: when agent wrote no body (null) but recorded calls existed, export still omits Recorded writes.
        [Fact]
        public void Export_with_null_agent_body_does_not_leak_recorded_writes()
        {
            var report = SampleLocalReport(body: null);
            Assert.Contains("Recorded writes", report.Body);

            var result = ReportShareFile.Export(report, "", "", Now);
            Assert.Equal(ReportShareError.None, result.Error);
            var root = ParseRaw(Encoding.UTF8.GetString(result.Bytes));
            Assert.Equal(JTokenType.Null, root["report"]["body"].Type);
        }

        // RC-SHR-02: exported filenames are masked and safe on Windows.
        [Theory]
        [InlineData("CON", "2026-12-15_agent-report.bwreport")]
        [InlineData("nul.txt", "2026-12-15_agent-report.bwreport")]
        [InlineData("   ...  ", "2026-12-15_agent-report.bwreport")]
        [InlineData("Bracket: L3 / A*B?. ", "2026-12-15_Bracket L3 A B.bwreport")]
        public void FileName_sanitizes_reserved_and_invalid_names(string summary, string expected)
        {
            Assert.Equal(expected, ReportShareFile.FileName(summary, new DateTime(2026, 12, 15)));
        }

        [Fact]
        public void FileName_truncates_long_summary_and_masks_secrets()
        {
            var words = string.Join(" ", Enumerable.Repeat("flange", 20));
            var longName = ReportShareFile.FileName(words, new DateTime(2026, 12, 15));
            Assert.True(longName.Length <= "2026-12-15_".Length + 60 + ".bwreport".Length);
            Assert.StartsWith("2026-12-15_flange flange", longName);

            var secretName = ReportShareFile.FileName("Token ghp_1234567890abcdef1234567890abcdef1234", new DateTime(2026, 12, 15));
            Assert.DoesNotContain("ghp_1234567890", secretName, StringComparison.Ordinal);
        }

        // RC-SHR-05: product check and newer version check.
        [Theory]
        [InlineData("rvt-mcp", "Revit")]
        [InlineData("dwg-mcp", "AutoCAD")]
        [InlineData("nwd-mcp", "Navisworks")]
        public void Import_rejects_other_products_with_their_host_name(string product, string host)
        {
            var res = Import(Package(product: product));
            Assert.Equal(ReportShareError.WrongProduct, res.Error);
            Assert.Equal(host, res.SourceHost);
        }

        [Fact]
        public void Import_rejects_newer_versions()
        {
            Assert.Equal(ReportShareError.NewerVersion, Import(Package(formatVersion: 2)).Error);
            Assert.Equal(ReportShareError.NewerVersion, Import(Package(schemaVersion: 2)).Error);
        }

        // RC-SEC-01..03: size cap before read, MaxDepth = 32, trailing tokens, strict types and limits.
        [Fact]
        public void Import_enforces_size_depth_syntax_types_and_limits()
        {
            Directory.CreateDirectory(_dir);
            var bigPath = Path.Combine(_dir, "big.bwreport");
            using (var s = new FileStream(bigPath, FileMode.CreateNew)) s.SetLength(ReportShareFile.MaxBytes + 1);
            Assert.Equal(ReportShareError.TooLarge, ReportShareFile.Read(bigPath, Now).Error);

            JToken deep = new JObject();
            for (var i = 0; i < 40; i++) deep = new JObject { ["n"] = deep };
            var nested = Package();
            nested["extra"] = deep;
            Assert.Equal(ReportShareError.InvalidFormat, Import(nested).Error);

            var trailing = new UTF8Encoding(false).GetBytes(Package().ToString(Formatting.None) + " trailing");
            Assert.Equal(ReportShareError.InvalidFormat, ReportShareFile.Parse(trailing, Now).Error);

            var numericSummary = Package();
            numericSummary["report"]["summary"] = 12345;
            Assert.Equal(ReportShareError.InvalidFormat, Import(numericSummary).Error);

            var badFrom = Package();
            badFrom["shared_by"] = "Line1\nLine2";
            Assert.Equal(ReportShareError.Invalid, Import(badFrom).Error);

            // Non-spaced over-limit strings must not be shrunk by LongSecret heuristic and must fail Export validation.
            Assert.Equal(ReportShareError.Invalid, ReportShareFile.Export(SampleLocalReport(), new string('a', 81), "", Now).Error);
            Assert.Equal(ReportShareError.Invalid, ReportShareFile.Export(SampleLocalReport(), "Lead", new string('x', 501), Now).Error);
            var badNote = Package();
            badNote["shared_note"] = new string('x', 501);
            Assert.Equal(ReportShareError.Invalid, Import(badNote).Error);

            // Non-empty links[] with invalid doc ref or >300 links are rejected (RC-SEC-03).
            var badLinkRef = Package();
            badLinkRef["report"]["links"] = new JArray { new JObject { ["label"] = "L", ["doc"] = "d99" } };
            Assert.Equal(ReportShareError.Invalid, Import(badLinkRef).Error);
            var tooManyLinks = Package();
            var linkArr = new JArray();
            for (var i = 0; i < 301; i++) linkArr.Add(new JObject { ["label"] = "L" + i, ["doc"] = "d1" });
            tooManyLinks["report"]["links"] = linkArr;
            Assert.Equal(ReportShareError.Invalid, Import(tooManyLinks).Error);

            var tooManyDocs = Package();
            var docs = (JArray)tooManyDocs["report"]["documents"];
            for (var i = 3; i <= 33; i++) docs.Add(new JObject { ["ref"] = "d" + i, ["title"] = "D" + i });
            Assert.Equal(ReportShareError.Invalid, Import(tooManyDocs).Error);

            var hugeBody = Package();
            hugeBody["report"]["body"] = new string('b', ReportLimits.BodyBytes + 1);
            Assert.Equal(ReportShareError.Invalid, Import(hugeBody).Error);

            Assert.Equal(ReportShareError.InvalidFormat, ReportShareFile.Parse(Encoding.UTF8.GetBytes("{bad"), Now).Error);
            Assert.Equal(ReportShareError.InvalidFormat, ReportShareFile.Parse(new byte[] { 0xFF, 0xFE }, Now).Error);
            var withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(new UTF8Encoding(false).GetBytes(Package().ToString(Formatting.None))).ToArray();
            Assert.Equal(ReportShareError.None, ReportShareFile.Parse(withBom, Now).Error);

            var missingId = SampleLocalReport();
            missingId.ReportId = null;
            Assert.Equal(ReportShareError.Invalid, ReportShareFile.Export(missingId, "", "", Now).Error);
        }

        // RC-SHR-03, RC-SHR-04: re-exporting an imported report preserves SourceReportId so forwarding deduplicates.
        [Fact]
        public void Reexporting_imported_report_preserves_source_report_id_and_deduplicates()
        {
            var store = new ImportedReportStore(_dir);
            var original = SampleLocalReport();
            var exported = ReportShareFile.Export(original, "Lead A", "First note", Now);
            var saved = store.SaveImported(ReportShareFile.Parse(exported.Bytes, Now).Report);
            Assert.NotEqual(original.ReportId, saved.ReportId);

            var stored = Assert.Single(store.ListWithNames()).Report;
            var forwarded = ReportShareFile.Export(stored, "Reviewer B", "Forwarded note", Now.AddMinutes(5));
            Assert.Equal(ReportShareError.None, forwarded.Error);
            var forwardedRoot = ParseRaw(Encoding.UTF8.GetString(forwarded.Bytes));
            Assert.Equal(original.ReportId, forwardedRoot["report"].Value<string>("report_id"));

            var reimported = store.SaveImported(ReportShareFile.Parse(forwarded.Bytes, Now.AddMinutes(6)).Report);
            Assert.True(reimported.Replaced);
            Assert.Equal(saved.ReportId, reimported.ReportId);
            Assert.Equal("Forwarded note", Assert.Single(store.ListWithNames()).Report.Share.SharedNote);
        }

        // RC-SHR-04, RC-PRF-01: imported store caches unchanged files, replaces duplicates, prunes at 200 and deletes cleanly.
        [Fact]
        public void Imported_store_caches_replaces_prunes_at_200_and_deletes()
        {
            var store = new ImportedReportStore(_dir);
            var first = store.SaveImported(Import(Package(note: "first")).Report);
            Assert.False(first.Replaced);
            Assert.NotNull(store.FindPath(first.ReportId));

            var loaded1 = store.ListWithNames();
            var parsesAfterFirst = store.ParsedFileCount;
            var loaded2 = store.ListWithNames();
            Assert.Single(loaded1);
            Assert.Single(loaded2);
            Assert.Equal(parsesAfterFirst, store.ParsedFileCount);

            var again = store.SaveImported(Import(Package(note: "second")).Report);
            Assert.True(again.Replaced);
            Assert.Equal(first.ReportId, again.ReportId);
            Assert.Equal("second", Assert.Single(store.ListWithNames()).Report.Share.SharedNote);

            store.Delete(" " + first.ReportId + " ");
            Assert.Single(store.ListWithNames());
            store.Delete(first.ReportId);
            Assert.Empty(store.ListWithNames());
            Assert.Null(store.FindPath(first.ReportId));

            var oldReader = LogRetentionPolicy.ReadValue;
            LogRetentionPolicy.ReadValue = () => null;
            try
            {
                Directory.CreateDirectory(store.ImportedDirectory);
                for (var i = 0; i < 200; i++)
                {
                    var rep = Import(Package()).Report;
                    rep.ReportId = Guid.NewGuid().ToString("N");
                    rep.Share.SourceReportId = Guid.NewGuid().ToString("N");
                    var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i)
                        .ToString("yyyyMMdd'T'HHmmssfff'Z'");
                    File.WriteAllText(Path.Combine(store.ImportedDirectory, stamp + "-" + rep.ReportId + ".json"),
                        new JObject
                        {
                            ["schema_version"] = 1, ["report_id"] = rep.ReportId, ["task_id"] = rep.TaskId,
                            ["outcome"] = rep.Outcome, ["summary"] = rep.Summary, ["created_utc"] = rep.CreatedUtc,
                            ["share"] = new JObject
                            {
                                ["source_product"] = "ipt-mcp", ["source_report_id"] = rep.Share.SourceReportId,
                                ["imported_utc"] = rep.Share.ImportedUtc
                            }
                        }.ToString(Formatting.None));
                }
                var oldest = Directory.GetFiles(store.ImportedDirectory).OrderBy(Path.GetFileName, StringComparer.Ordinal).First();
                var saved = store.SaveImported(Import(Package()).Report);
                Assert.Equal(200, Directory.GetFiles(store.ImportedDirectory, "*.json").Length);
                Assert.False(File.Exists(oldest));
                Assert.NotNull(store.FindPath(saved.ReportId));

                // KeepAll = true skips imported pruning.
                LogRetentionPolicy.ReadValue = () => "1";
                var extraPkg = Package();
                extraPkg["report"]["report_id"] = Guid.NewGuid().ToString("N");
                store.SaveImported(Import(extraPkg).Report);
                Assert.Equal(201, Directory.GetFiles(store.ImportedDirectory, "*.json").Length);
            }
            finally { LogRetentionPolicy.ReadValue = oldReader; }
        }

        // RC-PRF-01, RC-SEC-02: ImportedReportStore skips locked files without negative-caching, rejects deep files, and cleans multi-file duplicates.
        [Fact]
        public void Imported_store_handles_transient_lock_depth_and_multi_duplicate_cleanup()
        {
            var store = new ImportedReportStore(_dir);
            Directory.CreateDirectory(store.ImportedDirectory);

            var pkg = Package(note: "v1");
            var first = store.SaveImported(Import(pkg).Report);
            var dupPath = Path.Combine(store.ImportedDirectory, "20250101T000000000Z-" + first.ReportId + ".json");
            File.Copy(store.FindPath(first.ReportId), dupPath);
            Assert.Equal(2, Directory.GetFiles(store.ImportedDirectory, "*.json").Length);
            var second = store.SaveImported(Import(Package(note: "v2")).Report);
            Assert.True(second.Replaced);
            Assert.Equal(first.ReportId, second.ReportId);
            Assert.Single(Directory.GetFiles(store.ImportedDirectory, "*.json"));

            var savedPath = store.FindPath(second.ReportId);
            var freshStore = new ImportedReportStore(_dir);
            using (new FileStream(savedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Empty(freshStore.ListWithNames());
            }
            Assert.Single(freshStore.ListWithNames());

            JToken deep = new JObject();
            for (var i = 0; i < 40; i++) deep = new JObject { ["n"] = deep };
            File.WriteAllText(Path.Combine(store.ImportedDirectory, "20261215T230000000Z-" + Guid.NewGuid().ToString("N") + ".json"),
                deep.ToString(Formatting.None));
            Assert.Single(freshStore.ListWithNames());
        }

        // RC-SEC-05, RC-SHR-04: server ReportStore (inventor_get_report_history) never lists, returns or prunes imported reports.
        [Fact]
        public void Server_report_store_never_sees_or_prunes_imported_reports()
        {
            var imported = new ImportedReportStore(_dir);
            var saved = imported.SaveImported(Import(Package()).Report);
            var importedPath = imported.FindPath(saved.ReportId);

            var serverStore = new ReportStore(_dir);
            serverStore.Save(new JObject { ["task_id"] = "local-task", ["outcome"] = "completed", ["summary"] = "Local" });
            var (items, total) = serverStore.List(0, 50);
            Assert.Equal(1, total);
            Assert.Single(items);
            Assert.Null(serverStore.Get(saved.ReportId));
            Assert.True(File.Exists(importedPath));
        }

        // RC-SHR-04: ReportFolderWatcher watches reports\imported\ too.
        [Fact]
        public void Folder_watcher_detects_new_files_in_imported_subdirectory()
        {
            Directory.CreateDirectory(_dir);
            using var changed = new ManualResetEventSlim();
            using var watcher = new ReportFolderWatcher(_dir);
            watcher.Changed += (_, __) => changed.Set();

            var store = new ImportedReportStore(_dir);
            store.SaveImported(Import(Package()).Report);

            Assert.True(changed.Wait(TimeSpan.FromSeconds(5)));
        }

        // RC-MAT-03: normalized filename matching applies only to imported reports for the Open document filter.
        [Theory]
        [InlineData("Bracket.ipt", @"C:\Projects\Bracket.ipt", "Bracket")]
        [InlineData("Frame.IAM", @"\\server\share\Frame.iam", "Frame")]
        [InlineData("Sheet1.idw", @"C:\", "Sheet1")]
        [InlineData("Part1", null, "Part1")]
        public void Match_name_normalizes_inventor_extensions_and_degenerate_paths(string title, string path, string expected)
        {
            Assert.Equal(expected, ReportMatchName.ForDocument(title, path));
        }

        [Fact]
        public void Only_imported_documents_match_by_normalized_name()
        {
            var active = new ActiveDocumentIdentity { Token = "Bracket.ipt", Path = @"D:\Other\Bracket.ipt", Title = "Bracket.ipt", MatchName = "Bracket" };
            Assert.True(ReportDocumentMatch.Matches(new ReportDocument { MatchName = "bracket.ipt" }, active));
            Assert.False(ReportDocumentMatch.Matches(new ReportDocument { Token = "Other.ipt", Path = @"C:\Old\Other.ipt", MatchName = "Bracket" }, active));
            Assert.False(ReportDocumentMatch.Matches(new ReportDocument { MatchName = "Frame" }, active));
        }

        // RC-UI-01: ToastConfigStore reportsShareFrom round-trips, clears blank and rejects invalid values.
        [Fact]
        public void Reports_share_from_setting_roundtrips_clears_and_rejects_invalid_values()
        {
            Directory.CreateDirectory(_dir);
            var cfgPath = Path.Combine(_dir, ToastConfigStore.FileName);
            Assert.Equal("", ToastConfigStore.LoadReportsShareFrom(cfgPath));
            Assert.True(ToastConfigStore.SaveReportsShareFrom(cfgPath, "  Nguyen Van A  "));
            Assert.Equal("Nguyen Van A", ToastConfigStore.LoadReportsShareFrom(cfgPath));

            Assert.False(ToastConfigStore.SaveReportsShareFrom(cfgPath, "line1\nline2"));
            Assert.False(ToastConfigStore.SaveReportsShareFrom(cfgPath, new string('a', 81)));
            Assert.Equal("Nguyen Van A", ToastConfigStore.LoadReportsShareFrom(cfgPath));

            Assert.True(ToastConfigStore.SaveReportsShareFrom(cfgPath, "   "));
            Assert.Equal("", ToastConfigStore.LoadReportsShareFrom(cfgPath));

            File.WriteAllText(cfgPath, "{\"reportsShareFrom\":\"bad\\nline\"}");
            Assert.Equal("", ToastConfigStore.LoadReportsShareFrom(cfgPath));
        }
    }
}
