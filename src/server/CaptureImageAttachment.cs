using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Bimwright.Ipt.Shared.Contracts;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Attaches a saved PNG/JPEG capture as an MCP <see cref="ImageContentBlock"/> alongside the
/// JSON metadata returned by <c>inventor_capture_view</c> and <c>inventor_capture_sheet</c>.
/// Runs after <see cref="AgentOutputGuard.Apply"/> so an image that fits the transport response
/// cap is preserved without being compacted, while respecting <see cref="ExportPathPolicy"/>
/// (allowed roots, no ADS, no symlinks/junctions), bounded reads, and optional SHA-256 checks.
/// </summary>
internal static class CaptureImageAttachment
{
    private static readonly string[] InlineImageExtensions = { ".png", ".jpg", ".jpeg" };

    internal static CallToolResult Attach(CallToolRequestParams? request, CallToolResult result, InventorMcpConfig config)
    {
        var toolName = request?.Name ?? string.Empty;
        var envelopeReserve = Math.Min(512, config.MaxResponseBytes / 4);
        var limit = Math.Max(0, config.MaxResponseBytes - envelopeReserve);
        var extraCaptureDir = string.IsNullOrWhiteSpace(config.DataDirectory)
            ? null
            : Path.Combine(config.DataDirectory, "captures");
        return Attach(toolName, result, limit, WantsCaptureImage(request), extraCaptureDir);
    }

    internal static CallToolResult Attach(string toolName, CallToolResult result, int limit, bool includeImage = true, string? extraCaptureDir = null)
    {
        var command = toolName.StartsWith("inventor_", StringComparison.Ordinal) ? toolName.Substring(9) : toolName;
        if ((command != "capture_view" && command != "capture_sheet") || result.IsError == true || !includeImage)
            return result;

        var block = result.Content?.OfType<TextContentBlock>().FirstOrDefault();
        if (block is null)
            return result;

        JObject data;
        try { data = JObject.Parse(block.Text ?? string.Empty); }
        catch (JsonException) { return result; }

        if (data.Value<bool?>("ok") == false)
            return result;

        // Legacy inline=true already carries base64 inside the JSON payload (or explicitly omitted it over 256 KiB);
        // never duplicate or contradict legacy inline mode.
        if (data.Value<bool?>("inline_omitted") == true
            || (data["base64"] is { Type: JTokenType.String } b64 && !string.IsNullOrEmpty((string)b64!)))
            return result;

        // Multi-shot capture_view (shots[]) stays file-only so a batch does not blow the response cap.
        if (data["captures"] is JArray)
        {
            data["image"] = "Not attached for multi-shot captures; open individual paths in captures[] or capture a single view.";
            TrySetText(result, block, data, limit);
            return result;
        }

        var pathField = "path";
        var path = data.Value<string>("path");
        if (string.IsNullOrWhiteSpace(path))
        {
            pathField = "output_path";
            path = data.Value<string>("output_path");
        }
        if (string.IsNullOrWhiteSpace(path))
            return result;

        var ext = Path.GetExtension(path);
        var mimeType = (ext ?? string.Empty).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => null
        };
        if (mimeType is null)
        {
            data["image"] = $"Not attached: {ext} images are not attached inline; open {pathField} or capture as PNG/JPEG.";
            TrySetText(result, block, data, limit);
            return result;
        }

        var blockedRoots = ExportPathPolicy.DefaultBlockedWriteRoots();
        var allowedCaptures = ExportPathPolicy.DefaultAllowedCaptureSubtreesWith(extraCaptureDir);
        if (ExportPathPolicy.ValidateWriteFilePath(path, pathField, InlineImageExtensions, requireParentExists: false, requireAllowedRoot: true, blockedRoots, allowedCaptures) is not null)
        {
            data["image"] = $"Not attached: {pathField} is outside allowed capture folders or uses a link. Open {pathField} instead.";
            TrySetText(result, block, data, limit);
            return result;
        }

        var textOnlyBytes = AgentOutputGuard.Measure(result);
        var maxRawBytes = Math.Max(0, ((limit - textOnlyBytes) / 4) * 3);
        byte[]? bytes;
        long overCapBytes = -1;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            // Re-validate the opened handle's canonical path to close the TOCTOU symlink-swap window
            // (especially when talking to pre-v2.5.3 add-ins that do not emit a sha256 digest).
            var handlePath = ExportPathPolicy.TryGetFinalPathName(stream.SafeFileHandle);
            if (!string.IsNullOrEmpty(handlePath)
                && ExportPathPolicy.ValidateWriteFilePath(handlePath, pathField, InlineImageExtensions, requireParentExists: false, requireAllowedRoot: true, blockedRoots, allowedCaptures) is not null)
            {
                data["image"] = $"Not attached: {pathField} is outside allowed capture folders or uses a link. Open {pathField} instead.";
                TrySetText(result, block, data, limit);
                return result;
            }
            if (stream.CanSeek)
            {
                if (stream.Length <= 0)
                {
                    data["image"] = $"Not attached: the saved file is empty. Open {pathField} instead.";
                    TrySetText(result, block, data, limit);
                    return result;
                }
                if (stream.Length > maxRawBytes)
                {
                    overCapBytes = stream.Length;
                    bytes = null;
                }
                else
                {
                    bytes = ReadBounded(stream, maxRawBytes, out overCapBytes);
                }
            }
            else
            {
                bytes = ReadBounded(stream, maxRawBytes, out overCapBytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            data["image"] = $"Not attached: the saved file could not be read. Open {pathField} instead.";
            TrySetText(result, block, data, limit);
            return result;
        }

        if (bytes is null)
        {
            data["image"] = $"Not attached: {overCapBytes} bytes exceeds the response cap. Capture again with a smaller width/height or JPEG outputPath, or open {pathField}.";
            TrySetText(result, block, data, limit);
            return result;
        }
        if (bytes.Length == 0)
        {
            data["image"] = $"Not attached: the saved file is empty. Open {pathField} instead.";
            TrySetText(result, block, data, limit);
            return result;
        }

        // Verify SHA-256 whenever the add-in reported one (v2.5.3+). Older add-ins omit sha256
        // and still attach after the path/reparse/cap checks above.
        var expectedSha = data.Value<string>("sha256");
        if (!string.IsNullOrWhiteSpace(expectedSha))
        {
            var actualSha = Convert.ToHexString(SHA256.HashData(bytes));
            if (!string.Equals(actualSha, expectedSha.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                data["image"] = $"Not attached: the saved file changed after capture (checksum mismatch). Capture again or open {pathField}.";
                TrySetText(result, block, data, limit);
                return result;
            }
        }

        var textOnly = result.Content!;
        result.Content = textOnly.Append(ImageContentBlock.FromBytes(bytes, mimeType)).ToList();
        if (AgentOutputGuard.Measure(result) <= limit)
            return result;

        result.Content = textOnly;
        data["image"] = $"Not attached: {bytes.Length} bytes exceeds the response cap. Capture again with a smaller width/height or JPEG outputPath, or open {pathField}.";
        TrySetText(result, block, data, limit);
        return result;
    }

    internal static bool WantsCaptureImage(CallToolRequestParams? request)
    {
        if (request?.Arguments is null) return true;
        if (IsTruthyArg(request.Arguments, "inline")) return false;
        if (!request.Arguments.TryGetValue("include_image", out var value)) return true;
        if (value.ValueKind == System.Text.Json.JsonValueKind.False) return false;
        if (value.ValueKind == System.Text.Json.JsonValueKind.String
            && bool.TryParse(value.GetString(), out var parsed))
            return parsed;
        return true;
    }

    private static bool IsTruthyArg(IDictionary<string, System.Text.Json.JsonElement> args, string key)
    {
        if (!args.TryGetValue(key, out var value)) return false;
        if (value.ValueKind == System.Text.Json.JsonValueKind.True) return true;
        return value.ValueKind == System.Text.Json.JsonValueKind.String
            && bool.TryParse(value.GetString(), out var parsed)
            && parsed;
    }

    private static byte[]? ReadBounded(Stream stream, int maxBytes, out long exceededBytes)
    {
        exceededBytes = -1;
        using var ms = new MemoryStream(Math.Min(maxBytes, 65536));
        var buffer = new byte[Math.Min(Math.Max(maxBytes, 1), 81920)];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                exceededBytes = ms.Length + read;
                return null;
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static bool TrySetText(CallToolResult result, TextContentBlock block, JObject data, int limit)
    {
        var before = block.Text;
        block.Text = data.ToString(Formatting.None);
        if (AgentOutputGuard.Measure(result) <= limit) return true;
        block.Text = before;
        return false;
    }
}
