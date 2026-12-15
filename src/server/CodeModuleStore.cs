using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Saved <c>send_code</c> helper modules (S2): C# declarations stored once and compiled in front of
/// a script with <c>inventor_send_code(modules: [...])</c>, so recurring helpers are not re-sent on
/// every call. Lives server-side under <c>%LOCALAPPDATA%\Bimwright\ipt-mcp\modules\</c>: one
/// <c>&lt;name&gt;.csx</c> per module plus <c>index.json</c> (hash, description, requires, signatures).
/// A module may <c>require</c> other modules; <see cref="Resolve"/> expands them transitively,
/// dependencies first.
/// </summary>
public sealed class CodeModuleStore
{
    public const int MaxModuleBytes = 64 * 1024;
    public const int MaxModules = 200;

    private readonly string _dir;
    private readonly object _gate = new();

    public CodeModuleStore() : this(DefaultDirectory) { }

    public CodeModuleStore(string directory) => _dir = directory;

    public static string DefaultDirectory => Path.Combine(
        ServerLayout.ForCurrentUser().DataRoot, "modules");

    public string Directory => _dir;

    public sealed class Entry
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("hash")] public string Hash { get; set; } = "";
        [JsonProperty("description")] public string? Description { get; set; }
        [JsonProperty("requires")] public List<string> Requires { get; set; } = new();
        [JsonProperty("bytes")] public int Bytes { get; set; }
        [JsonProperty("saved_utc")] public string SavedUtc { get; set; } = "";
        [JsonProperty("signatures")] public JToken? Signatures { get; set; }
    }

    public static string? ValidateName(string? name)
        => SendCodeSource.IsValidModuleName(name)
            ? null
            : "module name must match [a-z][a-z0-9_]{0,63} (lower-case letters, digits, underscore) and cannot be a reserved device name";

    /// <summary>
    /// Optional compare-and-swap token for save/delete (Q9 9.2, rvt-mcp parity): the module's current
    /// <c>hash</c> as <c>inventor_list_code_modules</c> shows it. Null means omitted (plain behaviour);
    /// otherwise it must be 16 hex characters and is returned lower-case.
    /// </summary>
    public static bool TryNormalizeExpectedHash(string? hash, out string? normalized, out string? error)
    {
        normalized = null;
        error = null;
        if (hash is null) return true;
        if (!System.Text.RegularExpressions.Regex.IsMatch(hash, "\\A[0-9a-fA-F]{16}\\z"))
        {
            error = "expected_hash must be the module's current hash from inventor_list_code_modules (16 hex characters)";
            return false;
        }
        normalized = hash.ToLowerInvariant();
        return true;
    }

    /// <summary>The stored module does not match expected_hash; nothing was changed.</summary>
    public sealed class ConflictException : InvalidOperationException
    {
        public ConflictException(string name)
            : base($"module '{name}' does not match expected_hash; nothing was changed. List it with inventor_list_code_modules, review the current module, then retry with its hash.")
            => Name = name;

        public string Name { get; }
    }

    /// <summary>Throws <see cref="ConflictException"/> unless <paramref name="expectedHash"/> is null or equals the stored hash (a missing module never matches).</summary>
    public void CheckExpectedHash(string name, string? expectedHash)
    {
        if (expectedHash is null) return;
        lock (_gate) CheckExpectedHash(ReadIndex(), name, expectedHash);
    }

    private static void CheckExpectedHash(Dictionary<string, Entry> index, string name, string? expectedHash)
    {
        if (expectedHash is null) return;
        if (!index.TryGetValue(name, out var current) || !string.Equals(current.Hash, expectedHash, StringComparison.Ordinal))
            throw new ConflictException(name);
    }

    public IReadOnlyList<Entry> List()
    {
        lock (_gate) return ReadIndex().Values.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    public bool TryGet(string name, out Entry entry, out string code)
    {
        lock (_gate)
        {
            code = "";
            if (!ReadIndex().TryGetValue(name, out entry!)) return false;
            var file = Path.Combine(_dir, name + ".csx");
            if (!File.Exists(file)) return false;
            code = File.ReadAllText(file, Encoding.UTF8);
            return true;
        }
    }

    /// <param name="expectedHash">Normalized expected_hash, or null for a plain save. Checked under the store lock right
    /// before writing, so a module changed while the add-in compiled the candidate is not overwritten.</param>
    public Entry Save(string name, string code, string? description, IReadOnlyList<string> requires, JToken? signatures,
        string? expectedHash = null)
    {
        var nameError = ValidateName(name);
        if (nameError != null) throw new ArgumentException(nameError, nameof(name));
        var privacyError = ValidateSourceForPersistence(code) ?? ValidateSourceForPersistence(description ?? "");
        if (privacyError != null) throw new ArgumentException(privacyError, nameof(code));
        lock (_gate)
        {
            var index = ReadIndex();
            CheckExpectedHash(index, name, expectedHash);
            if (!index.ContainsKey(name) && index.Count >= MaxModules)
                throw new InvalidOperationException($"module store is full ({MaxModules} modules); delete unused modules first");
            System.IO.Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, name + ".csx"), code, new UTF8Encoding(false));
            var entry = new Entry
            {
                Name = name,
                Hash = SendCodeSource.Hash(code),
                Description = string.IsNullOrWhiteSpace(description) ? null : description!.Trim(),
                Requires = requires.ToList(),
                Bytes = Encoding.UTF8.GetByteCount(code),
                SavedUtc = DateTime.UtcNow.ToString("o"),
                Signatures = signatures,
            };
            index[name] = entry;
            WriteIndex(index);
            return entry;
        }
    }

    private static readonly Regex[] PersistenceCredentialPatterns =
    {
        new(@"\bsk-[A-Za-z0-9_\-]{10,}", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"-----BEGIN (?:[A-Z0-9]+ )?PRIVATE KEY-----", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"(?i)\bbearer\s+[A-Za-z0-9_\-\.=]+", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"(?i)""(?:authorization|api[_\-]?key|password|passwd|auth[_\-]?token|token|access[_\-]?token|refresh[_\-]?token|id[_\-]?token|secret|client[_\-]?secret)""\s*:\s*""(?:\\.|[^""\\\r\n])+""", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"(?i)\b(?:auth[_\-]?token|access[_\-]?token|refresh[_\-]?token|id[_\-]?token|client[_\-]?secret|api[_\-]?key|apikey)\b(?::(?!:)[ \t]*|=(?!=))[^\s,&;'""()\[\]{}<>\\]+", RegexOptions.Compiled | RegexOptions.CultureInvariant),
    };

    private static readonly Regex PersistenceCredentialAssignment = new(
        @"(?i)\b(?:password|passwd|api[_\-]?key|apikey|auth[_\-]?token|access[_\-]?token|refresh[_\-]?token|id[_\-]?token|client[_\-]?secret|authorization)\b\s*=\s*@?(?:""""[^""\r\n]+""""|""[^""\r\n]+""|'[^'\r\n]+')",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Rejects credential-like literals before persisting code modules (rvt-mcp / dwg-mcp / nwd-mcp parity).
    /// Decoupled from <see cref="Bimwright.Ipt.Shared.Security.SecretMasker"/>'s 24-character long-token heuristic
    /// so ordinary Inventor/.NET type names remain storable while SecretMasker stays unchanged for logs/journals.
    /// </summary>
    public static string? ValidateSourceForPersistence(string code)
    {
        if (string.IsNullOrEmpty(code)) return null;
        var unescapedQuotes = code.Replace("\\\"", "\"");
        var policyText = unescapedQuotes.Replace("\"\"", "\"");
        if (PersistenceCredentialPatterns.Any(p => p.IsMatch(policyText))
            || PersistenceCredentialAssignment.IsMatch(code)
            || PersistenceCredentialAssignment.IsMatch(unescapedQuotes))
        {
            return "Code modules cannot persist credential-like values; remove embedded credentials before saving.";
        }
        return null;
    }

    /// <param name="expectedHash">Normalized expected_hash, or null for a plain delete. A mismatch (or a missing module)
    /// throws <see cref="ConflictException"/> before the dependents check, as rvt-mcp does.</param>
    public bool Delete(string name, out string? blockedBy, string? expectedHash = null)
    {
        lock (_gate)
        {
            blockedBy = null;
            var index = ReadIndex();
            CheckExpectedHash(index, name, expectedHash);
            if (!index.ContainsKey(name)) return false;
            var dependents = index.Values.Where(e => e.Requires.Contains(name, StringComparer.Ordinal)).Select(e => e.Name).ToList();
            if (dependents.Count > 0)
            {
                blockedBy = string.Join(", ", dependents);
                return false;
            }
            index.Remove(name);
            WriteIndex(index);
            try { File.Delete(Path.Combine(_dir, name + ".csx")); } catch { }
            return true;
        }
    }

    /// <summary>
    /// Expands <paramref name="names"/> plus their <c>requires</c>, dependencies first, each once.
    /// <paramref name="extra"/> (name → (code, requires)) injects a not-yet-saved module (save-time dry compile).
    /// </summary>
    public bool Resolve(IEnumerable<string> names, out List<(string Name, string Code)> ordered, out string? error,
        (string Name, string Code, IReadOnlyList<string> Requires)? extra = null)
    {
        ordered = new List<(string, string)>();
        error = null;
        var done = new HashSet<string>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string, string)>();
        string? err = null;

        bool Visit(string n)
        {
            if (done.Contains(n)) return true;
            if (!visiting.Add(n)) { err = "module dependency cycle at " + n; return false; }
            string code;
            IReadOnlyList<string> reqs;
            if (extra is { } x && x.Name == n)
            {
                code = x.Code;
                reqs = x.Requires;
            }
            else if (TryGet(n, out var entry, out var saved))
            {
                code = saved;
                reqs = entry.Requires;
            }
            else
            {
                var known = List().Select(e => e.Name).ToList();
                err = $"unknown code module '{n}'. Saved modules: " + (known.Count == 0 ? "(none)" : string.Join(", ", known));
                return false;
            }
            foreach (var r in reqs)
                if (!Visit(r)) return false;
            visiting.Remove(n);
            done.Add(n);
            result.Add((n, code));
            return true;
        }

        foreach (var n in names)
        {
            var nameError = ValidateName(n);
            if (nameError != null) { error = nameError + $" (got '{n}')"; return false; }
            if (!Visit(n)) { error = err; return false; }
        }
        ordered = result;
        return true;
    }

    private Dictionary<string, Entry> ReadIndex()
    {
        var file = Path.Combine(_dir, "index.json");
        if (!File.Exists(file)) return new Dictionary<string, Entry>(StringComparer.Ordinal);
        try
        {
            var list = JsonConvert.DeserializeObject<List<Entry>>(File.ReadAllText(file, Encoding.UTF8)) ?? new List<Entry>();
            return list.Where(e => ValidateName(e.Name) == null)
                       .GroupBy(e => e.Name, StringComparer.Ordinal)
                       .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, Entry>(StringComparer.Ordinal);
        }
    }

    private void WriteIndex(Dictionary<string, Entry> index)
    {
        System.IO.Directory.CreateDirectory(_dir);
        var tmp = Path.Combine(_dir, "index.json.tmp");
        File.WriteAllText(tmp, JsonConvert.SerializeObject(index.Values.OrderBy(e => e.Name, StringComparer.Ordinal), Formatting.Indented),
            new UTF8Encoding(false));
        File.Copy(tmp, Path.Combine(_dir, "index.json"), overwrite: true);
        File.Delete(tmp);
    }
}
