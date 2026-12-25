using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Transport;

namespace Bimwright.Ipt.Tests;

/// <summary>
/// <see cref="TargetRegistry.List"/> reads descriptor JSON from a directory and returns
/// only live Inventor targets: it drops descriptors with a dead process id, a stale
/// heartbeat, a non-Inventor host, or an out-of-range year, and keeps live ones.
/// </summary>
public sealed class TargetRegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "inv-reg-" + Guid.NewGuid().ToString("N"));

    public TargetRegistryTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { /* best effort */ } }

    private void WriteDescriptor(string name, int year, int pid, string host, DateTimeOffset heartbeat,
                                 string transport = "tcp")
        => File.WriteAllText(Path.Combine(_dir, name), $$"""
        {
          "target_id": "inventor-{{year}}-{{pid}}",
          "inventor_year": {{year}},
          "process_id": {{pid}},
          "host_app": "{{host}}",
          "transport": "{{transport}}",
          "port": 49500,
          "pipe_name": null,
          "auth_token": "secret-token",
          "document_title": "sample.ipt",
          "last_heartbeat_utc": "{{heartbeat.UtcDateTime:O}}"
        }
        """);

    private static int AliveProcessId() => System.Diagnostics.Process.GetCurrentProcess().Id;

    // A pid that is essentially never a running process.
    private const int DeadProcessId = 0x7FFFFFFE;

    [Fact]
    public void A_reused_pid_with_another_start_time_is_stale_FC_TGT_04()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var started = new DateTimeOffset(self.StartTime.ToUniversalTime());
        void Write(string name, DateTimeOffset start)
        {
            var path = Path.Combine(_dir, name);
            WriteDescriptor(name, 2027, self.Id, "Inventor", DateTimeOffset.UtcNow);
            File.WriteAllText(path, File.ReadAllText(path).Replace("\"last_heartbeat_utc\"",
                $"\"process_start_utc\": \"{start.UtcDateTime:O}\", \"last_heartbeat_utc\""));
        }

        Write("same.json", started);
        var live = Assert.Single(new TargetRegistry(_dir).List());
        Assert.Equal(started, live.ProcessStartUtc);

        Write("same.json", started.AddHours(-3));   // this pid belonged to an earlier process
        Assert.Empty(new TargetRegistry(_dir).List());
        Assert.False(File.Exists(Path.Combine(_dir, "same.json")));
    }

    [Fact]
    public void IgnoresDeadProcess()
    {
        WriteDescriptor("dead.json", 2025, DeadProcessId, "Inventor", DateTimeOffset.UtcNow);
        Assert.Empty(new TargetRegistry(_dir).List());
    }

    [Fact]
    public void IgnoresStaleHeartbeat()
    {
        WriteDescriptor("stale.json", 2025, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow.AddSeconds(-300));
        Assert.Empty(new TargetRegistry(_dir).List());
    }

    [Fact]
    public void IgnoresNonInventorHost()
    {
        WriteDescriptor("revit.json", 2025, AliveProcessId(), "Revit", DateTimeOffset.UtcNow);
        Assert.Empty(new TargetRegistry(_dir).List());
    }

    [Fact]
    public void IgnoresOutOfRangeYear()
    {
        WriteDescriptor("old.json", 2019, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow);
        Assert.Empty(new TargetRegistry(_dir).List());
    }

    [Fact]
    public void ReturnsLiveInventorTarget()
    {
        WriteDescriptor("live.json", 2026, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow);
        var list = new TargetRegistry(_dir).List();
        Assert.Single(list);
        Assert.Equal(2026, list[0].InventorYear);
        Assert.Equal("Inventor", list[0].HostApp);
    }

    [Fact]
    public void DropsDeadAndStaleButKeepsLive_inOneDirectory()
    {
        WriteDescriptor("dead.json", 2025, DeadProcessId, "Inventor", DateTimeOffset.UtcNow);
        WriteDescriptor("stale.json", 2024, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow.AddSeconds(-300));
        WriteDescriptor("live.json", 2027, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow, transport: "pipe");

        var list = new TargetRegistry(_dir).List();

        Assert.Single(list);
        Assert.Equal(2027, list[0].InventorYear);
        Assert.Equal("pipe", list[0].Transport);
    }

    [Fact]
    public void RemovesDeadAndStaleDescriptorFiles()
    {
        var dead = Path.Combine(_dir, "dead.json");
        var stale = Path.Combine(_dir, "stale.json");
        var live = Path.Combine(_dir, "live.json");
        WriteDescriptor("dead.json", 2025, DeadProcessId, "Inventor", DateTimeOffset.UtcNow);
        WriteDescriptor("stale.json", 2025, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow.AddSeconds(-300));
        WriteDescriptor("live.json", 2025, AliveProcessId(), "Inventor", DateTimeOffset.UtcNow);

        var list = new TargetRegistry(_dir).List();

        Assert.Single(list);
        Assert.False(File.Exists(dead));
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(live));
    }

    [Fact]
    public void Toast_config_file_in_the_descriptor_dir_is_ignored_and_kept()
    {
        // iptmcp.config.json shares %LOCALAPPDATA%\Bimwright\ipt-mcp with the descriptors (*.json scan).
        var cfg = Path.Combine(_dir, "iptmcp.config.json");
        File.WriteAllText(cfg, """{ "enableToast": false, "toastTheme": "auto" }""");

        Assert.Empty(new TargetRegistry(_dir).List());
        Assert.True(File.Exists(cfg));
    }

    [Fact]
    public async Task Concurrent_16_readers_and_continuous_writer_never_observe_empty_target_list()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        var descriptor = new TargetDescriptor
        {
            TargetId = $"inventor-2027-{self.Id}",
            InventorYear = 2027,
            ProcessId = self.Id,
            ProcessStartUtc = self.StartTime.ToUniversalTime(),
            HostApp = "Inventor",
            Transport = "pipe",
            PipeName = "BimwrightInventor-" + self.Id,
            AuthToken = "concurrency-token",
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };

        using var writer = new TargetDescriptorWriter(_dir, descriptor);
        writer.Start("Model.ipt", @"C:\work\Model.ipt", heartbeatMs: Timeout.Infinite);

        var stop = 0;
        var writes = 0;
        var reads = 0;
        var empties = 0;
        var errors = new ConcurrentBag<Exception>();
        using var running = new CountdownEvent(1 + 16);

        // Every loop holds its thread until the end, so each gets its own. On the thread pool of a 4-core CI
        // runner only 4 or 5 of the 17 ran: the writer could miss the whole run, and most readers never read.
        static Task OnOwnThread(Action loop)
            => Task.Factory.StartNew(loop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        var writerTask = OnOwnThread(() =>
        {
            running.Signal();
            try
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    writer.WriteOnce();
                    Interlocked.Increment(ref writes);
                }
            }
            catch (Exception ex) { errors.Add(ex); }
        });

        var readerTasks = Enumerable.Range(0, 16).Select(_ => OnOwnThread(() =>
        {
            running.Signal();
            var registry = new TargetRegistry(_dir);
            try
            {
                while (Volatile.Read(ref stop) == 0)
                {
                    var targets = registry.List();
                    Interlocked.Increment(ref reads);
                    if (targets.Count == 0)
                        Interlocked.Increment(ref empties);
                }
            }
            catch (Exception ex) { errors.Add(ex); }
        })).ToArray();

        var allRan = running.Wait(TimeSpan.FromSeconds(10));
        await Task.Delay(1200);
        Volatile.Write(ref stop, 1);
        await Task.WhenAll(readerTasks.Append(writerTask));

        Assert.True(allRan, "The writer and all 16 readers must run at the same time.");
        Assert.Empty(errors);
        Assert.True(writes > 5, $"Expected continuous writes, saw {writes}");
        Assert.True(reads > 50, $"Expected concurrent reads, saw {reads}");
        Assert.Equal(0, empties);

        if (OperatingSystem.IsWindows())
        {
            var acl = new FileInfo(writer.Path_).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var currentSid = WindowsIdentity.GetCurrent().User;
            var rules = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().ToList();
            Assert.NotEmpty(rules);
            foreach (var rule in rules)
                Assert.Equal(currentSid, rule.IdentityReference);
        }
    }
}
