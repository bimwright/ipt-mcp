using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Server.Tools;
using ModelContextProtocol.Server;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Bimwright.Ipt.Tests;

public class ClosedConnectionTests
{
    private static readonly TargetDescriptor Target = new() { TargetId = "inventor-2027-4242", ProcessId = 4242 };

    [Fact]
    public async Task ExitedProcessIsHostCrashedAndNamesTheTarget()
    {
        var ex = await PluginClient.ClassifyClosedConnectionAsync(Target, _ => new(false, null), waitMs: 0);

        Assert.Equal(InventorErrorCodes.HOST_CRASHED, ex.Code);
        Assert.Contains("inventor-2027-4242", ex.Message);
        Assert.Contains("Do not resend", ex.Message);
    }

    [Fact]
    public async Task ProcessThatExitsWhileWaitingIsHostCrashed()
    {
        var probes = 0;
        var ex = await PluginClient.ClassifyClosedConnectionAsync(Target, _ => new(++probes < 3, null), waitMs: 5000);

        Assert.Equal(InventorErrorCodes.HOST_CRASHED, ex.Code);
        Assert.Equal(3, probes);
    }

    [Fact]
    public void SendCodeDescriptionWarnsAboutKnownCrashingCalls()
    {
        var description = typeof(CodeTools).GetMethods()
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name == "inventor_send_code")
            .Select(m => m.GetCustomAttribute<DescriptionAttribute>()!.Description).Single();

        Assert.Contains("SecondFormattedText on a detail view", description);
        Assert.Contains("CreatePath while a drawing is the active document (activate the part first)", description);
        Assert.Contains("GetMinimumDistance between a TransientBRep body and an occurrence body", description);
        Assert.Contains("copy both with TransientBRep.Copy first", description);
        Assert.Contains("HOST_CRASHED", description);
    }

    [Fact]
    public async Task RunningProcessStaysTargetUnavailableAndNamesTheTarget()
    {
        var ex = await PluginClient.ClassifyClosedConnectionAsync(Target, _ => new(true, DateTime.UtcNow), waitMs: 0);

        Assert.Equal(InventorErrorCodes.TARGET_UNAVAILABLE, ex.Code);
        Assert.Contains("inventor-2027-4242", ex.Message);
    }

    [Fact]
    public async Task SendCode_preserves_HOST_CRASHED_when_HelperHint_encounters_TARGET_LOST()
    {
        var root = Path.Combine(Path.GetTempPath(), "ipt-crash-hint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var startedUtc = DateTime.UtcNow;
        var alive = 1;

        var target = new TargetDescriptor
        {
            TargetId = "inventor-2024-4242",
            InventorYear = 2024,
            ProcessId = 4242,
            ProcessStartUtc = startedUtc,
            HostApp = "Inventor",
            Transport = "tcp",
            Port = port,
            AuthToken = "crash-tok",
            Capabilities = new[]
            {
                DocumentTargetPolicy.Protocol,
                SendCodeHelperHints.Capability,
                SendCodeHelperHints.CapabilityV2,
            },
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        };

        var acceptTask = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(socket.GetStream(), Encoding.UTF8);
            _ = await reader.ReadLineAsync();
            // Simulate Inventor crashing mid-send_code: process dies and connection drops without a reply.
            Volatile.Write(ref alive, 0);
            socket.Close();
        });

        try
        {
            var cfg = new InventorMcpConfig
            {
                DescriptorDirectory = root,
                TimeoutMs = 5000,
                EnableSendCode = true,
            };
            var client = new PluginClient(cfg, _ => Volatile.Read(ref alive) == 1
                ? new TargetBinding.ProcessProbe(true, startedUtc)
                : new TargetBinding.ProcessProbe(false, null))
            {
                ListTargetsOverride = () => Volatile.Read(ref alive) == 1
                    ? new[] { target }
                    : Array.Empty<TargetDescriptor>(),
            };
            client.SwitchTarget("pid:4242");
            Assert.True(client.PinDocument(target, "doc-1", "Part1.ipt"));

            var tools = new CodeTools(client, new CodeModuleStore(Path.Combine(root, "modules")));
            var raw = await tools.SendCode("foreach (Document d in app.Documents) { }", ct: CancellationToken.None);
            await acceptTask;

            var payload = JObject.Parse(raw);
            Assert.False(payload.Value<bool>("ok"));
            Assert.Equal(InventorErrorCodes.HOST_CRASHED, (string?)payload["error"]?["code"]);
            Assert.Contains("inventor-2024-4242", (string?)payload["error"]?["message"]);
        }
        finally
        {
            listener.Stop();
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
