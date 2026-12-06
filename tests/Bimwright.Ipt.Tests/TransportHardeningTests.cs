using System;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Server;
using Bimwright.Ipt.Shared.Contracts;
using Bimwright.Ipt.Shared.Infrastructure;
using Bimwright.Ipt.Shared.Logging;
using Bimwright.Ipt.Shared.Transport;
using Newtonsoft.Json;

namespace Bimwright.Ipt.Tests;

public sealed class TransportHardeningTests
{
    private static string PipeName() => "ipt-hardening-" + Guid.NewGuid().ToString("N");

    [Fact]
    public void BoundedLogFile_uses_per_session_Local_mutex_not_Global()
    {
        var path = Path.Combine(Path.GetTempPath(), "ipt-log-mutex-test", "mcp-calls.jsonl");
        var name = BoundedLogFile.MutexName(path);

        if (OperatingSystem.IsWindows())
        {
            Assert.StartsWith(@"Local\Bimwright.Ipt.Log.", name, StringComparison.Ordinal);
            Assert.DoesNotContain(@"Global\", name, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.StartsWith("Bimwright.Ipt.Log.", name, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("ééé", 5, true)]          // 3 chars, 6 UTF-8 bytes > 5
    [InlineData("éé", 4, false)]          // 2 chars, 4 UTF-8 bytes <= 4
    [InlineData("中文", 5, true)]          // 2 chars, 6 UTF-8 bytes > 5
    [InlineData("中文", 6, false)]         // 2 chars, 6 UTF-8 bytes <= 6
    [InlineData("😀😀", 7, true)]         // 4 UTF-16 chars, 8 UTF-8 bytes > 7
    [InlineData("😀😀", 8, false)]        // 4 UTF-16 chars, 8 UTF-8 bytes <= 8
    [InlineData("\r\r\r\r\r\r", 5, true)] // repeated CR bytes must count toward maxBytes
    public async Task NdjsonLineReader_bounds_exact_utf8_wire_bytes_sync_and_async(string payload, int maxBytes, bool expectOverflow)
    {
        var bytes = Encoding.UTF8.GetBytes(payload + "\n");

        using (var syncReader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
        {
            var line = NdjsonLineReader.ReadLineBounded(syncReader, maxBytes, out var overflow);
            Assert.Equal(expectOverflow, overflow);
            if (expectOverflow) Assert.Null(line);
            else Assert.Equal(payload.Replace("\r", ""), line);
        }

        using (var asyncReader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
        {
            var result = await NdjsonLineReader.ReadLineBoundedAsync(asyncReader, maxBytes);
            Assert.Equal(expectOverflow, result.Overflow);
            if (expectOverflow) Assert.Null(result.Line);
            else Assert.Equal(payload.Replace("\r", ""), result.Line);
        }
    }

    [Fact]
    public void Pipe_start_rejects_multi_instance_squatter_via_FirstPipeInstance()
    {
        var name = PipeName();
        // A squatter opens with MaxConnections (4) instances; without FirstPipeInstance, a second server
        // would silently join the same pipe name and split traffic with the squatter.
        using var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, PipeTransportServer.MaxConnections,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var server = new PipeTransportServer(name, "token");

        var ex = Assert.ThrowsAny<IOException>(() => server.Start((_, tcs) => tcs.TrySetResult("{}")));
        Assert.IsType<UnauthorizedAccessException>(ex.InnerException);
        Assert.False(server.IsRunning);
    }

    [Fact]
    public async Task Pipe_IsLocalPipeClient_accepts_local_client_and_rejects_invalid_handle()
    {
        Assert.False(PipeTransportServer.IsLocalPipeClient(new Microsoft.Win32.SafeHandles.SafePipeHandle(IntPtr.Zero, false)));

        var name = PipeName();
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var wait = server.WaitForConnectionAsync();
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        await client.ConnectAsync(2000);
        await wait;

        Assert.True(PipeTransportServer.IsLocalPipeClient(server.SafePipeHandle));
        Assert.True(PluginClient.VerifyPipeServerPid(client, Environment.ProcessId, out var actualPid));
        Assert.Equal((uint)Environment.ProcessId, actualPid);
        Assert.False(PluginClient.VerifyPipeServerPid(client, Environment.ProcessId + 1, out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Transport_drops_connection_on_non_json_frame(bool pipe)
    {
        using ITransportServer server = pipe ? new PipeTransportServer(PipeName(), "token") : new TcpTransportServer("token");
        var dispatches = 0;
        server.Start((_, tcs) => { Interlocked.Increment(ref dispatches); tcs.TrySetResult("{}"); });

        Stream stream;
        IDisposable owner;
        if (pipe)
        {
            var named = new NamedPipeClientStream(".", ((PipeTransportServer)server).PipeName, PipeDirection.InOut);
            named.Connect(2000);
            owner = named;
            stream = named;
        }
        else
        {
            var tcp = new TcpClient();
            tcp.Connect("127.0.0.1", ((TcpTransportServer)server).Port);
            owner = tcp;
            stream = tcp.GetStream();
        }

        using (owner)
        {
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            var reader = new StreamReader(stream, Encoding.UTF8);
            writer.WriteLine("not-valid-json");
            // Server must drop the connection immediately rather than continuing the loop.
            Assert.Null(reader.ReadLine());
            Assert.Equal(0, dispatches);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Transport_closes_unauthenticated_idle_client_after_pre_auth_limit(bool pipe)
    {
        ITransportServer server;
        if (pipe)
        {
            var p = new PipeTransportServer(PipeName(), "token") { PreAuthIdleSeconds = 0.2, IdleCheckMs = 40 };
            server = p;
        }
        else
        {
            var t = new TcpTransportServer("token") { PreAuthIdleSeconds = 0.2, IdleCheckMs = 40 };
            server = t;
        }

        using (server)
        {
            server.Start((_, tcs) => tcs.TrySetResult("{}"));
            Stream stream;
            IDisposable owner;
            if (pipe)
            {
                var named = new NamedPipeClientStream(".", ((PipeTransportServer)server).PipeName, PipeDirection.InOut);
                await named.ConnectAsync(2000);
                owner = named;
                stream = named;
            }
            else
            {
                var tcp = new TcpClient();
                await tcp.ConnectAsync("127.0.0.1", ((TcpTransportServer)server).Port);
                owner = tcp;
                stream = tcp.GetStream();
            }

            using (owner)
            {
                var readTask = Task.Run(() =>
                {
                    try { return new StreamReader(stream, Encoding.UTF8).ReadLine(); }
                    catch (IOException) { return null; }
                });
                var completed = await Task.WhenAny(readTask, Task.Delay(3000));
                Assert.Same(readTask, completed);
                Assert.Null(await readTask);
                Assert.False(server.IsClientConnected);
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Client_disconnect_cancels_queued_sta_work_before_execution(bool pipe)
    {
        using ITransportServer server = pipe ? new PipeTransportServer(PipeName(), "token") : new TcpTransportServer("token");
        Action? posted = null;
        var stats = new StaQueueStats();
        using var queue = new StaWorkQueue(action => posted = action, stats);
        using var entered = new ManualResetEventSlim();
        using var canceled = new ManualResetEventSlim();
        var ran = false;

        server.Start((_, tcs, disconnected) =>
        {
            var op = queue.InvokeAsync(() => { ran = true; return "{}"; }, disconnected);
            entered.Set();
            try
            {
                op.GetAwaiter().GetResult();
                tcs.TrySetResult(op.Result);
            }
            catch (OperationCanceledException)
            {
                canceled.Set();
                tcs.TrySetCanceled();
            }
        });

        Stream stream;
        IDisposable owner;
        if (pipe)
        {
            var named = new NamedPipeClientStream(".", ((PipeTransportServer)server).PipeName, PipeDirection.InOut);
            named.Connect(2000);
            owner = named;
            stream = named;
        }
        else
        {
            var tcp = new TcpClient();
            tcp.Connect("127.0.0.1", ((TcpTransportServer)server).Port);
            owner = tcp;
            stream = tcp.GetStream();
        }

        new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true }.WriteLine("{\"auth_token\":\"token\"}");
        Assert.True(entered.Wait(2000));

        // Simulate client disconnect while work is still queued (unstarted) in StaWorkQueue.
        owner.Dispose();

        Assert.True(canceled.Wait(2000), "Disconnect token did not cancel queued STA work.");
        posted!();
        Assert.False(ran);
        Assert.Equal(0, stats.PendingCommands);
    }

    [Fact]
    public async Task PluginClient_refuses_pipe_with_mismatched_server_pid_before_sending_token()
    {
        var root = Path.Combine(Path.GetTempPath(), "ipt-pid-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var name = PipeName();
        var received = 0;
        using var server = new PipeTransportServer(name, "secret-token");
        server.Start((_, tcs) => { Interlocked.Increment(ref received); tcs.TrySetResult("{}"); });

        File.WriteAllText(Path.Combine(root, "target.json"), JsonConvert.SerializeObject(new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            ProcessId = Environment.ProcessId,
            InventorYear = 2027,
            HostApp = "Inventor",
            Transport = "pipe",
            PipeName = name,
            AuthToken = "secret-token",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        }));

        var client = new PluginClient(new InventorMcpConfig { DescriptorDirectory = root })
        {
            VerifyPipeServerPidOverride = (_, _) => (false, 999999u),
        };

        try
        {
            var ex = await Assert.ThrowsAsync<InventorGatewayException>(() =>
                client.SendAsync("health", new { }, CancellationToken.None));
            Assert.Equal(InventorErrorCodes.TARGET_UNAVAILABLE, ex.Code);
            Assert.Contains("Nothing was sent", ex.Message);
            Assert.Contains("999999", ex.Message);
            Assert.Equal(0, Volatile.Read(ref received));
        }
        finally
        {
            server.Stop();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Config_load_fails_closed_on_missing_or_corrupt_config_file_and_unc_local_app_data()
    {
        var missing = Path.Combine(Path.GetTempPath(), "ipt-missing-cfg-" + Guid.NewGuid().ToString("N") + ".json");
        Assert.Throws<FileNotFoundException>(() => InventorMcpConfig.Load(new[] { "--config", missing }));

        var corrupt = Path.Combine(Path.GetTempPath(), "ipt-corrupt-cfg-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(corrupt, "{ not valid json");
        try
        {
            Assert.ThrowsAny<JsonException>(() => InventorMcpConfig.Load(new[] { "--config", corrupt }));
        }
        finally { File.Delete(corrupt); }

        Assert.Throws<ArgumentException>(() => InventorMcpConfig.Load(new[] { "--local-app-data", @"\\server\share\data" }));
        Assert.Throws<ArgumentException>(() => InventorMcpConfig.Load(new[] { "--config" }));
        Assert.Throws<ArgumentException>(() => InventorMcpConfig.Load(new[] { "--config", "--read-only" }));
    }

    [Fact]
    public async Task Pipe_server_serves_four_concurrent_clients_after_FirstPipeInstance_startup()
    {
        var name = PipeName();
        using var server = new PipeTransportServer(name, "token");
        server.Start((req, tcs) => tcs.TrySetResult("{\"ok\":true,\"echo\":" + req.Length + "}"));

        var tasks = new Task<string?>[4];
        for (int i = 0; i < 4; i++)
        {
            tasks[i] = Task.Run(async () =>
            {
                using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    System.Security.Principal.TokenImpersonationLevel.Identification);
                await client.ConnectAsync(3000);
                using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
                await writer.WriteLineAsync("{\"auth_token\":\"token\",\"command\":\"health\"}");
                return await reader.ReadLineAsync();
            });
        }

        var replies = await Task.WhenAll(tasks);
        Assert.All(replies, r => Assert.Contains("\"ok\":true", r));
    }

    [Fact]
    public async Task Tcp_server_in_flight_command_survives_past_idle_timeout()
    {
        using var server = new TcpTransportServer("token") { IdleSeconds = 0.25, IdleCheckMs = 30 };
        server.Start((_, tcs) =>
        {
            Task.Run(async () =>
            {
                await Task.Delay(450);
                tcs.TrySetResult("{\"ok\":true}");
            });
        });

        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", server.Port);
        using var writer = new StreamWriter(tcp.GetStream(), new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(tcp.GetStream(), Encoding.UTF8, leaveOpen: true);
        await writer.WriteLineAsync("{\"auth_token\":\"token\",\"command\":\"slow\"}");
        var reply = await reader.ReadLineAsync();
        Assert.Equal("{\"ok\":true}", reply);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Transport_latches_runtime_policy_monotonically_per_connection(bool pipe)
    {
        using ITransportServer server = pipe ? new PipeTransportServer(PipeName(), "token") : new TcpTransportServer("token");
        var seen = new System.Collections.Concurrent.ConcurrentQueue<InventorCommandEnvelope>();
        server.Start((line, tcs) =>
        {
            var env = InventorCommandEnvelope.Parse(line);
            seen.Enqueue(env);
            tcs.TrySetResult(JsonConvert.SerializeObject(new
            {
                ok = true,
                read_only = env.ReadOnly,
                enable_send_code = env.EnableSendCode,
                enable_toolbaker = env.EnableToolBaker,
                stamp = (string?)env.Params?["stamp"],
            }));
        });

        async Task<(Stream Stream, IDisposable Owner)> ConnectAsync()
        {
            if (pipe)
            {
                var named = new NamedPipeClientStream(".", ((PipeTransportServer)server).PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    System.Security.Principal.TokenImpersonationLevel.Identification);
                await named.ConnectAsync(2000);
                return (named, named);
            }
            var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", ((TcpTransportServer)server).Port);
            return (tcp.GetStream(), tcp);
        }

        // Connection 1: Frame 1 tightens all three flags; later frames attempt to relax via explicit booleans,
        // omitted fields, and mixed-case duplicate keys. ISO date strings in params must remain verbatim.
        var (stream1, owner1) = await ConnectAsync();
        using (owner1)
        {
            using var w = new StreamWriter(stream1, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var r = new StreamReader(stream1, Encoding.UTF8, leaveOpen: true);

            await w.WriteLineAsync("""{"auth_token":"token","command":"health","read_only":true,"enable_send_code":false,"enable_toolbaker":false}""");
            var r1 = Newtonsoft.Json.Linq.JObject.Parse((await r.ReadLineAsync())!);
            Assert.True(r1.Value<bool>("read_only"));
            Assert.False(r1.Value<bool>("enable_send_code"));
            Assert.False(r1.Value<bool>("enable_toolbaker"));

            await w.WriteLineAsync("""{"auth_token":"token","command":"extrude","read_only":false,"enable_send_code":true,"enable_toolbaker":true,"params":{"stamp":"2026-12-06T10:00:00Z"}}""");
            var r2 = WireJson.LoadObject((await r.ReadLineAsync())!);
            Assert.True(r2.Value<bool>("read_only"));
            Assert.False(r2.Value<bool>("enable_send_code"));
            Assert.False(r2.Value<bool>("enable_toolbaker"));
            Assert.Equal("2026-12-06T10:00:00Z", r2.Value<string>("stamp"));

            await w.WriteLineAsync("""{"auth_token":"token","command":"send_code"}""");
            var r3 = Newtonsoft.Json.Linq.JObject.Parse((await r.ReadLineAsync())!);
            Assert.True(r3.Value<bool>("read_only"));
            Assert.False(r3.Value<bool>("enable_send_code"));
            Assert.False(r3.Value<bool>("enable_toolbaker"));

            await w.WriteLineAsync("""{"auth_token":"token","command":"run_baked_tool","READ_ONLY":false,"Enable_Send_Code":true,"ENABLE_TOOLBAKER":true}""");
            var r4 = Newtonsoft.Json.Linq.JObject.Parse((await r.ReadLineAsync())!);
            Assert.True(r4.Value<bool>("read_only"));
            Assert.False(r4.Value<bool>("enable_send_code"));
            Assert.False(r4.Value<bool>("enable_toolbaker"));
        }

        // Connection 2: Independent connection does not inherit Connection 1's latch.
        var (stream2, owner2) = await ConnectAsync();
        using (owner2)
        {
            using var w = new StreamWriter(stream2, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
            using var r = new StreamReader(stream2, Encoding.UTF8, leaveOpen: true);

            await w.WriteLineAsync("""{"auth_token":"token","command":"health","read_only":false,"enable_send_code":true,"enable_toolbaker":true}""");
            var r5 = Newtonsoft.Json.Linq.JObject.Parse((await r.ReadLineAsync())!);
            Assert.False(r5.Value<bool>("read_only"));
            Assert.True(r5.Value<bool>("enable_send_code"));
            Assert.True(r5.Value<bool>("enable_toolbaker"));
        }
    }

    [Fact]
    public void ConnectionPolicyLatch_envelopes_cannot_loosen_host_options()
    {
        var permissive = new InventorCommandEnvelope { ReadOnly = false, EnableSendCode = true, EnableToolBaker = true };
        var (ro, sc, tb) = ConnectionPolicyLatch.ResolveEffective(
            hostReadOnly: true, hostEnableSendCode: false, hostEnableToolBaker: false, permissive);
        Assert.True(ro);
        Assert.False(sc);
        Assert.False(tb);

        var tightened = new InventorCommandEnvelope { ReadOnly = true, EnableSendCode = false, EnableToolBaker = false };
        var (ro2, sc2, tb2) = ConnectionPolicyLatch.ResolveEffective(
            hostReadOnly: false, hostEnableSendCode: true, hostEnableToolBaker: true, tightened);
        Assert.True(ro2);
        Assert.False(sc2);
        Assert.False(tb2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PluginClient_forwards_enable_send_code_on_wire_envelope(bool enableSendCode)
    {
        var root = Path.Combine(Path.GetTempPath(), "ipt-wire-sendcode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var name = PipeName();
        InventorCommandEnvelope? received = null;
        using var server = new PipeTransportServer(name, "tok");
        server.Start((line, tcs) =>
        {
            received = InventorCommandEnvelope.Parse(line);
            tcs.TrySetResult(JsonConvert.SerializeObject(
                InventorCommandResult.Success(received.Id, new Newtonsoft.Json.Linq.JObject { ["ok"] = true }, new InventorResponseMeta())));
        });
        File.WriteAllText(Path.Combine(root, "target.json"), JsonConvert.SerializeObject(new TargetDescriptor
        {
            TargetId = "inventor-2027-" + Environment.ProcessId,
            ProcessId = Environment.ProcessId,
            InventorYear = 2027,
            HostApp = "Inventor",
            Transport = "pipe",
            PipeName = name,
            AuthToken = "tok",
            Capabilities = DocumentTargetFixture.Capabilities,
            LastHeartbeatUtc = DateTimeOffset.UtcNow,
        }));

        try
        {
            var client = new PluginClient(new InventorMcpConfig
            {
                DescriptorDirectory = root,
                EnableSendCode = enableSendCode,
                TimeoutMs = 5000,
            });
            await client.SendAsync("health", new { }, CancellationToken.None);
            Assert.NotNull(received);
            Assert.Equal(enableSendCode, received!.EnableSendCode);
        }
        finally
        {
            server.Stop();
            Directory.Delete(root, true);
        }
    }
}
