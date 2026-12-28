using System;
using System.Text.RegularExpressions;

namespace Bimwright.Ipt.Shared.Security;

public static class SecretMasker
{
    /// <summary>
    /// Environment switch for the long-token heuristic (any 24+ character alphanumeric run is treated
    /// as a possible secret). On by default; <c>0</c>/<c>false</c>/<c>off</c>/<c>no</c> turns it off on a
    /// machine where long identifiers (COM type names such as <c>ComponentOccurrencesEnumerator</c>,
    /// part names) must stay readable. Key-value credentials and Bearer tokens are always masked.
    /// Read by both the MCP server and the add-in process, so set it for both (user environment).
    /// </summary>
    public const string LongTokenEnvVar = "BIMWRIGHT_INVENTOR_MASK_LONG_TOKENS";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    // Complete multiline (or escaped-\n) PEM private key blocks
    private static readonly Regex PemBlock = new(
        @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----[\s\S]*?-----END (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // Truncated / unclosed PEM private key blocks (header + optional armor headers/base64 lines)
    private static readonly Regex TruncatedPemBlock = new(
        @"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY(?: BLOCK)?-----(?:(?:\\r\\n|\\n|\r?\n)(?:(?:Proc-Type|DEK-Info):[^\r\n\\""']+|[A-Za-z0-9+/=]{4,}(?=$|\r|\n|\\r|\\n|""|')))*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);

    // "auth_token": "…", password="…", api_key: '…' — quoted key-value secrets in JSON or code.
    private static readonly Regex KeyValueSecret = new(
        "(?i)\\b((?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization)[\"']?\\s*[:=]\\s*[\"'])([^\"']*)([\"'])",
        RegexOptions.Compiled,
        RegexTimeout);
    // Escaped JSON string fields (e.g. JSON logged inside a JSON string)
    private static readonly Regex EscapedJsonSecretField = new(
        @"(\\""(?:auth[_-]?token|token|access[_-]?token|refresh[_-]?token|id[_-]?token|secret|client[_-]?secret|api[_-]?key|apikey|password|passwd|authorization)\\""\s*:\s*\\"")(?:\\[^""\r\n]|[^""\\\r\n])+(\\"")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);
    // Unquoted key=value / key: value pairs (touching separator so spaced C# assignments stay intact)
    private static readonly Regex UnquotedKeyValueSecret = new(
        @"(\b(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|client[_-]?secret|api[_-]?key|apikey|password|passwd)\b(?::(?!:)[ \t]*|=(?!=)))[^\s,&;'""()\[\]{}<>\\]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);
    // Authorization: Bearer <token> — require 8+ token chars so "Bearer tokens" prose survives.
    private static readonly Regex BearerToken = new(
        "\\bBearer\\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.Compiled | RegexOptions.IgnoreCase, RegexTimeout);
    // Known prefixed provider tokens (always masked, even when MaskLongTokens=false).
    private static readonly Regex PrefixedTokenSecret = new(
        @"(?:\bsk-[A-Za-z0-9_\-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        RegexTimeout);
    // Quoted or unquoted key-value credentials for prose masking (used by MaskStructured).
    private static readonly Regex StructuredKeyValueSecret = new(
        @"(?i)\b(auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|secret|client[_-]?secret|authorization|token)\b['""]?\s*[:=]\s*['""]?[^'""\s,;}]+['""]?",
        RegexOptions.Compiled,
        RegexTimeout);
    private static readonly Regex LongSecret = new("\\b[A-Za-z0-9+/=]{24,}\\b", RegexOptions.Compiled, RegexTimeout);

    /// <summary>Whether the long-token heuristic runs. Defaults from <see cref="LongTokenEnvVar"/>; tests may set it.</summary>
    public static bool MaskLongTokens { get; set; } = LongTokenMaskingFromEnvironment(Environment.GetEnvironmentVariable(LongTokenEnvVar));

    public static bool LongTokenMaskingFromEnvironment(string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        return !(v == "0" || v == "false" || v == "off" || v == "no");
    }

    internal static string MaskPem(string input, string replacement)
    {
        if (input.IndexOf("-----BEGIN ", StringComparison.Ordinal) < 0)
            return input;
        var s = PemBlock.Replace(input, replacement);
        if (s.IndexOf("-----BEGIN ", StringComparison.Ordinal) >= 0)
            s = TruncatedPemBlock.Replace(s, replacement);
        return s;
    }

    public static string Mask(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        var s = MaskPem(input!, "***");
        s = KeyValueSecret.Replace(s, "$1***$3");
        s = EscapedJsonSecretField.Replace(s, "$1***$2");
        s = UnquotedKeyValueSecret.Replace(s, "$1***");
        s = BearerToken.Replace(s, "Bearer ***");
        s = PrefixedTokenSecret.Replace(s, "***");
        if (MaskLongTokens) s = LongSecret.Replace(s, "***");
        return s;
    }

    /// <summary>
    /// Masks structured credentials (Bearer tokens, prefixed provider keys, full/truncated PEM private key blocks, and quoted/unquoted key-value secrets)
    /// with <c>[REDACTED]</c> without running the <see cref="LongSecret"/> heuristic, so prose identifiers
    /// (e.g. 24+ char PascalCase Inventor/COM names) stay intact and over-limit fields are not shrunk past validation.
    /// </summary>
    public static string MaskStructured(string? input)
    {
        if (string.IsNullOrEmpty(input)) return input ?? "";
        var s = MaskPem(input!, "[REDACTED]");
        s = BearerToken.Replace(s, "Bearer [REDACTED]");
        s = PrefixedTokenSecret.Replace(s, "[REDACTED]");
        s = EscapedJsonSecretField.Replace(s, "$1[REDACTED]$2");
        return StructuredKeyValueSecret.Replace(s, match => match.Groups[1].Value + "=[REDACTED]");
    }
}
