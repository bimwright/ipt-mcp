using Bimwright.Ipt.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Tests;

/// <summary>Glass opacity and theme preferences (rvt-mcp #129 parity): validation, config keys and the Inventor theme.</summary>
public sealed class ToastAppearanceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ipt-toast-appearance-").FullName;
    private string ConfigPath => Path.Combine(_dir, ToastConfigStore.FileName);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData(null, 80)]
    [InlineData(0, 70)]
    [InlineData(69, 70)]
    [InlineData(71, 72)]   // rounds to the 2% step
    [InlineData(85, 86)]
    [InlineData(100, 100)]
    [InlineData(150, 100)]
    public void Opacity_is_clamped_to_70_100_and_snapped_to_two_percent(int? percent, int expected)
        => Assert.Equal(expected, PreferenceValues.ToastOpacityPercent(percent));

    [Theory]
    [InlineData("auto", "auto")]
    [InlineData(" Dark ", "dark")]
    [InlineData("LIGHT", "light")]
    [InlineData("system", "auto")]
    [InlineData(null, "auto")]
    public void Theme_accepts_auto_light_dark_and_defaults_to_auto(string? value, string expected)
        => Assert.Equal(expected, PreferenceValues.ToastTheme(value!));

    [Theory]
    [InlineData("auto", true, true)]
    [InlineData("auto", false, false)]
    [InlineData("dark", false, true)]
    [InlineData("light", true, false)]
    public void Auto_follows_the_inventor_theme_and_a_pinned_theme_wins(string theme, bool inventorDark, bool expected)
        => Assert.Equal(expected, PreferenceValues.ResolveToastDark(theme, inventorDark));

    [Theory]
    [InlineData("DarkTheme", true)]
    [InlineData("LightTheme", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Inventor_theme_name_maps_to_dark_glass(string? name, bool dark)
        => Assert.Equal(dark, InventorThemeName.IsDark(name));

    [Fact]
    public void Opacity_and_theme_round_trip_with_the_rvt_keys_and_keep_other_preferences()
    {
        File.WriteAllText(ConfigPath, "{\"enableToast\":false,\"other\":42}");
        Assert.Equal(PreferenceValues.DefaultToastOpacityPercent, ToastConfigStore.LoadOpacity(ConfigPath));
        Assert.Equal("auto", ToastConfigStore.LoadTheme(ConfigPath));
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
    [InlineData("broken json")]
    public void Unusable_values_use_the_defaults_without_clobbering_the_file(string text)
    {
        File.WriteAllText(ConfigPath, text);
        Assert.Equal(80, ToastConfigStore.LoadOpacity(ConfigPath));
        Assert.Equal("auto", ToastConfigStore.LoadTheme(ConfigPath));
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
