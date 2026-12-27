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
    [InlineData("es", "es")]
    [InlineData("en", "en")]
    [InlineData("de", "en")]
    [InlineData(null, "en")]
    public void Auto_follows_Windows_when_there_is_a_catalog_for_it(string? windows, string expected) =>
        Assert.Equal(expected, L.ResolveAuto(windows));

    [Fact]
    public void An_explicit_choice_wins_over_Windows()
    {
        Assert.Equal("en", L.Resolve("en"));
        Assert.Equal("es", L.Resolve("es"));
        Assert.Contains(L.Resolve("auto"), new[] { "en", "es" });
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
        File.WriteAllText(Config, "{ \"enableToast\": false, \"custom\": { \"a\": 1 }, \"language\": \"klingon\" }");
        Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
        foreach (var choice in new[] { "es", "en", "auto" })
        {
            Assert.True(ToastConfigStore.SaveLanguage(Config, choice));
            Assert.Equal(choice, ToastConfigStore.LoadLanguage(Config));
        }
        var json = JObject.Parse(File.ReadAllText(Config));
        Assert.False((bool)json["enableToast"]!);
        Assert.Equal(1, (int)json["custom"]!["a"]!);
        Assert.Equal("auto", (string?)json["language"]);
        File.WriteAllText(Config, "{ \"language\": 5 }");
        Assert.Equal("auto", ToastConfigStore.LoadLanguage(Config));
        File.WriteAllText(Config, "not json");
        Assert.False(ToastConfigStore.SaveLanguage(Config, "es"));
        Assert.Equal("not json", File.ReadAllText(Config));
    }

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "src")) && File.Exists(Path.Combine(d.FullName, "README.md"))) return d.FullName;
        throw new DirectoryNotFoundException("Could not locate the repo root.");
    }
}
