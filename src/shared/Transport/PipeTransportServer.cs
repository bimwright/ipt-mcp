using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Transport;

/// <summary>
/// Named-pipe NDJSON listener for Inventor 2025-2027 (.NET 8 / .NET 10 add-ins). Avoids the
/// loopback-firewall prompt UX on modern Windows. Ported from rvt-mcp's PipeTransportServer with
/// the descriptor-based auth model: both the pipe name and the expected token are supplied to the
/// constructor (they live in the TargetDescriptor written by the add-in). Validates each envelope's
/// <c>auth_token</c> field, bounds each line to 1 MiB UTF-8 wire bytes, rate-limits to 20 req / 10 s
/// per connection, and cancels queued unstarted STA work if the client disconnects.
/// Serves up to <see cref="MaxConnections"/> clients at once, each on its own thread: a call that holds
/// its connection for minutes (a long send_code) must not stop health or the next call from connecting
/// (13/11 log: every later call failed with "connect timed out" until the script ended).
/// </summary>
public sealed class PipeTransportServer : ITransportServer
{
    private readonly string _pipeName;
    private readonly string _authToken;
    private Thread? _listenThread;
    private volatile bool _running;
    private Action<string, TaskCompletionSource<string>, CancellationToken>? _onRequest;
    private int _authenticatedClients;
    private readonly object _lifecycle = new();
    private readonly object _clientGate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopping;
    private NamedPipeServerStream? _activePipe;   // the instance waiting for the next client
    private readonly HashSet<NamedPipeServerStream> _connected = new();
    private readonly SemaphoreSlim _instances = new(MaxConnections, MaxConnections);
    private bool _started;
    private bool _stopped;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafePipeHandle handle, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetNamedPipeClientComputerNameW(SafePipeHandle pipe, StringBuilder clientComputerName, uint clientComputerNameLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(SafePipeHandle hNamedPipe, IntPtr lpBuffer, uint nBufferSize,
        IntPtr lpBytesRead, out uint lpTotalBytesAvail, IntPtr lpBytesLeftThisMessage);

    private const int ErrorPipeLocal = 229;
    private const int ErrorBrokenPipe = 109;
    private const int ErrorPipeNotConnected = 233;
    private const int MaxLineBytes = 1024 * 1024; // 1 MiB

    /// <summary>Idle timeout before authentication succeeds; overridable in tests.</summary>
    internal double PreAuthIdleSeconds { get; set; } = 15;
    /// <summary>Idle timeout after authentication succeeds (while no command is in flight); overridable in tests.</summary>
    internal double IdleSeconds { get; set; } = 120;
    /// <summary>Idle check timer interval in ms; overridable in tests.</summary>
    internal int IdleCheckMs { get; set; } = 2000;

    /// <summary>Pipe instances (connected clients plus the one waiting to accept).</summary>
    internal const int MaxConnections = 4;

    /// <param name="pipeName">The pipe name the add-in wrote into its TargetDescriptor.</param>
    /// <param name="authToken">
    /// The token the add-in wrote into its TargetDescriptor. Every incoming envelope's
    /// <c>auth_token</c> must match this value.
    /// </param>
    public PipeTransportServer(string pipeName, string authToken)
    {
        _pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
        _authToken = authToken ?? throw new ArgumentNullException(nameof(authToken));
        _stopping = _stop.Token;
    }

    public bool IsRunning => _running;
    public CancellationToken Stopping => _stopping;
    public string PipeName => _pipeName;
    public bool IsClientConnected => Volatile.Read(ref _authenticatedClients) > 0;
    public DateTime? LastCommandTime { get; private set; }
    public string ConnectionInfo => $"Pipe:{_pipeName}";

    public void Start(Action<string, TaskCompletionSource<string>> onRequest)
    {
        if (onRequest == null) throw new ArgumentNullException(nameof(onRequest));
        Start((line, tcs, _) => onRequest(line, tcs));
    }

    public void Start(Action<string, TaskCompletionSource<string>, CancellationToken> onRequest)
    {
        if (onRequest == null) throw new ArgumentNullException(nameof(onRequest));
        lock (_lifecycle)
        {
            if (_started || _stopped) throw new InvalidOperationException("Create a new transport for each listener lifetime.");
            _started = true;
            try
            {
                _instances.Wait();
                _activePipe = CreatePipe(firstInstance: true); // Reserve the endpoint before returning success or publishing discovery.
                _onRequest = onRequest;
                _running = true;
                _listenThread = new Thread(ListenLoop) { IsBackground = true, Name = "BimwrightInventor.PipeTransportServer" };
                _listenThread.Start();
            }
            catch
            {
                _running = false;
                _stopped = true;
                _stop.Cancel();
                ClosePipe(_activePipe);
                _activePipe = null;
                throw;
            }
        }
    }

    public void Stop()
    {
        Thread? thread;
        lock (_lifecycle)
        {
            _running = false;
            if (!_stopped) { _stopped = true; _stop.Cancel(); }
            lock (_clientGate)
            {
                ClosePipe(_activePipe);
                foreach (var pipe in _connected) ClosePipe(pipe);
            }
            thread = _listenThread;
        }
        if (thread != null && thread.IsAlive && Thread.CurrentThread != thread && !thread.Join(2000))
            throw new TimeoutException("The Inventor pipe listener has not stopped; do not replace its lifetime.");
    }

    public void Dispose() { Stop(); _stop.Dispose(); }   // _instances is not disposed: a late client thread still releases its slot

    // CurrentUserOnly restricts the pipe DACL to the current Windows user; FirstPipeInstance on the initial
    // Start() instance prevents pipe squatting while subsequent MaxConnections instances omit FirstPipeInstance.
    private NamedPipeServerStream CreatePipe(bool firstInstance)
    {
#if NET
        var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
            | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);
#else
        var options = PipeOptions.Asynchronous;
#endif
        try
        {
            return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, MaxConnections,
                PipeTransmissionMode.Byte, options);
        }
        catch (UnauthorizedAccessException ex) when (firstInstance)
        {
            throw new IOException($"Named pipe '{_pipeName}' is already occupied or access denied.", ex);
        }
    }

    internal static bool IsLocalPipeClient(SafePipeHandle handle)
    {
        if (handle == null || handle.IsInvalid || handle.IsClosed) return false;
        var name = new StringBuilder(256);
        if (!GetNamedPipeClientComputerNameW(handle, name, (uint)name.Capacity))
            return Marshal.GetLastWin32Error() == ErrorPipeLocal;
        return false;
    }

    private static bool IsPipePeerDisconnected(NamedPipeServerStream pipe)
    {
        if (!pipe.IsConnected) return true;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return false;
        try
        {
            if (PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out _, IntPtr.Zero))
                return false;
            var err = Marshal.GetLastWin32Error();
            return err == ErrorBrokenPipe || err == ErrorPipeNotConnected;
        }
        catch
        {
            return true;
        }
    }

    private static void ClosePipe(NamedPipeServerStream? pipe)
    {
        if (pipe == null) return;
        try { CancelIoEx(pipe.SafePipeHandle, IntPtr.Zero); } catch { }
        try { pipe.Dispose(); } catch { }
    }

    private void ListenLoop()
    {
        try
        {
            while (_running)
            {
                NamedPipeServerStream? pipe;
                lock (_clientGate) pipe = _activePipe;
                try
                {
                    pipe!.WaitForConnection();
                }
                catch
                {
                    ClosePipe(pipe);
                    lock (_clientGate) { if (ReferenceEquals(_activePipe, pipe)) _activePipe = null; }
                    _instances.Release();
                    throw;
                }
                lock (_clientGate)
                {
                    if (ReferenceEquals(_activePipe, pipe)) _activePipe = null;
                    if (!_running) { ClosePipe(pipe); _instances.Release(); break; }
                    _connected.Add(pipe);
                }
                new Thread(() => ServeClient(pipe)) { IsBackground = true, Name = "BimwrightInventor.PipeClient" }.Start();

                // The next instance needs a free slot; Stop cancels the wait.
                _instances.Wait(_stopping);
                lock (_clientGate)
                {
                    if (!_running) { _instances.Release(); break; }
                    _activePipe = CreatePipe(firstInstance: false);
                }
            }
        }
        catch { /* Stop, or a failed rebind: end this lifetime instead of spinning on a busy endpoint. */ }
        finally
        {
            _running = false;
            try { _stop.Cancel(); } catch { }
            lock (_clientGate) { ClosePipe(_activePipe); _activePipe = null; }
        }
    }

    private void ServeClient(NamedPipeServerStream pipe)
    {
        try { HandleClient(pipe); }
        catch { /* client disconnect or IO error */ }
        finally
        {
            ClosePipe(pipe);
            lock (_clientGate) _connected.Remove(pipe);
            _instances.Release();
        }
    }

    private void HandleClient(NamedPipeServerStream pipe)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !IsLocalPipeClient(pipe.SafePipeHandle))
            return;

        int authenticated = 0;
        try
        {
            var reader = new StreamReader(pipe, Encoding.UTF8);
            var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            long activity = Stopwatch.GetTimestamp();
            int inFlight = 0;
            var pollMs = Math.Max(25, IdleCheckMs);
            using var idle = new Timer(_ =>
            {
                if (Volatile.Read(ref inFlight) != 0) return;
                var limit = Volatile.Read(ref authenticated) == 0 ? PreAuthIdleSeconds : IdleSeconds;
                if ((Stopwatch.GetTimestamp() - Interlocked.Read(ref activity)) / (double)Stopwatch.Frequency >= limit)
                    ClosePipe(pipe);
            }, null, pollMs, pollMs);

            var requestTimestamps = new Queue<DateTime>();
            var policyLatch = new ConnectionPolicyLatch();
            const int RateLimitMax = 20;
            var rateLimitWindow = TimeSpan.FromSeconds(10);

            while (_running && pipe.IsConnected)
            {
                string? line;
                try
                {
                    line = NdjsonLineReader.ReadLineBounded(reader, MaxLineBytes, out bool overflow);
                    if (overflow)
                    {
                        TryWrite(pipe, writer, ErrorJson(Guid.Empty, InventorErrorCodes.INVALID_ARGUMENT, "Request exceeded 1 MiB size limit."));
                        break;
                    }
                    if (line == null) break; // client disconnected
                }
                catch (IOException)
                {
                    break; // broken pipe
                }
                catch
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line)) continue;

                JObject request;
                try { request = WireJson.LoadObject(line); }
                catch { break; } // drop connection on non-JSON frame

                var id = ParseId(request);
                var token = request.Value<string>("auth_token");
                if (!AuthToken.Verify(_authToken, token))
                {
                    TryWrite(pipe, writer, ErrorJson(id, InventorErrorCodes.UNAUTHORIZED, "Invalid or missing authorization token."));
                    break; // drop the connection on auth failure
                }
                if (Interlocked.Exchange(ref authenticated, 1) == 0)
                    Interlocked.Increment(ref _authenticatedClients);   // ConnectionWatch fires on this edge
                Interlocked.Exchange(ref activity, Stopwatch.GetTimestamp());

                var now = DateTime.UtcNow;
                while (requestTimestamps.Count > 0 && (now - requestTimestamps.Peek()) > rateLimitWindow)
                    requestTimestamps.Dequeue();
                if (requestTimestamps.Count >= RateLimitMax)
                {
                    TryWrite(pipe, writer, ErrorJson(id, InventorErrorCodes.API_ERROR, "Rate limit: 20 requests / 10 seconds per connection."));
                    break;
                }
                requestTimestamps.Enqueue(now);

                LastCommandTime = DateTime.Now;
                var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                // Keep disconnectCts alive until the dispatched handler exits so abandoning the wait loop
                // on disconnect never disposes the CTS while handler/StaWorkQueue registers on its token.
                var disconnectCts = CancellationTokenSource.CreateLinkedTokenSource(Stopping);
                var disconnectToken = disconnectCts.Token;
                Interlocked.Exchange(ref inFlight, 1);
                try
                {
                    var requestLine = policyLatch.LatchLine(line, request);
                    var handler = _onRequest!;
                    // The add-in callback blocks for the whole command (HandleLine waits on the STA work), so it
                    // runs on its own thread: a thread-pool start can lag seconds when the pool is saturated.
                    _ = Task.Factory.StartNew(() =>
                    {
                        try { handler(requestLine, tcs, disconnectToken); }
                        catch (Exception ex) { if (!disconnectToken.IsCancellationRequested) tcs.TrySetException(ex); }
                        finally { disconnectCts.Dispose(); }
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                    while (!tcs.Task.Wait(50, Stopping))
                    {
                        if (IsPipePeerDisconnected(pipe))
                        {
                            try { disconnectCts.Cancel(); } catch (ObjectDisposedException) { }
                            break;
                        }
                    }
                    if (disconnectToken.IsCancellationRequested || !tcs.Task.IsCompleted)
                        break;
                    var response = tcs.Task.Status == TaskStatus.RanToCompletion
                        ? tcs.Task.Result
                        : ErrorJson(id, InventorErrorCodes.API_ERROR, tcs.Task.Exception?.GetBaseException().Message ?? "Request failed.");
                    if (!TryWrite(pipe, writer, response)) break;
                }
                finally { Interlocked.Exchange(ref activity, Stopwatch.GetTimestamp()); Interlocked.Exchange(ref inFlight, 0); }
            }
        }
        catch
        {
            // client disconnect or IO error
        }
        finally
        {
            if (Volatile.Read(ref authenticated) != 0) Interlocked.Decrement(ref _authenticatedClients);
        }
    }

    private static Guid ParseId(JObject request)
        => Guid.TryParse(request.Value<string>("id"), out var g) ? g : Guid.Empty;

    private static bool TryWrite(NamedPipeServerStream peer, StreamWriter writer, string text)
    {
        // A peer that stops reading must not retain its pipe instance indefinitely.
        using var deadline = new Timer(_ => ClosePipe(peer), null, 5000, Timeout.Infinite);
        try { writer.WriteLine(text); return true; }
        catch { return false; }
    }

    private static string ErrorJson(Guid id, string code, string message)
        => JsonConvert.SerializeObject(InventorCommandResult.Fail(id, code, message, new InventorResponseMeta()));
}
