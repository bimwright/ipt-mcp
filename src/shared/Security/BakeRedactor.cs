using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Bimwright.Ipt.Shared.Security;

/// <summary>
/// Redacts secrets out of baked-tool source before it is persisted to the server registry.
/// Masks assignment-style credentials and then runs <see cref="SecretMasker"/>. Ported from nwd-mcp.
/// <see cref="RedactForBake"/> is the broader variant used by the command-history log and
/// send-code journal (rvt-mcp parity): it additionally strips URLs, Windows/UNC/Unix paths, and
/// Inventor file names without mangling bare file-type extensions (BW-REDACT-001 FC-RED-01..05).
/// </summary>
public static class BakeRedactor
{
    private const int MaxStandaloneFileNameWhitespaceRuns = 16;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private const string PathFileName =
        @"(?:(?:[^\s\\/""'<>|?*:;,()\[\]{}.`]+ +){1,8}[^\s\\/""'<>|?*:;,()\[\]{}`]*\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9_])|[^\s\\/""'<>|?*:;,()\[\]{}`]+)";

    private const string BackslashDirSeg =
        @"(?:[^:\\/\r\n""'<>|?*;\[\]{}`]*[^:\\/\r\n""'<>|?*;\[\]{}`\s]\\(?!\\))";

    private const string EscapedBackslashDirSeg =
        @"(?:[^:\\/\r\n""'<>|?*;\[\]{}`]*[^:\\/\r\n""'<>|?*;\[\]{}`\s]\\\\)";

    private const string ForwardSlashDirSeg =
        @"(?:[^:/\\\r\n""'<>|?*;\[\]{}`]*[^:/\\\r\n""'<>|?*;\[\]{}`\s]/(?!/))";

    private static readonly string[] InventorExtensions = { ".ipt", ".iam", ".idw", ".ipn", ".ide" };

    private static readonly Regex AssignmentSecret = new Regex(
        @"(?i)\b(api[_-]?key|auth[_-]?token|password|secret|token)\b\s*=\s*[""'][^""']+[""']",
        RegexOptions.Compiled);

    private static readonly Regex SkSecret = new Regex(
        @"(?:\bsk-[A-Za-z0-9_\-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyValueDoubleQuotedSecret = new Regex(
        @"(?i)\b(?<prefix>(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization|secret|token)""?\s*[:=]\s*@?"")(?<value>[^""\r\n]+)(?<suffix>"")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyValueSingleQuotedSecret = new Regex(
        @"(?i)\b(?<prefix>(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization|secret|token)'?\s*[:=]\s*')(?<value>[^'\r\n]+)(?<suffix>')",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyValueEscapedQuotedSecret = new Regex(
        @"(?i)\b(?<prefix>(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization|secret|token)(?:\\"")?\s*[:=]\s*@?\\"")(?<value>(?:\\[^""\r\n]|[^""\\\r\n])+)(?<suffix>\\"")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyValueUnquotedSecret = new Regex(
        @"(?i)\b(?<key>auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|client[_-]?secret|api[_-]?key|apikey|password|passwd)\b(?<sep>\s*(?::(?!:)|=(?!=))\s*)(?<value>[^\s,&;'""()\[\]{}<>\\]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BearerSecret = new Regex(
        @"(?i)\bBearer\s+(?:[A-Za-z0-9._~+/=-]{8,}|(?=[A-Za-z0-9._~+/=-]*[0-9._~+/=-])[A-Za-z0-9._~+/=-]{4,})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Url = new Regex(
        @"https?://[^\s""'<>]+", RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);

    private static readonly Regex SingleQuotedPath = new Regex(
        @"'(?:[A-Za-z]:(?:\\\\|\\|/)|\\\\\\\\[^\\/:*?""<>|\r\n]+\\\\|\\\\[^\\/:*?""<>|\r\n]+\\)[^\r\n""]*'(?=[\s.,;:)\]]|$)(?![^\r\n]*(?:\\|[^\s.]\.[A-Za-z]))",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex DoubleQuotedPath = new Regex(
        @"""(?:[A-Za-z]:(?:\\\\|\\|/)|\\\\\\\\[^\\/:*?""<>|\r\n]+\\\\|\\\\[^\\/:*?""<>|\r\n]+\\)[^""\r\n]+""",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex JsonEscapedUncPath = new Regex(
        @"\\\\\\\\[^\\/:*?""<>|\r\n\s]+\\\\(?:" + EscapedBackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex JsonEscapedWindowsPath = new Regex(
        @"(?<![A-Za-z0-9_])[A-Za-z]:\\\\(?:" + EscapedBackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex UncPath = new Regex(
        @"(?<!\\)\\\\[^\\/:*?""<>|\r\n\s]+\\(?:" + BackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex WindowsPath = new Regex(
        @"(?<![A-Za-z0-9_])[A-Za-z]:\\(?:" + BackslashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex WindowsForwardPath = new Regex(
        @"(?<![A-Za-z0-9_])[A-Za-z]:/(?:" + ForwardSlashDirSeg + @"+" + PathFileName + @"?|" + PathFileName + @")",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex UnixPath = new Regex(
        @"/(?:home|Users|tmp|var|etc|opt|mnt)/[^\s""'<>|\\]+",
        RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex JsonResultField = new Regex(
        @"""result""\s*:\s*""(?:\\.|[^""\\])*""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> LeadingFileStopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "as", "at", "by", "cannot", "command", "could", "document", "export",
        "exported", "failed", "file", "for", "from", "in", "is", "load", "loaded", "missing",
        "model", "named", "not", "of", "on", "open", "opened", "opens", "opening", "or",
        "part", "path", "place", "placed", "please", "save", "saved", "saving", "the", "to",
        "use", "using", "was", "with"
    };

    private static readonly HashSet<string> LeadingCommandContextWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "can", "command", "could", "please", "the", "would", "you"
    };

    private static readonly HashSet<string> LeadingCommandVerbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "export", "exported", "load", "loaded", "open", "opened", "opens", "opening", "place", "placed", "save", "saved", "use", "using"
    };

    public static string RedactSource(string source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source;
        }

        var result = SecretMasker.MaskPem(source, "<secret>");
        result = AssignmentSecret.Replace(result, match =>
        {
            var key = match.Groups[1].Value;
            return key + " = \"<secret>\"";
        });
        result = SkSecret.Replace(result, "<secret>");
        return SecretMasker.Mask(result);
    }

    private static string RedactCredentialsWithoutLongTokens(string source)
    {
        var result = SecretMasker.MaskPem(source, "<secret>");
        result = SkSecret.Replace(result, "<secret>");
        result = KeyValueDoubleQuotedSecret.Replace(result, "${prefix}***${suffix}");
        result = KeyValueSingleQuotedSecret.Replace(result, "${prefix}***${suffix}");
        result = KeyValueEscapedQuotedSecret.Replace(result, "${prefix}***${suffix}");
        result = KeyValueUnquotedSecret.Replace(result, "${key}${sep}***");
        result = BearerSecret.Replace(result, "Bearer ***");
        return result;
    }

    /// <summary>
    /// Redacts local/UNC/Unix paths and standalone/quoted Inventor filenames while leaving bare
    /// file-type extensions (<c>.ipt</c>, <c>.iam</c>, <c>.idw</c>, <c>.ipn</c>, <c>.ide</c>) intact.
    /// Shared by <see cref="RedactForBake"/> and <see cref="ErrorSanitizer"/> (BW-REDACT-001).
    /// </summary>
    internal static string RedactPathsAndInventorFiles(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        var result = SingleQuotedPath.Replace(input, "'<path>'");
        result = DoubleQuotedPath.Replace(result, "\"<path>\"");
        result = JsonEscapedUncPath.Replace(result, ReplacePathPreservingTrailingPunctuation);
        result = JsonEscapedWindowsPath.Replace(result, ReplacePathPreservingTrailingPunctuation);
        result = UncPath.Replace(result, ReplacePathPreservingTrailingPunctuation);
        result = WindowsPath.Replace(result, ReplacePathPreservingTrailingPunctuation);
        result = WindowsForwardPath.Replace(result, ReplacePathPreservingTrailingPunctuation);
        result = UnixPath.Replace(result, "<path>");
        foreach (var ext in InventorExtensions)
            result = RedactStandaloneInventorFiles(result, ext, "<inventor_file>");
        return result;
    }

    /// <summary>
    /// Broad redaction for persisted/displayed payloads: assignment secrets + secret
    /// masking + URLs + local paths + Inventor file names. With
    /// <paramref name="redactResultFields"/> the value of any "result" JSON field is
    /// replaced too (send_code output may echo secrets read inside the session).
    /// Pass <paramref name="maskLongTokens"/> = <c>false</c> when structured identifiers
    /// such as <c>script:&lt;sha1&gt;</c> or 24+ character tool/type names must remain intact.
    /// </summary>
    public static string RedactForBake(string? input, bool redactResultFields = false, bool maskLongTokens = true)
    {
        if (string.IsNullOrEmpty(input)) return input!;

        var result = maskLongTokens ? RedactSource(input) : RedactCredentialsWithoutLongTokens(input);
        result = Url.Replace(result, "<url>");
        result = RedactPathsAndInventorFiles(result);
        if (redactResultFields)
            result = JsonResultField.Replace(result, "\"result\": \"<redacted>\"");
        return result;
    }

    /// <summary>Stable body hash for dedup/journal lookup — a correlation key, not a security hash.</summary>
    public static string HashBody(string? body)
    {
        body ??= string.Empty;
        using (var sha1 = SHA1.Create())
        {
            var hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(body));
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }

    private static string ReplacePathPreservingTrailingPunctuation(Match match)
    {
        var value = match.Value;
        var trimmed = value.TrimEnd('.', ',', ';');
        return "<path>" + value.Substring(trimmed.Length);
    }

    private static string RedactStandaloneInventorFiles(string input, string extension, string replacement)
    {
        var builder = new StringBuilder(input.Length);
        var appendFrom = 0;
        var searchFrom = 0;
        var scanFloor = 0;

        while (searchFrom < input.Length)
        {
            var dot = input.IndexOf(extension, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (dot < 0)
                break;

            var end = dot + extension.Length;
            if (!IsExtensionBoundary(input, end))
            {
                scanFloor = Math.Max(scanFloor, FindContinuationEnd(input, end));
                searchFrom = scanFloor;
                continue;
            }

            if (IsExtensionWithoutName(input, dot))
            {
                scanFloor = Math.Max(scanFloor, end);
                searchFrom = end;
                continue;
            }

            var start = FindStandaloneFileStart(input, dot);
            if (start < appendFrom)
                start = appendFrom;
            if (start < scanFloor)
                start = scanFloor;
            if (start >= end)
            {
                searchFrom = end;
                continue;
            }

            builder.Append(input.Substring(appendFrom, start - appendFrom));
            builder.Append(RedactStandaloneFileName(input.Substring(start, end - start), replacement));
            appendFrom = end;
            searchFrom = end;
        }

        builder.Append(input.Substring(appendFrom, input.Length - appendFrom));
        return builder.ToString();
    }

    private static int FindStandaloneFileStart(string input, int dotIndex)
    {
        var whitespaceRuns = 0;
        var inWhitespaceRun = false;

        for (var i = dotIndex - 1; i >= 0; i--)
        {
            var current = input[i];
            if (IsStandaloneFileBoundary(input, i))
                return i + 1;

            if (char.IsWhiteSpace(current))
            {
                if (!inWhitespaceRun)
                {
                    whitespaceRuns++;
                    if (whitespaceRuns > MaxStandaloneFileNameWhitespaceRuns)
                        return i + 1;
                }

                inWhitespaceRun = true;
                continue;
            }

            inWhitespaceRun = false;
        }

        return 0;
    }

    private static bool IsStandaloneFileBoundary(string input, int index)
    {
        var c = input[index];
        switch (c)
        {
            case '"':
            case '\'':
            case '`':
            case ',':
            case ';':
            case '=':
            case '!':
            case '<':
            case '>':
            case '|':
            case '\\':
            case '/':
            case ':':
            case '*':
            case '?':
            case '\r':
            case '\n':
                return true;
            case '.':
            case ')':
                return index + 1 >= input.Length || char.IsWhiteSpace(input[index + 1]);
            default:
                return false;
        }
    }

    private static bool IsExtensionWithoutName(string input, int dotIndex)
    {
        if (dotIndex == 0)
            return true;

        var before = input[dotIndex - 1];
        return char.IsWhiteSpace(before) || "(*/<[{,;'\"`\\:".IndexOf(before) >= 0;
    }

    private static bool IsExtensionBoundary(string input, int end)
    {
        if (end >= input.Length)
            return true;

        var next = input[end];
        if (next == '.')
        {
            if (end + 1 >= input.Length)
                return true;

            var afterPeriod = input[end + 1];
            return !(char.IsLetterOrDigit(afterPeriod) || afterPeriod == '_' || afterPeriod == '.' || afterPeriod == '-' || afterPeriod == '+');
        }

        return !IsExtensionContinuation(next);
    }

    private static int FindContinuationEnd(string input, int start)
    {
        var i = start;
        if (i < input.Length && input[i] == '.')
        {
            i++;
            while (i < input.Length && IsExtensionContinuation(input[i]))
                i++;
            return i;
        }

        while (i < input.Length && IsExtensionContinuation(input[i]))
            i++;
        return i;
    }

    private static bool IsExtensionContinuation(char c)
        => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '+';

    private static string RedactStandaloneFileName(string value, string replacement)
    {
        var prefix = new StringBuilder();

        while (value.Length > 0 && char.IsWhiteSpace(value[0]))
        {
            prefix.Append(value[0]);
            value = value.Substring(1);
        }

        var commandPrefixLength = FindLeadingCommandPrefixLength(value);
        if (commandPrefixLength > 0)
        {
            prefix.Append(value.Substring(0, commandPrefixLength));
            value = value.Substring(commandPrefixLength);
        }

        while (true)
        {
            var firstSpace = value.IndexOf(' ');
            if (firstSpace <= 0)
                break;

            var firstToken = value.Substring(0, firstSpace);
            if (!LeadingFileStopWords.Contains(firstToken))
                break;

            prefix.Append(value.Substring(0, firstSpace + 1));
            value = value.Substring(firstSpace + 1);
        }

        return prefix + replacement;
    }

    private static int FindLeadingCommandPrefixLength(string value)
    {
        var position = 0;

        while (position < value.Length)
        {
            while (position < value.Length && char.IsWhiteSpace(value[position]))
                position++;
            if (position >= value.Length)
                return 0;

            var tokenStart = position;
            while (position < value.Length && !char.IsWhiteSpace(value[position]))
                position++;

            var token = value.Substring(tokenStart, position - tokenStart)
                .Trim(',', ';', ':', '.', '!', '?', '"', '\'');
            if (LeadingCommandVerbs.Contains(token))
            {
                while (position < value.Length && char.IsWhiteSpace(value[position]))
                    position++;
                return position;
            }

            if (!LeadingCommandContextWords.Contains(token))
                return 0;
        }

        return 0;
    }
}
