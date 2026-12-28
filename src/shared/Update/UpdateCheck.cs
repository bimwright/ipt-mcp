using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Update;

/// <summary>Last update check, kept in %LOCALAPPDATA%\Bimwright\ipt-mcp\update-check.json (rvt-mcp parity).</summary>
public sealed class UpdateCheckState
{
    [JsonProperty("lastCheckedUtc")] public DateTime? LastCheckedUtc { get; set; }
    [JsonProperty("latestTag")] public string? LatestTag { get; set; }
    [JsonProperty("latestUrl")] public string? LatestUrl { get; set; }
    [JsonProperty("skippedVersion")] public string? SkippedVersion { get; set; }

    public static UpdateCheckState Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonConvert.DeserializeObject<UpdateCheckState>(File.ReadAllText(path, Encoding.UTF8)) ?? new UpdateCheckState()
                : new UpdateCheckState();
        }
        catch { return new UpdateCheckState(); }
    }

    public void Save(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
        catch { }
    }
}

/// <summary>A newer stable release than the running add-in.</summary>
public sealed class UpdateInfo
{
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public string ReleaseUrl { get; set; } = "";
    public bool IsSkipped { get; set; }
}

/// <summary>
/// Background check against GitHub's latest release, at most one request per 24 h (counted even when it fails),
/// or 4 h when triggered interactively from History; every failure is silent.
/// Only stable vX.Y.Z tags count, so a prerelease or draft never prompts.
/// </summary>
public static class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/bimwright/ipt-mcp/releases/latest";
    public const string ReleasesLatestUrl = "https://github.com/bimwright/ipt-mcp/releases/latest";
    public const string DisableEnvVar = "BIMWRIGHT_DISABLE_UPDATE_CHECK";
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan InteractiveCheckInterval = TimeSpan.FromHours(4);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    public static bool IsDisabled(Func<string, string?> env)
    {
        return TryParseBool(env(DisableEnvVar), out var disabled) && disabled;
    }

    /// <summary>
    /// True when update checks are disabled via <see cref="DisableEnvVar"/> or
    /// <c>disableUpdateCheck</c> in <paramref name="configPath"/> (env overrides JSON;
    /// corrupt JSON or non-boolean value fails closed to disabled).
    /// </summary>
    public static bool IsDisabled(string? configPath, Func<string, string?>? env = null)
    {
        var lookup = env ?? Environment.GetEnvironmentVariable;
        if (TryParseBool(lookup(DisableEnvVar), out var envDisabled))
            return envDisabled;
        return ReadDisableUpdateCheckFromConfig(configPath) ?? false;
    }

    internal static bool? ReadDisableUpdateCheckFromConfig(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            return null;
        try
        {
            var text = File.ReadAllText(configPath);
            if (string.IsNullOrWhiteSpace(text))
                return null;
            var root = JToken.Parse(text) as JObject;
            if (root == null)
                return true;
            var value = root["disableUpdateCheck"];
            if (value == null || value.Type == JTokenType.Null)
                return null;
            if (value.Type == JTokenType.Boolean)
                return value.Value<bool>();
            return true;
        }
        catch
        {
            return true;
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

    /// <summary>Stable X.Y.Z (optional leading v); prereleases and build suffixes other than +meta are rejected.</summary>
    public static Version? Stable(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text!.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s.Substring(0, plus);
        if (s.IndexOf('-') >= 0) return null;
        var parts = s.Split('.');
        if (parts.Length != 3) return null;
        foreach (var p in parts)
        {
            if (p.Length == 0) return null;
            foreach (var c in p) if (c < '0' || c > '9') return null;
        }
        return Version.TryParse(s, out var v) ? v : null;
    }

    /// <summary>Clean version of an assembly's InformationalVersion ("0.2.1+sha" → "0.2.1").</summary>
    public static string VersionOf(System.Reflection.Assembly assembly)
    {
        try
        {
            var info = (System.Reflection.AssemblyInformationalVersionAttribute?)Attribute.GetCustomAttribute(
                assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute));
            return (info?.InformationalVersion ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0").Split('+')[0];
        }
        catch { return "0.0.0"; }
    }

    /// <summary>(tag, release page) of a published stable release; null otherwise.</summary>
    public static Tuple<string, string>? ParseLatestRelease(string json)
    {
        try
        {
            var o = JObject.Parse(json);
            if (o.Value<bool?>("prerelease") == true || o.Value<bool?>("draft") == true) return null;
            var tag = o.Value<string>("tag_name");
            if (Stable(tag) == null) return null;
            var url = o.Value<string>("html_url");
            if (string.IsNullOrWhiteSpace(url) || !url!.StartsWith("https://github.com/bimwright/ipt-mcp/", StringComparison.Ordinal))
                url = ReleasesLatestUrl;
            return Tuple.Create(tag!, url!);
        }
        catch { return null; }
    }

    /// <summary>The notice from the saved state (no network); null when up to date, a dev or unknown build, or unknown.</summary>
    public static UpdateInfo? FromState(string currentVersion, UpdateCheckState? state)
    {
        var current = Stable(currentVersion);
        var latest = Stable(state?.LatestTag);
        if (current == null || latest == null || latest <= current) return null;
        return new UpdateInfo
        {
            CurrentVersion = "v" + current.ToString(3),
            LatestVersion = "v" + latest.ToString(3),
            ReleaseUrl = string.IsNullOrWhiteSpace(state!.LatestUrl) ? ReleasesLatestUrl : state.LatestUrl!,
            IsSkipped = Stable(state.SkippedVersion) is { } skipped && skipped == latest,
        };
    }

    /// <summary>Refreshes the saved state when it is due and returns the notice. Never throws.</summary>
    public static async Task<UpdateInfo?> CheckAsync(string currentVersion, string statePath,
        Func<CancellationToken, Task<string?>>? fetch = null, DateTime? nowUtc = null, TimeSpan? checkInterval = null)
    {
        try
        {
            var now = nowUtc ?? DateTime.UtcNow;
            var interval = checkInterval ?? CheckInterval;
            var state = UpdateCheckState.Load(statePath);
            var due = state.LastCheckedUtc == null
                || now - state.LastCheckedUtc.Value >= interval
                || state.LastCheckedUtc.Value > now.AddMinutes(5);   // clock moved backwards
            if (due)
            {
                state.LastCheckedUtc = now;
                state.Save(statePath);
                string? json;
                using (var cts = new CancellationTokenSource(RequestTimeout))
                {
                    try { json = await (fetch ?? FetchLatestAsync)(cts.Token).ConfigureAwait(false); }
                    catch { json = null; }
                }
                if (json != null && ParseLatestRelease(json) is { } parsed)
                {
                    state.LatestTag = parsed.Item1;
                    state.LatestUrl = parsed.Item2;
                    state.Save(statePath);
                }
            }
            return FromState(currentVersion, state);
        }
        catch { return null; }
    }

    public static void SkipVersion(string latestVersion, string statePath)
    {
        var state = UpdateCheckState.Load(statePath);
        state.SkippedVersion = latestVersion;
        state.Save(statePath);
    }

    private static async Task<string?> FetchLatestAsync(CancellationToken token)
    {
        using var http = new HttpClient { Timeout = RequestTimeout };
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        request.Headers.UserAgent.ParseAdd("ipt-mcp-update-check");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync().ConfigureAwait(false) : null;
    }
}

/// <summary>The prompt is English on purpose: it is pasted into an AI agent, which answers in the user's language.</summary>
public static class UpdateNoticeText
{
    public static string BuildAgentPrompt(UpdateInfo info)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Please help me update ipt-mcp (the Inventor MCP server and add-in by bimwright).");
        sb.AppendLine("Installed version: " + info.CurrentVersion);
        sb.AppendLine("Latest version: " + info.LatestVersion);
        sb.Append("Release page: " + info.ReleaseUrl);
        return sb.ToString();
    }
}
