using System;
using System.IO;
using Bimwright.Ipt.Shared.Localization;
using Bimwright.Ipt.Shared.Reports;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Views.Toast;

/// <summary>Effective toast setting plus where the value came from (the Status window says when the environment sets it).</summary>
public sealed record ToastSettings(bool EnableToast, string EnableSource, bool ShowBranding = false);

/// <summary>
/// Add-in-side toast config: <c>%LOCALAPPDATA%\Bimwright\ipt-mcp\iptmcp.config.json</c> (keys
/// <c>enableToast</c>, overridden by env <c>BIMWRIGHT_INVENTOR_ENABLE_TOAST</c>, and <c>showBranding</c>).
/// <c>toastIdleSeconds</c> accepts 10, 20, 30 or 60 seconds and defaults to 20. <c>toastOpacity</c> is the glass
/// opacity (50-100 %, step 2, default 80) and <c>toastTheme</c> is <c>light</c> (default) or <c>dark</c>, shared by
/// the toast and the Reports window (a legacy <c>auto</c> reads as <c>light</c>); both use the rvt-mcp keys.
/// <c>uiLanguage</c> is the UI language: <c>auto</c> (default, follows Inventor) or a language code such as <c>en</c> or <c>es</c>.
/// <c>reportsWindow</c> keeps the Reports window's mode, bounds and text size (dwg-mcp key and shape). Never throws: anything unreadable means defaults. Other keys are kept.
/// </summary>
public static class ToastConfigStore
{
    private static readonly object WriteGate = new();
    public const string FileName = "iptmcp.config.json";
    public const string EnableEnv = "BIMWRIGHT_INVENTOR_ENABLE_TOAST";
    public const int DefaultIdleSeconds = 20;
    public static readonly int[] IdleChoices = { 10, 20, 30, 60 };

    public static string DefaultPath(string descriptorDir) => Path.Combine(descriptorDir, FileName);

    public static ToastSettings Load(string path, Func<string, string?> getEnv)
    {
        var enable = true;
        var enableSource = "default";
        var showBranding = false;

        var json = TryRead(path, out _);
        if (json?["enableToast"] is JValue { Type: JTokenType.Boolean } e)
        {
            enable = (bool)e;
            enableSource = "config";
        }
        if (json?["showBranding"] is JValue { Type: JTokenType.Boolean } b)
            showBranding = (bool)b;

        if (TryParseBool(getEnv(EnableEnv), out var envEnable))
        {
            enable = envEnable;
            enableSource = "env " + EnableEnv;
        }

        return new ToastSettings(enable, enableSource, showBranding);
    }

    public static bool SaveEnableToast(string path, bool enable) => Save(path, "enableToast", enable);

    public static bool SaveShowBranding(string path, bool show) => Save(path, "showBranding", show);

    public static string? LoadToastSnoozedDate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var value = TryRead(path!, out _)?["toastSnoozedDate"];
        return value?.Type == JTokenType.String ? (string?)value : null;
    }

    public static bool SaveToastSnoozedDate(string? path, string? date)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return Update(path!, root =>
        {
            if (date == null) root.Remove("toastSnoozedDate");
            else root["toastSnoozedDate"] = date;
        });
    }

    public static int NormalizeIdleSeconds(int seconds)
        => Array.IndexOf(IdleChoices, seconds) >= 0 ? seconds : DefaultIdleSeconds;

    public static int LoadIdleSeconds(string path)
    {
        var value = TryRead(path, out _)?["toastIdleSeconds"];
        return value?.Type == JTokenType.Integer && int.TryParse(value.ToString(), out var seconds)
            ? NormalizeIdleSeconds(seconds) : DefaultIdleSeconds;
    }

    public static bool SaveIdleSeconds(string path, int seconds)
        => Update(path, root => root["toastIdleSeconds"] = NormalizeIdleSeconds(seconds));

    public static int LoadOpacity(string path)
    {
        var value = TryRead(path, out _)?["toastOpacity"];
        return value?.Type == JTokenType.Integer && int.TryParse(value.ToString(), out var percent)
            ? PreferenceValues.ToastOpacityPercent(percent) : PreferenceValues.DefaultToastOpacityPercent;
    }

    public static bool SaveOpacity(string path, int percent)
        => Update(path, root => root["toastOpacity"] = PreferenceValues.ToastOpacityPercent(percent));

    public static string LoadTheme(string path)
    {
        var value = TryRead(path, out _)?["toastTheme"];
        return PreferenceValues.ToastTheme(value?.Type == JTokenType.String ? (string?)value : null);
    }

    public static bool SaveTheme(string path, string theme)
        => Update(path, root => root["toastTheme"] = PreferenceValues.ToastTheme(theme));

    /// <summary>UI language preference: "auto" (default) or a language code; anything else reads as "auto".</summary>
    public static string LoadLanguage(string path)
    {
        var value = TryRead(path, out _)?["uiLanguage"];
        return L.NormalizePreference(value?.Type == JTokenType.String ? (string?)value : null);
    }

    public static bool SaveLanguage(string path, string preference)
        => Update(path, root => root["uiLanguage"] = L.NormalizePreference(preference));

    public static ToastPositionOptions LoadPosition(string path)
    {
        var root = TryRead(path, out _);
        var offset = root?["toastDragOffset"] as JObject;
        double? Number(JToken? value) => value?.Type is JTokenType.Integer or JTokenType.Float
            ? (double?)value : null;
        return new ToastPositionOptions(
            root?["toastHorizontalAlign"]?.Type == JTokenType.String && (string?)root["toastHorizontalAlign"] == "right",
            root?["toastVerticalAlign"]?.Type == JTokenType.String && (string?)root["toastVerticalAlign"] == "bottom",
            // Drag is on unless the file turns it off (rvt-mcp parity).
            !(root?["toastDragEnabled"] is JValue { Type: JTokenType.Boolean } drag) || (bool)drag,
            Number(offset?["x"]), Number(offset?["y"]));
    }

    public static bool SavePosition(string path, ToastPositionOptions options) => Update(path, root =>
    {
        root["toastHorizontalAlign"] = options.Right ? "right" : "left";
        root["toastVerticalAlign"] = options.Bottom ? "bottom" : "top";
        root["toastDragEnabled"] = options.DragEnabled;
        if (options.HasOffset)
            root["toastDragOffset"] = new JObject { ["x"] = options.OffsetX, ["y"] = options.OffsetY };
        else root.Remove("toastDragOffset");
    });

    /// <summary>
    /// reportsWindow, read leniently: a mode other than "compact" means wide, invalid bounds are dropped and a
    /// textScale that is not one of the steps means 100.
    /// </summary>
    public static ReportsWindowState LoadReportsWindow(string path)
    {
        var box = TryRead(path, out _)?["reportsWindow"] as JObject;
        var mode = box?["mode"];
        var scale = box?["textScale"];
        return new ReportsWindowState(
            mode?.Type == JTokenType.String && (string?)mode == "compact" ? ReportsWindowMode.Compact : ReportsWindowMode.Wide,
            ReadBounds(box?["wide"]), ReadBounds(box?["compact"]),
            scale?.Type == JTokenType.Integer && (long)scale >= int.MinValue && (long)scale <= int.MaxValue
                ? (int)(long)scale : ReportsTextScale.Default);
    }

    /// <summary>Writes only reportsWindow; every other key is kept.</summary>
    public static bool SaveReportsWindow(string path, ReportsWindowState? state)
    {
        state ??= new ReportsWindowState();
        static JObject Bounds(ReportsWindowBounds b) =>
            new() { ["left"] = b.Left, ["top"] = b.Top, ["width"] = b.Width, ["height"] = b.Height };
        return Update(path, root =>
        {
            var box = new JObject { ["mode"] = state.Mode == ReportsWindowMode.Compact ? "compact" : "wide" };
            if (state.Wide != null) box["wide"] = Bounds(state.Wide);
            if (state.Compact != null) box["compact"] = Bounds(state.Compact);
            box["textScale"] = state.TextScale;
            root["reportsWindow"] = box;
        });
    }

    /// <summary>The "From" name the Reports Share dialog last exported with; empty when unset or invalid (BW-REPORT-001 RC-UI-01).</summary>
    public static string LoadReportsShareFrom(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var value = TryRead(path!, out _)?["reportsShareFrom"];
        var text = value?.Type == JTokenType.String ? ((string?)value ?? "").Trim() : "";
        return text.Length > 0 && IsValidReportsShareFrom(text) ? text : "";
    }

    /// <summary>Writes only <c>reportsShareFrom</c>; blank removes the key; rejects multi-line or over-80-char values.</summary>
    public static bool SaveReportsShareFrom(string? path, string? name)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var trimmed = string.IsNullOrWhiteSpace(name) ? null : name!.Trim();
        if (trimmed != null && !IsValidReportsShareFrom(trimmed)) return false;
        return Update(path!, root =>
        {
            if (trimmed == null) root.Remove("reportsShareFrom");
            else root["reportsShareFrom"] = trimmed;
        });
    }

    private static bool IsValidReportsShareFrom(string trimmed)
    {
        if (trimmed.Length > 80) return false;
        for (var i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (char.IsControl(c) || c == '\u2028' || c == '\u2029'
                || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                return false;
        }
        return true;
    }

    private static ReportsWindowBounds? ReadBounds(JToken? token)
    {
        var box = token as JObject;
        double? Number(string key) => box?[key] is JValue { Type: JTokenType.Float or JTokenType.Integer } v ? (double)v : null;
        if (Number("left") is not { } left || Number("top") is not { } top
            || Number("width") is not { } width || Number("height") is not { } height) return null;
        var bounds = new ReportsWindowBounds(left, top, width, height);
        return bounds.IsValid ? bounds : null;
    }

    /// <summary>
    /// Writes one boolean key and keeps every other key. Returns false, leaving the file untouched,
    /// when the existing file has content that is not a JSON object, or when the write fails.
    /// </summary>
    private static bool Save(string path, string key, bool value)
        => Update(path, obj => obj[key] = value);

    /// <summary>Attempts at the final swap; a reader or another Inventor holding the file briefly is not a failure.</summary>
    internal const int SwapAttempts = 5;

    private static bool Update(string path, Action<JObject> update)
    {
        lock (WriteGate)
        {
            // Unique per write: every Inventor on this machine writes this file (Pause for today is shared).
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var existing = TryRead(path, out var hadContent);
                if (existing == null && hadContent)
                    return false;   // never clobber a file the user wrote but we cannot parse

                var obj = existing ?? new JObject();
                update(obj);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                var bytes = new System.Text.UTF8Encoding(false).GetBytes(obj.ToString(Formatting.Indented, Array.Empty<JsonConverter>()));
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                // Family file-swap pattern (server ReportStore / UserSkillStore): Replace/Move retried with a short
                // backoff on a transient share or access error, e.g. another thread or Inventor reading the file.
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(tmp, path, null);
                        else
                            File.Move(tmp, path);
                        return true;
                    }
                    catch (IOException) when (attempt < SwapAttempts) { System.Threading.Thread.Sleep(attempt * 10); }
                    catch (UnauthorizedAccessException) when (attempt < SwapAttempts) { System.Threading.Thread.Sleep(attempt * 10); }
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    /// <summary>
    /// The file as a JSON object, or null. <paramref name="hadContent"/> separates "missing or blank"
    /// (false) from "has text that is not a usable object, or exists but could not be read" (true).
    /// </summary>
    private static JObject? TryRead(string path, out bool hadContent)
    {
        hadContent = false;
        try
        {
            if (!File.Exists(path)) return null;
            string text;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    text = File.ReadAllText(path);
                    break;
                }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                catch (IOException) when (attempt < SwapAttempts) { System.Threading.Thread.Sleep(attempt * 10); }
                catch (UnauthorizedAccessException) when (attempt < SwapAttempts) { System.Threading.Thread.Sleep(attempt * 10); }
            }
            if (string.IsNullOrWhiteSpace(text)) return null;
            hadContent = true;
            return JToken.Parse(text) as JObject;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch
        {
            // File existed but could not be read or parsed; never let Update replace it with a blank object.
            hadContent = true;
            return null;
        }
    }

    private static bool TryParseBool(string? value, out bool result)
    {
        result = false;
        switch (value?.Trim().ToLowerInvariant())
        {
            case "1": case "true": case "yes": case "on":
                result = true;
                return true;
            case "0": case "false": case "no": case "off":
                return true;
            default:
                return false;
        }
    }
}
