using System;
using System.Collections.Generic;

namespace Bimwright.Ipt.Shared.Infrastructure;

/// <summary>
/// Lifetime ids for open Inventor documents (family contract FC-DOC-01). The key is the document's
/// InternalName plus its full file name (<see cref="Key"/>); <see cref="Forget"/> runs when Inventor
/// closes it and <see cref="HandleSaveTransition"/> drops stale pre-SaveAs keys, so reopening an old
/// file path gets a fresh id and closed/replaced pins never linger as open.
/// </summary>
public sealed class DocumentIdTable
{
    public static DocumentIdTable Shared { get; } = new();

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);

    /// <summary>
    /// InternalName alone is not unique: a file copied outside Inventor (a checkpoint restore, an Explorer copy)
    /// keeps it, and both copies can be open at once. The path tells them apart. Save-As changes the key, so
    /// save_document repins (DocumentTargetPolicy.Repin) and OnSaveDocument forgets the superseded key.
    /// </summary>
    public static string Key(string internalName, string? fullFileName)
        => internalName + "|" + (fullFileName ?? "").ToUpperInvariant();

    /// <summary>
    /// True when two non-empty keys produced by <see cref="Key"/> refer to the same open document.
    /// Returns <c>false</c> when either key is null or empty so unreadable COM metadata never matches.
    /// </summary>
    public static bool AreSameDocumentKeys(string? keyA, string? keyB)
        => !string.IsNullOrEmpty(keyA) && string.Equals(keyA, keyB, StringComparison.Ordinal);

    public string IdFor(string key)
    {
        lock (_gate)
        {
            if (!_ids.TryGetValue(key, out var id))
                _ids[key] = id = "doc-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            return id;
        }
    }

    /// <summary>True while the document that got <paramref name="id"/> is open (its id is dropped on close).</summary>
    public bool IsOpen(string id)
    {
        lock (_gate) return _ids.ContainsValue(id);
    }

    /// <summary>
    /// Handles a document save key transition (such as Save As changing a document's path).
    /// Forgets <paramref name="beforeKey"/> when it differs from <paramref name="afterKey"/>,
    /// unless another currently open document in <paramref name="stillOpenKeys"/> still uses
    /// <paramref name="beforeKey"/>. Returns <c>true</c> if <paramref name="beforeKey"/> was removed.
    /// </summary>
    public bool HandleSaveTransition(string? beforeKey, string? afterKey, IEnumerable<string?>? stillOpenKeys = null)
    {
        if (string.IsNullOrEmpty(beforeKey) || string.IsNullOrEmpty(afterKey)) return false;
        if (string.Equals(beforeKey, afterKey, StringComparison.Ordinal)) return false;
        if (stillOpenKeys != null)
        {
            foreach (var openKey in stillOpenKeys)
            {
                if (string.Equals(openKey, beforeKey, StringComparison.Ordinal))
                    return false;
            }
        }
        lock (_gate) return _ids.Remove(beforeKey!);
    }

    public void Forget(string key)
    {
        lock (_gate) _ids.Remove(key);
    }
}
