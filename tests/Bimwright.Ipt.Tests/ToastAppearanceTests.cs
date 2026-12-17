using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>Glass opacity and theme preferences (rvt-mcp parity): validation and config keys. Q11-Toast: Light or Dark only.</summary>
public sealed class ToastAppearanceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ipt-toast-appearance-").FullName;
    private string ConfigPath => Path.Combine(_dir, ToastConfigStore.FileName);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData(null, 80)]
    [InlineData(0, 50)]
    [InlineData(30, 50)]
    [InlineData(49, 50)]
    [InlineData(50, 50)]
    [InlineData(51, 52)]
    [InlineData(70, 70)]
    [InlineData(71, 72)]   // rounds to the 2% step
    [InlineData(85, 86)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void Opacity_is_clamped_to_50_100_and_snapped_to_two_percent(int? percent, int expected)
        => Assert.Equal(expected, PreferenceValues.ToastOpacityPercent(percent));

    // Q11-Toast: "auto" is gone; legacy "auto", empty and unknown values read as Light without an error.
    [Theory]
    [InlineData(" Dark ", "dark")]
    [InlineData("LIGHT", "light")]
    [InlineData("auto", "light")]
    [InlineData("AUTO", "light")]
    [InlineData("system", "light")]
    [InlineData("", "light")]
    [InlineData(null, "light")]
    public void Theme_accepts_light_and_dark_and_reads_anything_else_as_light(string? value, string expected)
        => Assert.Equal(expected, PreferenceValues.ToastTheme(value!));

    [Theory]
    [InlineData("dark", true)]
    [InlineData(" DARK ", true)]
    [InlineData("light", false)]
    [InlineData("auto", false)]
    [InlineData("neon", false)]
    [InlineData(null, false)]
    public void Only_the_dark_preference_resolves_to_dark_glass(string? theme, bool expected)
        => Assert.Equal(expected, PreferenceValues.ResolveToastDark(theme!));

    [Fact]
    public void Opacity_and_theme_round_trip_with_the_rvt_keys_and_keep_other_preferences()
    {
        File.WriteAllText(ConfigPath, "{\"enableToast\":false,\"other\":42}");
        Assert.Equal(PreferenceValues.DefaultToastOpacityPercent, ToastConfigStore.LoadOpacity(ConfigPath));
        Assert.Equal("light", ToastConfigStore.LoadTheme(ConfigPath));
        Assert.True(ToastConfigStore.SaveOpacity(ConfigPath, 91));
        Assert.True(ToastConfigStore.SaveTheme(ConfigPath, "Dark"));
        Assert.Equal(92, ToastConfigStore.LoadOpacity(ConfigPath));
        Assert.Equal("dark", ToastConfigStore.LoadTheme(ConfigPath));
        var json = JObject.Parse(File.ReadAllText(ConfigPath));
        Assert.Equal(92, (int)json["toastOpacity"]!);
        Assert.Equal("dark", (string?)json["toastTheme"]);
        Assert.Equal(42, (int)json["other"]!);
        Assert.False((bool)json["enableToast"]!);
    }

    [Theory]
    [InlineData("{\"toastOpacity\":\"90\",\"toastTheme\":7}")]
    [InlineData("{\"toastOpacity\":12.5,\"toastTheme\":\"neon\"}")]
    [InlineData("{\"toastTheme\":\"auto\"}")]   // a legacy saved "auto" (Q11-Toast)
    [InlineData("broken json")]
    public void Unusable_values_use_the_defaults_without_clobbering_the_file(string text)
    {
        File.WriteAllText(ConfigPath, text);
        Assert.Equal(80, ToastConfigStore.LoadOpacity(ConfigPath));
        Assert.Equal("light", ToastConfigStore.LoadTheme(ConfigPath));
        if (text == "broken json")
        {
            Assert.False(ToastConfigStore.SaveTheme(ConfigPath, "dark"));
            Assert.Equal(text, File.ReadAllText(ConfigPath));
        }
    }

    [Fact]
    public void Drag_is_on_unless_the_file_turns_it_off()
    {
        Assert.True(ToastConfigStore.LoadPosition(ConfigPath).DragEnabled);   // no file
        File.WriteAllText(ConfigPath, "{\"toastDragEnabled\":false}");
        Assert.False(ToastConfigStore.LoadPosition(ConfigPath).DragEnabled);
        Assert.True(new ToastPositionOptions().DragEnabled);
    }
}
