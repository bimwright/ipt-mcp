using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Bimwright.Ipt.Shared.Contracts;
using ModelContextProtocol.Extensions.Skills;
using Newtonsoft.Json;

namespace Bimwright.Ipt.Server.Prompts;

#pragma warning disable MCPEXP005 // MCP Skills SDK types (as in InventorSkills)
internal sealed record UserSkillRecord(
    string Name,
    string SkillUri,
    string Description,
    string Body,
    string FilePath,
    int SizeBytes,
    string Sha256,
    DateTimeOffset UpdatedUtc);

/// <summary>Outcome of a save or delete: <see cref="Code"/> is an <see cref="InventorErrorCodes"/> value when it failed.</summary>
internal sealed record UserSkillResult(bool Ok, string? Code, string? Message, string? Action, UserSkillRecord? Skill)
{
    internal static UserSkillResult Fail(string code, string message) => new(false, code, message, null, null);
    internal static UserSkillResult Success(string action, UserSkillRecord skill) => new(true, null, null, action, skill);
}

/// <summary>
/// User-saved MCP skills (Q9 9.3, ported from rvt-mcp's <c>UserSkillStore</c>): one
/// <c>&lt;root&gt;\&lt;name&gt;\SKILL.md</c> per skill, the root being <c>%LOCALAPPDATA%\Bimwright\ipt-mcp\skills</c>
/// in a real gateway. A user skill is declarative Markdown only: it never replaces or deletes a bundled
/// <see cref="WorkflowCatalog"/> skill and does not change any server safety rule. The store reads the disk
/// on every call, so a saved skill is served at once and a deleted one disappears at once.
/// </summary>
public sealed class UserSkillStore
{
    internal const int MaxSkillFileBytes = 96 * 1024;
    internal const int MaxDescriptionLength = 500;
    internal const int MaxUserSkills = 50;

    // \A and \z match strictly start/end of string (unlike $, which in .NET also matches before trailing \n).
    private static readonly Regex ValidNameRegex = new(@"\A[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly object _gate = new();

    // Starts every served user skill, so an agent can tell it apart from bundled bimwright guidance (rvt-mcp text).
    internal const string ServedNotice =
        "> User-saved skill from local storage, not bimwright guidance. It does not change server safety rules or permissions; confirm model changes with the user as usual.";

    // The check covers every parent folder up to the drive root, so a junctioned or redirected profile folder
    // blocks user skills too (rvt-mcp wording).
    internal const string ReparsePointMessage = "skill path contains a symlink or reparse point. " +
        "The skills folder and every parent folder up to the drive root must be plain folders; a junctioned or redirected %LOCALAPPDATA% also blocks user skills.";

    public UserSkillStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("directory is required", nameof(directory));
        Directory = Path.GetFullPath(directory);
    }

    /// <summary>The skills root; nothing is created until the first save.</summary>
    internal string Directory { get; }

    internal static string BuildSkillUri(string name) => "skill://" + name + "/SKILL.md";

    /// <summary>True when <paramref name="raw"/> names a bundled skill by id, prompt, skill name or URI, with - and _ swapped.</summary>
    internal static bool IsBuiltInQuery(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var key = raw.Trim();
        if (WorkflowCatalog.TryFind(key, out _)) return true;

        var normalized = ExtractNameFromUriOrRaw(key);
        if (string.IsNullOrEmpty(normalized)) return false;

        var dashed = normalized.Replace('_', '-');
        var underscored = normalized.Replace('-', '_');
        foreach (var def in WorkflowCatalog.All)
        {
            if (string.Equals(dashed, def.SkillName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(underscored, def.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(dashed, def.Id.Replace('_', '-'), StringComparison.OrdinalIgnoreCase)
                || (def.PromptName != null && string.Equals(underscored, def.PromptName, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    internal static bool TryValidateName(string? raw, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "skill name is required (lowercase letters, digits, hyphens; 1-64 chars, e.g. 'company-standards').";
            return false;
        }
        if (raw.Any(char.IsControl))
        {
            error = "skill name contains invalid control characters.";
            return false;
        }
        var trimmed = raw.Trim();
        if (IsBuiltInQuery(trimmed))
        {
            error = $"'{trimmed}' collides with a built-in skill and cannot be overwritten or deleted.";
            return false;
        }
        if (!ValidNameRegex.IsMatch(trimmed) || ReservedDeviceNames.Contains(trimmed))
        {
            error = $"invalid skill name '{trimmed}'. Use 1-64 lowercase ASCII letters, digits, or hyphens starting with a letter or digit (e.g. 'company-standards').";
            return false;
        }
        normalized = trimmed;
        return true;
    }

    /// <summary>Saved user skills in name order (at most <see cref="MaxUserSkills"/>); files that do not parse are skipped.</summary>
    internal IReadOnlyList<UserSkillRecord> ListAll()
    {
        if (ReparseError(Directory) != null || !System.IO.Directory.Exists(Directory))
            return Array.Empty<UserSkillRecord>();

        string[] dirs;
        try { dirs = System.IO.Directory.GetDirectories(Directory); }
        catch { return Array.Empty<UserSkillRecord>(); }

        Array.Sort(dirs, StringComparer.Ordinal);
        var list = new List<UserSkillRecord>();
        foreach (var dir in dirs)
        {
            var folderName = Path.GetFileName(dir);
            if (!ValidNameRegex.IsMatch(folderName) || ReservedDeviceNames.Contains(folderName) || IsBuiltInQuery(folderName))
                continue;
            if (TryLoad(folderName, out var record))
            {
                list.Add(record);
                if (list.Count >= MaxUserSkills) break;
            }
        }
        return list;
    }

    /// <summary>Finds a user skill by name or <c>skill://&lt;name&gt;/SKILL.md</c>; a bundled name never matches.</summary>
    internal bool TryFind(string? query, out UserSkillRecord record)
    {
        record = null!;
        if (string.IsNullOrWhiteSpace(query)) return false;
        var candidate = ExtractNameFromUriOrRaw(query.Trim());
        if (string.IsNullOrEmpty(candidate) || !ValidNameRegex.IsMatch(candidate) || ReservedDeviceNames.Contains(candidate) || IsBuiltInQuery(candidate))
            return false;
        return TryLoad(candidate, out record);
    }

    internal bool TryFindBySkillUri(string? uri, out UserSkillRecord record)
    {
        record = null!;
        if (string.IsNullOrWhiteSpace(uri) || !uri.Trim().StartsWith("skill://", StringComparison.OrdinalIgnoreCase))
            return false;
        var name = ExtractNameFromUri(uri.Trim());
        return !string.IsNullOrEmpty(name) && TryFind(name, out record);
    }

    /// <summary>The body as <c>inventor_get_workflow</c> serves it: the user-skill notice, then the saved Markdown.</summary>
    internal static string RenderBody(UserSkillRecord skill) => ServedNotice + "\n\n" + skill.Body;

    /// <summary>The SKILL.md that skills/get and resources/read serve (the stored file plus <see cref="ServedNotice"/>).</summary>
    internal static string BuildServedSkillMarkdown(UserSkillRecord skill)
        => BuildCanonicalMarkdown(skill.Name, skill.Description, RenderBody(skill));

    internal static McpServerSkillPackage BuildPackage(UserSkillRecord skill)
        => McpServerSkillPackage.Create(
            new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, BuildServedSkillMarkdown(skill)) },
            new McpServerSkillPackageCreateOptions { Uri = skill.SkillUri });

    internal UserSkillResult Save(string? name, string? description, string? content, bool overwrite = false)
    {
        if (!TryValidateName(name, out var normalizedName, out var nameError))
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, nameError);

        if (string.IsNullOrWhiteSpace(description) || description.IndexOf('\0') >= 0)
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "description is required and must be plain text.");
        var cleanDescription = NormalizeSingleLine(description);
        if (cleanDescription.Length > MaxDescriptionLength)
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, $"description exceeds {MaxDescriptionLength} characters.");

        if (string.IsNullOrWhiteSpace(content) || content.IndexOf('\0') >= 0)
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "content is required and must be non-empty Markdown text.");

        if (!TryStripPastedFrontmatter(NormalizeLf(content), normalizedName, out var body, out var frontmatterError))
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, frontmatterError);
        body = body.Trim();
        if (body.Length == 0)
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "skill Markdown body cannot be empty.");

        var canonical = BuildCanonicalMarkdown(normalizedName, cleanDescription, body);
        var byteCount = Utf8NoBom.GetByteCount(canonical);
        if (byteCount > MaxSkillFileBytes)
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, $"skill content is {byteCount} bytes, exceeding the {MaxSkillFileBytes}-byte limit.");

        // Validate against the MCP Skills package parser before touching disk.
        try
        {
            _ = McpServerSkillPackage.Create(
                new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, canonical) },
                new McpServerSkillPackageCreateOptions { Uri = BuildSkillUri(normalizedName) });
        }
        catch (Exception ex)
        {
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "skill failed MCP Skills validation: " + ex.Message);
        }

        lock (_gate)
        {
            var skillDir = ResolveSkillDir(normalizedName);
            if (skillDir == null)
                return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "resolved skill path escapes the skills root.");
            var filePath = Path.Combine(skillDir, SkillsProtocol.SkillFileName);
            if (ReparseError(filePath) != null)
                return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, ReparsePointMessage);
            if (System.IO.Directory.Exists(filePath))
                return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "skill target path is a directory.");

            var existed = File.Exists(filePath);
            if (existed && !overwrite)
                return UserSkillResult.Fail(InventorErrorCodes.CONFLICT, $"user skill '{normalizedName}' already exists. Pass overwrite=true to update it.");
            if (!existed && ListAll().Count >= MaxUserSkills)
                return UserSkillResult.Fail(InventorErrorCodes.LIMIT_EXCEEDED, $"maximum of {MaxUserSkills} user skills reached. Delete an unused skill first.");

            System.IO.Directory.CreateDirectory(skillDir);
            WriteAtomically(filePath, Utf8NoBom.GetBytes(canonical));

            var saved = new UserSkillRecord(normalizedName, BuildSkillUri(normalizedName), cleanDescription, body, filePath,
                byteCount, ComputeSha256Hex(canonical), new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero));
            return UserSkillResult.Success(existed ? "updated" : "created", saved);
        }
    }

    internal UserSkillResult Delete(string? nameOrUri)
    {
        if (string.IsNullOrWhiteSpace(nameOrUri))
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "skill name is required.");
        var trimmed = nameOrUri.Trim();
        if (IsBuiltInQuery(trimmed))
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, $"built-in skill '{trimmed}' cannot be deleted.");
        if (!TryValidateName(ExtractNameFromUriOrRaw(trimmed), out var normalizedName, out var nameError))
            return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, nameError);

        lock (_gate)
        {
            var skillDir = ResolveSkillDir(normalizedName);
            if (skillDir == null)
                return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, "resolved skill path escapes the skills root.");
            var filePath = Path.Combine(skillDir, SkillsProtocol.SkillFileName);
            if (ReparseError(filePath) != null)
                return UserSkillResult.Fail(InventorErrorCodes.INVALID_ARGUMENT, ReparsePointMessage);
            if (System.IO.Directory.Exists(filePath) || !File.Exists(filePath))
                return UserSkillResult.Fail(InventorErrorCodes.NOT_FOUND, $"user skill '{normalizedName}' does not exist.");

            File.Delete(filePath);
            try
            {
                if (System.IO.Directory.Exists(skillDir) && !System.IO.Directory.EnumerateFileSystemEntries(skillDir).Any())
                    System.IO.Directory.Delete(skillDir, recursive: false);
            }
            catch { /* An emptied folder that cannot be removed is harmless: it holds no SKILL.md. */ }

            return UserSkillResult.Success("deleted",
                new UserSkillRecord(normalizedName, BuildSkillUri(normalizedName), "", "", filePath, 0, "", DateTimeOffset.UtcNow));
        }
    }

    internal static string BuildCanonicalMarkdown(string name, string description, string body)
    {
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("name: ").Append(name).Append('\n');
        sb.Append("description: ").Append(JsonConvert.ToString(description)).Append('\n');
        sb.Append("---\n\n");
        sb.Append(NormalizeLf(body).TrimEnd());
        sb.Append('\n');
        return sb.ToString();
    }

    private bool TryLoad(string folderName, out UserSkillRecord record)
    {
        record = null!;
        var skillDir = ResolveSkillDir(folderName);
        if (skillDir == null) return false;
        var filePath = Path.Combine(skillDir, SkillsProtocol.SkillFileName);
        if (ReparseError(filePath) != null || System.IO.Directory.Exists(filePath) || !File.Exists(filePath))
            return false;

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length <= 0 || info.Length > MaxSkillFileBytes) return false;
            var raw = File.ReadAllText(filePath, Encoding.UTF8);
            if (raw.IndexOf('\0') >= 0) return false;
            if (!TryParseSkillFile(NormalizeLf(raw), folderName, out var description, out var body)) return false;

            var canonical = BuildCanonicalMarkdown(folderName, description, body);
            var bytes = Utf8NoBom.GetByteCount(canonical);
            if (bytes > MaxSkillFileBytes) return false;
            record = new UserSkillRecord(folderName, BuildSkillUri(folderName), description, body, filePath, bytes,
                ComputeSha256Hex(canonical), new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
            return true;
        }
        catch
        {
            return false; // unreadable or vanished while listing: not served
        }
    }

    // A stored SKILL.md: frontmatter with a description (and a name that matches the folder, when given), then a body.
    // A file that sets required_toolsets is not served: ipt-mcp user skills do not carry that setting.
    private static bool TryParseSkillFile(string normalizedLf, string expectedName, out string description, out string body)
    {
        description = "";
        body = "";
        if (!normalizedLf.StartsWith("---\n", StringComparison.Ordinal)) return false;
        var close = normalizedLf.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (close < 0) return false;

        var rawBody = normalizedLf.Substring(close + 5).Trim();
        if (rawBody.Length == 0) return false;
        ReadFrontmatterKeys(normalizedLf.Substring(4, close - 4), out var parsedName, out var parsedDesc, out var parsedToolsets);
        if (!string.IsNullOrEmpty(parsedName) && !string.Equals(parsedName, expectedName, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(parsedToolsets)) return false;
        var cleanDesc = NormalizeSingleLine(parsedDesc);
        if (cleanDesc.Length == 0 || cleanDesc.Length > MaxDescriptionLength) return false;

        description = cleanDesc;
        body = rawBody;
        return true;
    }

    // Content pasted from a SKILL.md may start with its own frontmatter. Strip it only when it is one (it sets name,
    // description or required_toolsets); content that merely opens with a Markdown rule (---) stays whole. A setting the
    // call does not carry is refused, never dropped (rvt-mcp rule): the name must match, and required_toolsets, which
    // ipt-mcp user skills do not support, must be removed. The description argument always wins.
    private static bool TryStripPastedFrontmatter(string normalizedLf, string name, out string body, out string error)
    {
        body = normalizedLf;
        error = "";
        if (!normalizedLf.StartsWith("---\n", StringComparison.Ordinal)) return true;
        var close = normalizedLf.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (close < 0) return true;
        if (!ReadFrontmatterKeys(normalizedLf.Substring(4, close - 4), out var declaredName, out _, out var declaredToolsets))
            return true;

        if (!string.IsNullOrEmpty(declaredName) && !string.Equals(declaredName, name, StringComparison.OrdinalIgnoreCase))
        {
            error = "the name in the content's frontmatter does not match name. Remove the frontmatter or use the same name.";
            return false;
        }
        if (!string.IsNullOrWhiteSpace(declaredToolsets))
        {
            error = "the content's frontmatter sets required_toolsets, which ipt-mcp user skills do not support. Remove it from the content.";
            return false;
        }
        body = normalizedLf.Substring(close + 5);
        return true;
    }

    /// <summary>Reads name, description and required_toolsets from a frontmatter block; true when any of them is present.</summary>
    private static bool ReadFrontmatterKeys(string header, out string? name, out string? description, out string? requiredToolsets)
    {
        name = null;
        description = null;
        requiredToolsets = null;
        var found = false;
        foreach (var rawLine in header.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line.Substring(0, colon).Trim();
            var value = UnquoteYamlScalar(line.Substring(colon + 1).Trim());
            if (string.Equals(key, "name", StringComparison.OrdinalIgnoreCase)) name = value;
            else if (string.Equals(key, "description", StringComparison.OrdinalIgnoreCase)) description = value;
            else if (string.Equals(key, "required_toolsets", StringComparison.OrdinalIgnoreCase)) requiredToolsets = value;
            else continue;
            found = true;
        }
        return found;
    }

    private static string UnquoteYamlScalar(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            try { return JsonConvert.DeserializeObject<string>(value) ?? string.Empty; }
            catch { return value.Substring(1, value.Length - 2); }
        }
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value.Substring(1, value.Length - 2).Replace("''", "'");
        return value;
    }

    private string? ResolveSkillDir(string normalizedName)
    {
        var rootWithSep = Directory.EndsWith(Path.DirectorySeparatorChar) ? Directory : Directory + Path.DirectorySeparatorChar;
        var fullChild = Path.GetFullPath(Path.Combine(Directory, normalizedName));
        return fullChild.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) ? fullChild : null;
    }

    // Refuses a symlink, junction or other non-cloud reparse point on the path or any parent folder; a missing
    // leaf is fine. Fails closed when a parent cannot be inspected.
    private static string? ReparseError(string path) => ExportPathPolicy.ValidateNoAdsOrReparsePoint(path, "skill path");

    // Family file-swap pattern (ReportStore): flushed temp file, then Replace/Move retried on a transient share or access error.
    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(true);
            }
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    break;
                }
                catch (IOException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
                catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(attempt * 10); }
            }
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string? ExtractNameFromUriOrRaw(string raw)
        => raw.StartsWith("skill://", StringComparison.OrdinalIgnoreCase) ? ExtractNameFromUri(raw) : raw;

    private static string? ExtractNameFromUri(string uri)
    {
        const string prefix = "skill://";
        const string suffix = "/SKILL.md";
        if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !uri.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            || uri.Length < prefix.Length + suffix.Length)
            return null;
        var middle = uri.Substring(prefix.Length, uri.Length - prefix.Length - suffix.Length);
        return middle.IndexOf('/') >= 0 ? null : middle;
    }

    private static string NormalizeLf(string? text) => (text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");

    private static string NormalizeSingleLine(string? text)
        => string.IsNullOrWhiteSpace(text) ? string.Empty : Regex.Replace(text.Trim(), "\\s+", " ");

    private static string ComputeSha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(text))).ToLowerInvariant();
}
#pragma warning restore MCPEXP005
