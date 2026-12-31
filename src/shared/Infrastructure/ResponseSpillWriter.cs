using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Security;

namespace Bimwright.Ipt.Shared.Infrastructure;

/// <summary>
/// Writes oversized command output to local, agent-readable spill files under
/// <c>%LOCALAPPDATA%\Bimwright\ipt-mcp\spill\</c> (spec F3-b — the ipt-mcp cut of rvt-mcp's
/// spill machinery: text/JSON artifacts only, no sqlite/ndjson autoformat). Files expire
/// after 36 h by default. A cleanup deletes at most 50 expired files and never evicts
/// a fresh file because of a count limit. API-agnostic so the test suite
/// exercises it without Inventor.
/// </summary>
public sealed class ResponseSpillWriter
{
    /// <summary>Output above this many UTF-8 bytes is spilled (same as the 64 KiB warn tier).</summary>
    public const int SpillThresholdBytes = 64 * 1024;

    /// <summary>How much of the spilled payload stays inline in the response (raw UTF-8 bytes).</summary>
    public const int InlineKeepBytes = 8 * 1024;

    /// <summary>
    /// Maximum real 2-layer MCP wire bytes allowed for a single inline spill preview field
    /// (Newtonsoft JSON string inside System.Text.Json <c>CallToolResult.Content[0].Text</c>).
    /// At 16 KiB per field, even a dual-spilled <c>send_code</c> response carrying both
    /// <c>stdout</c> and <c>result_preview</c> stays around ~32 KiB, safely below
    /// <c>AgentOutputGuard</c>'s 64 KiB warning threshold.
    /// </summary>
    public const int PreviewMaxWireBytes = 16 * 1024;

    public const int MaxRetainedFiles = 50;
    public static readonly TimeSpan MaxFileAge = TimeSpan.FromHours(36);

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly Regex KnownSpillFileName = new Regex(
        @"^[A-Za-z0-9_-]+-\d{8}-\d{6}-[0-9a-f]{8}\.(?:txt|json)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly string _directory;
    private readonly TimeSpan _retention;

    public ResponseSpillWriter()
        : this(DefaultDirectory)
    {
    }

    public ResponseSpillWriter(string directory,int retentionHours=36)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Spill directory is required.", nameof(directory));
        _directory = Path.GetFullPath(directory);
        if (retentionHours <= 0) retentionHours = 36;
        _retention=TimeSpan.FromHours(retentionHours);
    }

    private static void AttachSpillContract(Newtonsoft.Json.Linq.JObject data, string format, string command)
    {
        data["spill_schema"] = new Newtonsoft.Json.Linq.JObject { ["version"] = 1, ["format"] = format };
        data["readback_required"] = true;
        data["size_warning"] = "Read the spill file for details; do not re-run this operation to recover output.";
        if (command == "send_code" || command == "run_baked_tool") data["mutation_applied"] = Newtonsoft.Json.Linq.JValue.CreateNull();
    }

    public static string DefaultDirectory => Path.Combine(
        Bimwright.Setup.RuntimeLayout.ForCurrentUser("ipt-mcp").DataRoot, "spill");

    /// <summary>True when the payload is large enough to spill.</summary>
    public static bool ShouldSpill(string? text)
        => text is not null && Encoding.UTF8.GetByteCount(text) > SpillThresholdBytes;

    /// <summary>
    /// First <paramref name="maxBytes"/> UTF-8 bytes of <paramref name="text"/> without
    /// splitting a multi-byte character at the cut.
    /// </summary>
    public static string Utf8Prefix(string text, int maxBytes)
    {
        if (text is null || maxBytes <= 0) return string.Empty;
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= maxBytes) return text;

        // A UTF-8 continuation byte is 10xxxxxx — walk back over it so the prefix
        // ends on a complete character.
        var cut = maxBytes;
        while (cut > 0 && (bytes[cut] & 0xC0) == 0x80) cut--;
        return Encoding.UTF8.GetString(bytes, 0, cut);
    }

    /// <summary>
    /// Exact UTF-8 byte contribution of <paramref name="value"/> when embedded as a JSON string
    /// inside a Newtonsoft <c>JObject</c> (<c>Formatting.None</c>, <c>StringEscapeHandling.Default</c>)
    /// and then serialized into <c>CallToolResult.Content[0].Text</c> by <c>System.Text.Json</c>
    /// with <c>JavaScriptEncoder.Default</c> (<c>McpJsonUtilities.DefaultOptions</c>).
    /// Excludes the surrounding quote pair so <c>McpWireBytes("") == 0</c> and counts are additive.
    /// </summary>
    public static int McpWireBytes(string? value)
    {
        if (string.IsNullOrEmpty(value)) return 0;
        long bytes = 0;
        for (var i = 0; i < value!.Length; i++)
        {
            var c = value[i];
            if (c < 0x80)
            {
                bytes += c switch
                {
                    '"' => 8,                                                // L1 \" -> L2 \\\u0022
                    '\\' => 4,                                               // L1 \\ -> L2 \\\\
                    '\b' or '\f' or '\n' or '\r' or '\t' => 3,               // L1 \n -> L2 \\n
                    < ' ' => 7,                                              // L1 \u00xx -> L2 \\u00xx
                    '&' or '\'' or '+' or '<' or '>' or '`' or '\x7F' => 6,  // L1 raw -> L2 \u00XX
                    _ => 1,
                };
            }
            else if (c == '\u0085' || c == '\u2028' || c == '\u2029')
            {
                bytes += 7; // L1 \uXXXX -> L2 \\uXXXX
            }
            else
            {
                bytes += 6; // L1 raw -> L2 \uXXXX (6 bytes per UTF-16 code unit; 12 per surrogate pair)
            }
        }
        return bytes > int.MaxValue ? int.MaxValue : (int)bytes;
    }

    /// <summary>
    /// Returns a UTF-8-safe prefix of <paramref name="value"/> bounded by both
    /// <paramref name="maxRawBytes"/> raw UTF-8 bytes and <paramref name="maxWireBytes"/> real
    /// 2-layer MCP wire bytes.
    /// </summary>
    public static string TakePreview(string? value, int maxRawBytes = InlineKeepBytes, int maxWireBytes = PreviewMaxWireBytes)
        => TakePreview(value, maxRawBytes, maxWireBytes, out _);

    /// <summary>
    /// Overload of <see cref="TakePreview(string?, int, int)"/> that also reports whether the
    /// returned prefix is shorter than <paramref name="value"/>.
    /// </summary>
    public static string TakePreview(string? value, int maxRawBytes, int maxWireBytes, out bool truncated)
    {
        if (string.IsNullOrEmpty(value))
        {
            truncated = false;
            return string.Empty;
        }
        if (maxRawBytes <= 0 || maxWireBytes <= 0)
        {
            truncated = true;
            return string.Empty;
        }

        var preview = Utf8Prefix(value!, maxRawBytes);
        if (McpWireBytes(preview) > maxWireBytes)
        {
            var maxBytes = Math.Min(maxRawBytes, Encoding.UTF8.GetByteCount(preview));
            while (maxBytes > 0 && McpWireBytes(preview) > maxWireBytes)
            {
                maxBytes = maxBytes * 3 / 4;
                preview = Utf8Prefix(preview, maxBytes);
            }
        }

        truncated = preview.Length < value!.Length;
        return preview;
    }

    /// <summary>
    /// Persist <paramref name="content"/> as <c>&lt;command&gt;-&lt;yyyyMMdd-HHmmss&gt;-&lt;id&gt;&lt;ext&gt;</c>
    /// in the spill directory, then enforce TTL + retention cap. Returns the full path.
    /// </summary>
    public string Write(string commandName, string extension, string content)
    {
        BoundedLogFile.RefuseLink(_directory);
        Directory.CreateDirectory(_directory);
        BoundedLogFile.RefuseLink(_directory);
        var safeName = SanitizeName(commandName);
        if (string.IsNullOrEmpty(safeName)) safeName = "spill";
        var safeExtension = NormalizeExtension(extension);
        var name = safeName + "-"
            + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + safeExtension;
        var path = Path.Combine(_directory, name);
        BoundedLogFile.RefuseLink(path);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, Utf8NoBom))
            writer.Write(content);
        Cleanup(DateTime.UtcNow);
        return path;
    }

    /// <summary>Deletes at most <see cref="MaxRetainedFiles"/> expired spill files, oldest first.
    /// Fresh files, linked paths, and non-spill files are never deleted.</summary>
    public int Cleanup(DateTime utcNow)
    {
        BoundedLogFile.RefuseLink(_directory);
        if (!Directory.Exists(_directory)) return 0;
        var deleted = 0;
        var dir = new DirectoryInfo(_directory);
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Log maintenance refuses linked directories.");

        foreach (var f in dir.GetFiles()
            .Where(f => KnownSpillFileName.IsMatch(f.Name))
            .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0)
            .Where(f => utcNow - f.LastWriteTimeUtc > _retention)
            .OrderBy(f => f.LastWriteTimeUtc)
            .Take(MaxRetainedFiles))
        {
            try
            {
                BoundedLogFile.RefuseLink(f.FullName);
                f.Delete();
                deleted++;
            }
            catch { /* locked or linked file — skip */ }
        }

        return deleted;
    }

    private static string NormalizeExtension(string? extension)
    {
        if (string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase)) return ".txt";
        if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase)) return ".json";
        throw new ArgumentException("Spill extension must be .txt or .json.", nameof(extension));
    }

    /// <summary>
    /// Sets <c>data["stdout"]</c>; when the text is oversized it is written to a spill file and
    /// the field is replaced by an 8 KiB prefix plus <c>stdout_truncated</c>/<c>stdout_file</c>
    /// (spec F3-b). A failed spill keeps the full stdout inline — the size guard still applies.
    /// </summary>
    public static void AttachStdout(string commandName, Newtonsoft.Json.Linq.JObject data, string stdout,
        ResponseSpillWriter? writer = null)
    {
        data["stdout"] = stdout;
        if (!ShouldSpill(stdout)) return;
        try
        {
            var safeOutput = SecretMasker.Mask(stdout);
            var file = (writer ?? new ResponseSpillWriter()).Write(commandName, ".txt", safeOutput);
            data["stdout"] = TakePreview(safeOutput);
            data["stdout_truncated"] = true;
            data["stdout_file"] = file;
            AttachSpillContract(data, "text/plain", commandName);
        }
        catch { /* keep full stdout inline */ }
    }

    /// <summary>
    /// Same policy for <c>run_baked_tool</c>'s / <c>batch_execute</c>'s <c>results</c> array,
    /// spilled as .json. Sanitization happens HERE, before serialization — the dispatcher's
    /// error-field pass only runs after this method returns, so un-sanitized results would
    /// persist raw paths/secrets to the spill file and the inline preview (review fix):
    /// error/message fields get the dispatcher's sanitizer, and the serialized payload that
    /// reaches disk or <c>results_preview</c> additionally passes through the secret masker.
    /// </summary>
    public static void AttachResults(string commandName, Newtonsoft.Json.Linq.JObject data, Newtonsoft.Json.Linq.JArray results,
        ResponseSpillWriter? writer = null)
    {
        foreach (var item in results.OfType<Newtonsoft.Json.Linq.JObject>())
            ErrorSanitizer.SanitizeErrorFields(item);
        var serialized = SecretMasker.Mask(results.ToString(Newtonsoft.Json.Formatting.None));
        data["results"] = results;
        if (!ShouldSpill(serialized)) return;
        try
        {
            var file = (writer ?? new ResponseSpillWriter()).Write(commandName, ".json", serialized);
            data.Remove("results");
            data["results_truncated"] = true;
            data["results_file"] = file;
            data["results_count"] = results.Count;
            data["results_preview"] = TakePreview(serialized);
            AttachSpillContract(data, "application/json", commandName);
        }
        catch { /* keep full results inline */ }
    }

    /// <summary>
    /// Same policy for a script's single <c>result</c> value (send_code): above the threshold the
    /// JSON goes to a spill file and the response carries <c>result: null</c> plus
    /// <c>result_truncated</c>/<c>result_file</c>/<c>result_preview</c>, instead of tripping
    /// RESPONSE_TOO_LARGE after the script already ran. A failed spill keeps the result inline.
    /// </summary>
    public static void AttachResult(string commandName, Newtonsoft.Json.Linq.JObject data, Newtonsoft.Json.Linq.JToken? result,
        ResponseSpillWriter? writer = null)
    {
        data["result"] = result ?? Newtonsoft.Json.Linq.JValue.CreateNull();
        if (result is null) return;
        // Size on the raw payload (what would travel inline); the masked form is what reaches disk.
        var raw = result.ToString(Newtonsoft.Json.Formatting.None);
        if (!ShouldSpill(raw)) return;
        var serialized = SecretMasker.Mask(raw);
        try
        {
            var file = (writer ?? new ResponseSpillWriter()).Write(commandName + "-result", ".json", serialized);
            data["result"] = Newtonsoft.Json.Linq.JValue.CreateNull();
            data["result_truncated"] = true;
            data["result_file"] = file;
            data["result_bytes"] = Encoding.UTF8.GetByteCount(raw);
            data["result_preview"] = TakePreview(serialized);
            AttachSpillContract(data, "application/json", commandName);
        }
        catch { /* keep full result inline */ }
    }

    private static string SanitizeName(string commandName)
    {
        var chars = commandName
            .Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
            .ToArray();
        return new string(chars);
    }
}
