using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Bimwright.Ipt.Shared.Plugin;

/// <summary>
/// .NET Framework add-ins (Inventor 2022-2024): Inventor applies no binding redirects for the script
/// engine's dependencies, and an add-in's own .config is ignored. System.Memory asks for
/// System.Runtime.CompilerServices.Unsafe 4.0.4.1 while the add-in ships 6.0.0.0, so the bind fails
/// unless Inventor happens to provide 4.0.4.1, and the first Roslyn parse throws
/// TypeInitializationException (PerTypeValues`1). When such a bind fails, load the add-in's own copy,
/// provided it is the same assembly at the requested version or newer (same fix as dwg-mcp#37).
/// Host-free, so tests can call <see cref="FindCopy"/>.
/// </summary>
internal static class PrivateDependencyResolver
{
    // Roslyn's net48 runtime dependency set as shipped next to the add-in.
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "System.Buffers", "System.Collections.Immutable", "System.Memory", "System.Numerics.Vectors",
        "System.Reflection.Metadata", "System.Runtime.CompilerServices.Unsafe",
        "System.Text.Encoding.CodePages", "System.Threading.Tasks.Extensions"
    };

    private static readonly object Gate = new();
    private static string? _directory;

    internal static void Register(string? directory)
    {
        lock (Gate)
        {
            if (_directory != null || string.IsNullOrEmpty(directory)) return;
            _directory = directory;
            AppDomain.CurrentDomain.AssemblyResolve += OnResolve;
        }
    }

    private static Assembly? OnResolve(object? sender, ResolveEventArgs args)
    {
        var path = FindCopy(_directory, args.Name, AssemblyName.GetAssemblyName);
        return path == null ? null : Assembly.LoadFrom(path);
    }

    /// <summary>The add-in's copy that can satisfy <paramref name="requestedName"/>, or null.</summary>
    internal static string? FindCopy(string? directory, string? requestedName, Func<string, AssemblyName> readName)
    {
        if (string.IsNullOrEmpty(directory) || string.IsNullOrEmpty(requestedName)) return null;
        AssemblyName requested;
        try { requested = new AssemblyName(requestedName); }
        catch (Exception ex) when (ex is ArgumentException || ex is FileLoadException) { return null; }
        if (requested.Name == null || !Names.Contains(requested.Name)) return null;

        var path = Path.Combine(directory, requested.Name + ".dll");
        if (!File.Exists(path)) return null;
        AssemblyName candidate;
        try { candidate = readName(path); }
        catch (Exception ex) when (ex is BadImageFormatException || ex is FileLoadException || ex is IOException) { return null; }

        if (!string.Equals(candidate.Name, requested.Name, StringComparison.OrdinalIgnoreCase)) return null;
        if (!SameToken(requested.GetPublicKeyToken(), candidate.GetPublicKeyToken())) return null;
        if (requested.Version != null && candidate.Version != null && candidate.Version < requested.Version) return null;
        return path;
    }

    // A request without a token accepts any copy; a strong-named request needs the same token.
    private static bool SameToken(byte[]? requested, byte[]? candidate)
    {
        if (requested == null || requested.Length == 0) return true;
        if (candidate == null || candidate.Length != requested.Length) return false;
        for (var i = 0; i < requested.Length; i++)
            if (requested[i] != candidate[i]) return false;
        return true;
    }
}
