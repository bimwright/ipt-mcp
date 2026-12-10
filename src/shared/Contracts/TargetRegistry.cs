using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Bimwright.Ipt.Shared.Security;
using Newtonsoft.Json;

namespace Bimwright.Ipt.Shared.Contracts;

public sealed class TargetRegistry
{
    internal const int DescriptorLockTimeoutMs = 2000;

    private readonly string _dir;
    private readonly TimeSpan _maxAge;
    public TargetRegistry(string directory, int maxAgeSeconds = 120)
    { _dir = directory; _maxAge = TimeSpan.FromSeconds(maxAgeSeconds); }

    /// <summary>Per-session Local\ mutex name shared by descriptor readers and writers for one directory.</summary>
    internal static string DirectoryMutexName(string directory)
    {
        var full = Path.GetFullPath(directory);
        var root = Path.GetPathRoot(full);
        if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.DirectorySeparatorChar == '\\') full = full.ToUpperInvariant();
        return (Path.DirectorySeparatorChar == '\\' ? @"Local\" : "")
            + "Bimwright.Ipt.DescriptorDir." + BakeRedactor.HashBody(full);
    }

    internal static T WithDirectoryLock<T>(string directory, Func<T> action, int timeoutMs = DescriptorLockTimeoutMs)
    {
        using var mutex = new Mutex(false, DirectoryMutexName(directory));
        var held = false;
        try
        {
            try { held = mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { held = true; }
            if (!held) throw new IOException("Descriptor ownership lock timed out.");
            return action();
        }
        finally
        {
            if (held) mutex.ReleaseMutex();
        }
    }

    internal static string? ReadSnapshotText(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 1024 * 1024) return null;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public IReadOnlyList<TargetDescriptor> List()
    {
        if (!Directory.Exists(_dir)) return Array.Empty<TargetDescriptor>();

        // Snapshot descriptor JSON bytes under the shared directory mutex so concurrent File.Replace
        // swaps never cause sharing violations or ReplaceFileW directory-enumeration visibility gaps.
        // JSON parsing and OS process probes happen outside the lock.
        List<(string File, string Text)> snapshots;
        try
        {
            snapshots = WithDirectoryLock(_dir, ReadSnapshotsCore, DescriptorLockTimeoutMs);
        }
        catch (UnauthorizedAccessException) { throw; }
        catch (IOException)
        {
            snapshots = ReadSnapshotsCore();
        }

        var now = DateTimeOffset.UtcNow;
        var live = new List<TargetDescriptor>();
        foreach (var (file, text) in snapshots)
        {
            TargetDescriptor? d;
            try { d = JsonConvert.DeserializeObject<TargetDescriptor>(text); }
            catch { continue; }
            if (d is null) continue;
            if (!string.Equals(d.HostApp, "Inventor", StringComparison.OrdinalIgnoreCase)) continue;
            if (d.InventorYear is < 2022 or > 2027) continue;
            if (now - d.LastHeartbeatUtc > _maxAge) { DeleteIfUnchanged(file, d.AuthToken, d.LastHeartbeatUtc); continue; }
            if (!IsProcessAlive(d.ProcessId, d.ProcessStartUtc)) { DeleteIfUnchanged(file, d.AuthToken, d.LastHeartbeatUtc); continue; }
            live.Add(d);
        }
        return live.OrderByDescending(x => x.LastHeartbeatUtc).ToList();
    }

    private List<(string File, string Text)> ReadSnapshotsCore()
    {
        var items = new List<(string File, string Text)>();
        if (!Directory.Exists(_dir)) return items;
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var text = ReadSnapshotText(file);
                if (text != null) items.Add((file, text));
            }
            catch (UnauthorizedAccessException) { throw; }
            catch { /* transient per-file read error: skip */ }
        }
        return items;
    }

    /// <summary>
    /// Alive, and the same process when the descriptor names its start time (FC-TGT-04): Windows reuses pids,
    /// so a descriptor whose pid now belongs to a later process is stale.
    /// </summary>
    private static bool IsProcessAlive(int pid, DateTimeOffset? startUtc)
    {
        if (pid <= 0) return false;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            if (startUtc is not { } expected) return true;
            try { return Math.Abs((p.StartTime.ToUniversalTime() - expected.UtcDateTime).TotalSeconds) < 1; }
            catch { return true; }   // start time unreadable (access denied): keep the pid-only check
        }
        catch { return false; }
    }

    private void DeleteIfUnchanged(string path, string? expectedToken, DateTimeOffset expectedHeartbeat)
    {
        try
        {
            WithDirectoryLock(_dir, () =>
            {
                var currentText = ReadSnapshotText(path);
                if (currentText == null) return true;
                var current = JsonConvert.DeserializeObject<TargetDescriptor>(currentText);
                if (current != null &&
                    string.Equals(current.AuthToken, expectedToken, StringComparison.Ordinal) &&
                    current.LastHeartbeatUtc == expectedHeartbeat)
                {
                    File.Delete(path);
                }
                return true;
            }, DescriptorLockTimeoutMs);
        }
        catch { }
    }
}
