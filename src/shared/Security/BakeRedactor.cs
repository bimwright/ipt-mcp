using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Bimwright.Ipt.Shared.Security;

/// <summary>
/// Redacts secrets out of baked-tool source before it is persisted to the server registry.
/// Masks assignment-style credentials and then runs <see cref="SecretMasker"/>. Ported from nwd-mcp.
/// <see cref="RedactForBake"/> is the broader variant used by the command-history log and
/// send-code journal (rvt-mcp parity): it additionally strips URLs, Windows paths, and
/// Inventor file names so stored rows stay free of local paths and project names.
/// </summary>
public static class BakeRedactor
{
    private static readonly Regex AssignmentSecret = new Regex(
        @"(?i)\b(api[_-]?key|auth[_-]?token|password|secret|token)\b\s*=\s*[""'][^""']+[""']",
        RegexOptions.Compiled);

    private static readonly Regex SkSecret = new Regex(
        @"(?:\bsk-[A-Za-z0-9_\-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b|-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----)",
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
        @"https?://[^\s""'<>]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex JsonEscapedUncPath = new Regex(
        @"\\\\\\\\[^\\/:*?""<>|\r\n]+(?:\\\\[^\\/:*?""<>|\r\n]+)+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex JsonEscapedWindowsPath = new Regex(
        @"\b[A-Za-z]:(?:\\\\[^\\/:*?""<>|\r\n]+)+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex WindowsPath = new Regex(
        @"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n]+\\)*[^\\/:*?""<>|\r\n]*",
        RegexOptions.Compiled);

    private static readonly Regex WindowsForwardPath = new Regex(
        @"\b[A-Za-z]:/(?:[^\\/:*?""<>|\r\n]+/)*[^\\/:*?""<>|\r\n]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UncPath = new Regex(
        @"\\\\[^\\/:*?""<>|\r\n]+\\(?:[^\\/:*?""<>|\r\n]+\\)*[^\\/:*?""<>|\r\n]*",
        RegexOptions.Compiled);

    private static readonly Regex InventorFile = new Regex(
        @"(?i)\b[\w .\-()]+\.(ipt|iam|idw|ipn|ide)\b",
        RegexOptions.Compiled);

    private static readonly Regex JsonResultField = new Regex(
        @"""result""\s*:\s*""(?:\\.|[^""\\])*""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string RedactSource(string source)
    {
        if (string.IsNullOrEmpty(source))
        {
            return source;
        }

        var result = AssignmentSecret.Replace(source, match =>
        {
            var key = match.Groups[1].Value;
            return key + " = \"<secret>\"";
        });
        result = SkSecret.Replace(result, "<secret>");
        return SecretMasker.Mask(result);
    }

    private static string RedactCredentialsWithoutLongTokens(string source)
    {
        var result = SkSecret.Replace(source, "<secret>");
        result = KeyValueDoubleQuotedSecret.Replace(result, "${prefix}***${suffix}");
        result = KeyValueSingleQuotedSecret.Replace(result, "${prefix}***${suffix}");
        result = KeyValueEscapedQuotedSecret.Replace(result, "${prefix}***${suffix}");
        result = KeyValueUnquotedSecret.Replace(result, "${key}${sep}***");
        result = BearerSecret.Replace(result, "Bearer ***");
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
        result = JsonEscapedUncPath.Replace(result, "<path>");
        result = JsonEscapedWindowsPath.Replace(result, "<path>");
        result = UncPath.Replace(result, "<path>");
        result = WindowsPath.Replace(result, "<path>");
        result = WindowsForwardPath.Replace(result, "<path>");
        result = InventorFile.Replace(result, "<inventor_file>");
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
}
