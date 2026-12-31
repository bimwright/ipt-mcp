using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Presentation.History;
using Bimwright.Ipt.Shared.Presentation.Status;
using Bimwright.Ipt.Shared.Reports.Presentation;
using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>The language is process-wide: tests that change it never run beside other tests.</summary>
[CollectionDefinition("UI language", DisableParallelization = true)]
public sealed class UiLanguageCollection;

internal static class TestLanguage
{
    /// <summary>Tests assert English text, so they must not follow the Windows language of the machine.</summary>
    [ModuleInitializer]
    internal static void PinEnglish() => L.SetPreference(L.English);
}

[Collection("UI language")]
public sealed class LocalizationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ipt-language-" + Guid.NewGuid().ToString("N"));
    private string Config => Path.Combine(_dir, ToastConfigStore.FileName);

    public LocalizationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        L.SetHostLanguage(null);
        L.RegionalFormat = L.WindowsRegionalFormat;
        L.SetPreference(L.English);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static string[] Placeholders(string text) =>
        Regex.Matches(text, @"\{[A-Za-z]+(:n)?\}").Select(m => m.Value).OrderBy(v => v, StringComparer.Ordinal).ToArray();

    /// <summary>Every language but English; a new catalog is checked without touching these tests.</summary>
    public static IEnumerable<object[]> Translations =>
        L.Languages.Where(language => language.Code != L.English).Select(language => new object[] { language.Code });

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_translation_has_the_English_keys_and_no_other(string language)
    {
        Assert.Empty(L.Table(L.English).Keys.Except(L.Table(language).Keys));
        Assert.Empty(L.Table(language).Keys.Except(L.Table(L.English).Keys));
        Assert.DoesNotContain(L.Table(language), pair => string.IsNullOrWhiteSpace(pair.Value));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_translation_has_the_English_placeholders(string language)
    {
        foreach (var pair in L.Table(L.English))
            Assert.True(Placeholders(pair.Value).SequenceEqual(Placeholders(L.Table(language)[pair.Key])), pair.Key);
    }

    [Fact]
    public void Every_literal_key_used_by_the_code_is_in_the_catalog()
    {
        var root = RepoRoot();
        var missing = Directory.EnumerateFiles(Path.Combine(root, "src", "shared"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), @"\bL\.(?:T|Count)\(""([a-z][A-Za-z_.]+)""[,)]").Select(m => m.Groups[1].Value))
            .Where(key => !L.Table(L.English).ContainsKey(key)).Distinct().ToList();
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("AUTO", "auto")]
    [InlineData("fr", "auto")]
    [InlineData("es-CO", "auto")]
    [InlineData(" ES ", "es")]
    [InlineData("en", "en")]
    public void Unknown_preferences_read_as_auto(string? value, string expected) =>
        Assert.Equal(expected, L.NormalizePreference(value));

    [Theory]
    [InlineData("es-ES", "es")]
    [InlineData("es", "es")]
    [InlineData("en-US", "en")]
    [InlineData("de-DE", "en")]
    [InlineData("", "en")]
    [InlineData(null, "en")]
    public void Auto_follows_Inventor_when_there_is_a_catalog_for_it(string? inventor, string expected)
    {
        L.SetHostLanguage(inventor);
        L.SetPreference("auto");
        Assert.Equal(expected, L.Language);
        Assert.Equal("auto", L.Preference);
    }

    [Fact]
    public void An_explicit_choice_wins_over_Inventor()
    {
        L.SetHostLanguage("es-ES");
        Assert.Equal("en", L.Resolve("en"));
        L.SetHostLanguage("en-US");
        Assert.Equal("es", L.Resolve("es"));
    }

    [Fact]
    public void Changing_the_language_raises_Changed_once_and_survives_a_failing_subscriber()
    {
        var raised = 0;
        EventHandler broken = (_, _) => throw new InvalidOperationException("closing window");
        EventHandler counting = (_, _) => raised++;
        L.Changed += broken;
        L.Changed += counting;
        try
        {
            var version = L.Version;
            L.SetPreference("es");
            L.SetPreference("es");
            Assert.Equal(1, raised);
            Assert.Equal(version + 1, L.Version);
            Assert.Equal("Estado", L.T("ribbon.settings.text"));
            Assert.Equal("Status", L.TIn("en", "ribbon.settings.text"));   // the ribbon keeps its start language
        }
        finally { L.Changed -= broken; L.Changed -= counting; }
    }

    [Fact]
    public void Missing_keys_never_throw()
    {
        L.SetPreference("es");
        Assert.Equal("no.such.key", L.T("no.such.key", ("a", 1)));
        Assert.Equal("", L.T(null));
        Assert.Equal("raw", L.TOr("no.such.key", "raw"));
        // A key without a Spanish text falls back to English.
        var spanish = (Dictionary<string, string>)L.Table("es");
        var kept = spanish["status.privacy"];
        try
        {
            spanish.Remove("status.privacy");
            Assert.Equal("Privacy", L.T("status.privacy"));
        }
        finally { spanish["status.privacy"] = kept; }
    }

    [Fact]
    public void A_value_with_braces_is_not_read_as_a_placeholder() =>
        Assert.Equal("Reused note {name}", L.T("toast.note.reused", ("name", "{name}")));

    [Fact]
    public async Task Reading_while_another_thread_switches_never_mixes_languages()
    {
        using var stop = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
                Assert.Contains(L.T("reports.list.count", ("count", 2)), new[] { "Reports: 2", "Informes: 2" });
        })).ToArray();
        for (var i = 0; i < 2000; i++) L.SetPreference(i % 2 == 0 ? "es" : "en");
        stop.Cancel();
        await Task.WhenAll(readers);
    }

    [Fact]
    public void Language_round_trips_in_the_config_and_keeps_other_keys()
    {
        Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
        File.WriteAllText(Config, "{ \"enableToast\": false, \"custom\": { \"a\": 1 }, \"uiLanguage\": \"klingon\" }");
        Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
        foreach (var choice in new[] { "es", "en", "auto" })
        {
            Assert.True(ToastConfigStore.SaveLanguage(Config, choice));
            Assert.Equal(choice, ToastConfigStore.LoadLanguage(Config));
        }
        var json = JObject.Parse(File.ReadAllText(Config));
        Assert.False((bool)json["enableToast"]!);
        Assert.Equal(1, (int)json["custom"]!["a"]!);
        Assert.Equal("auto", (string?)json["uiLanguage"]);
        File.WriteAllText(Config, "{ \"uiLanguage\": 5 }");
        Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
        File.WriteAllText(Config, "not json");
        Assert.False(ToastConfigStore.SaveLanguage(Config, "es"));
        Assert.Equal("not json", File.ReadAllText(Config));
    }

    private static ToastModel Toast(string command, JObject data, bool ok = true, bool readOnly = true) =>
        ToastContentBuilder.Build(new ToastEvent(command, ok, data, ok ? null : "API_ERROR", ok ? null : "Sketch1 was not found.", 5, readOnly));

    [Fact]
    public void Toast_copy_is_Spanish_but_tool_names_codes_and_agent_text_stay()
    {
        L.SetPreference("es");
        Assert.Equal("3 cuerpos", Toast("list_bodies", new JObject { ["bodies"] = new JArray(1, 2, 3) }).Summary);
        Assert.Equal("Se abrió Brida.ipt", Toast("open_document", new JObject { ["title"] = "Brida.ipt" }).Summary);
        var failed = Toast("extrude", new JObject(), ok: false, readOnly: false);
        Assert.Equal("MCP · Fallo", failed.Category);
        Assert.Equal("Extrude", failed.Title);
        Assert.Equal("Sketch1 was not found.", failed.Summary);
        Assert.Equal("API_ERROR", failed.Detail);
        var task = Toast("report_task_result", new JObject { ["task_id"] = "t1", ["outcome"] = "completed", ["summary"] = "Done by agent" });
        Assert.Equal("Tarea completada", task.Title);
        Assert.Equal("completed", task.Outcome);                 // the stored value is not translated
        Assert.Equal("Done by agent", task.Summary);
    }

    [Fact]
    public void Status_text_is_Spanish()
    {
        L.SetPreference("es");
        var s = new StatusSnapshot("inventor-2023-1", false, null, "pipe", "p", 0, true, false, @"C:\x\iptmcp.config.json", "es",
            true, false, false, false, "light", 80, new ToastPositionOptions(), 20);
        Assert.Equal("Servicio detenido", StatusText.State(s));
        Assert.Equal("Ninguna desde que se inició Inventor", StatusText.LastCall(s, DateTime.Now));
        Assert.Equal("canalización con nombre", StatusText.TransportKind(s));
        Assert.Equal(("Activado", "Desactivado"), (StatusText.OnOff(true), StatusText.OnOff(false)));
    }

    [Fact]
    public void Dates_and_numbers_follow_the_language()
    {
        var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Local);
        string Utc(DateTime local) => local.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        var old = new DateTime(2026, 3, 9, 8, 5, 0, DateTimeKind.Local);
        var historical = new McpCallEntry { IsHistorical = true, Timestamp = old };

        Assert.Equal("2026-03-09 08:05", ReportPresentationText.Time(Utc(old), now));
        Assert.Equal("03-09 08:05", historical.TimeLabel);
        Assert.Equal("1.5 KB", ActivityRunSummary.FormatBytes(1536));

        L.RegionalFormat = () => CultureInfo.GetCultureInfo("es-MX");
        L.SetPreference("es");
        Assert.Equal("09/03/2026 08:05", ReportPresentationText.Time(Utc(old), now));
        Assert.Equal("Ayer 08:05", ReportPresentationText.Time(Utc(now.Date.AddDays(-1).AddHours(8).AddMinutes(5)), now));
        Assert.Equal("09/03 08:05", historical.TimeLabel);
        Assert.Equal((1.5).ToString("0.0", L.Culture) + " KB", ActivityRunSummary.FormatBytes(1536));
        Assert.Equal("es", L.Culture.TwoLetterISOLanguageName);
    }

    [Theory]
    [InlineData("es-PA", "03/09")]   // month first
    [InlineData("es-PR", "03/09")]
    [InlineData("es-MX", "09/03")]
    [InlineData("es-ES", "09/03")]
    [InlineData("en-US", "09/03")]   // not a Spanish format: the catalog's own culture
    public void One_date_reads_the_same_everywhere_in_Spanish(string region, string monthDay)
    {
        L.RegionalFormat = () => new CultureInfo(region, false);
        L.SetPreference("es");
        var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Local);
        var old = new DateTime(2026, 3, 9, 8, 5, 0, DateTimeKind.Local);
        var row = ReportPresentationText.Time(old.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture), now);
        var date = row.Substring(0, row.Length - " 08:05".Length);
        Assert.StartsWith(date + " ", ReportCalendar.Header(old.Date, 2, now));
        Assert.Equal(old.Date, DateTime.Parse(date, L.Culture));

        Assert.Equal(monthDay + " 08:05", new McpCallEntry { IsHistorical = true, Timestamp = old }.TimeLabel);
        Assert.StartsWith(monthDay + " 08:05 ", ActivityHistoryGrouping.FormatTimeRange(old, old.AddMinutes(1), true));
    }

    [Fact]
    public void Ribbon_captions_come_from_the_catalog_in_the_start_language()
    {
        var ribbon = File.ReadAllText(Path.Combine(RepoRoot(), "src", "shared", "Plugin", "BimwrightRibbon.cs"));
        Assert.Contains("private readonly string _language = L.Language;", ribbon);
        Assert.DoesNotContain("L.T(", ribbon);                   // a live read would mix two languages in one panel
        foreach (var button in new[] { "toasts", "brand", "status", "reports", "history" })
        {
            Assert.Contains($"Text(\"ribbon.{button}.description\")", ribbon);
            Assert.Contains($"Text(\"ribbon.{button}.tooltip\")", ribbon);
        }
        var addIn = File.ReadAllText(Path.Combine(RepoRoot(), "src", "shared", "Plugin", "InventorAddInServerBase.cs"));
        var load = addIn.IndexOf("L.SetPreference(ToastConfigStore.LoadLanguage(_configPath))", StringComparison.Ordinal);
        Assert.True(load > 0 && load < addIn.IndexOf("_toasts = new ToastNotifier(", StringComparison.Ordinal)
            && load < addIn.IndexOf("StartToastUi();", StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src")) && File.Exists(Path.Combine(d.FullName, "README.md"))) return d.FullName;
        throw new DirectoryNotFoundException("Could not locate the repo root.");
    }
}
