using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Ipt.Shared.Contracts;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Ipt.Shared.Transport;

/// <summary>
/// Loopback NDJSON TCP listener for Inventor 2022-2024 (.NET Framework 4.8 add-ins).
/// Ported from rvt-mcp's TcpTransportServer with the descriptor-based auth model:
/// the expected token is supplied to the constructor (it lives in the TargetDescriptor),
/// not discovered from a global file. Validates each envelope's <c>auth_token</c> field,
/// bounds each line to 1 MiB UTF-8 wire bytes, rate-limits to 20 req / 10 s per connection, and
/// cancels queued unstarted STA work if the client disconnects. Serves up to <see cref="MaxConnections"/> clients at once,
/// each on its own thread, so a long call never holds back health or the next call.
/// </summary>
public sealed class TcpTransportServer : ITransportServer
{
    private readonly string _authToken;
    private TcpListener? _listener;
    private Thread? _listenThread;
    private volatile bool _running;
    private Action<string, TaskCompletionSource<string>, CancellationToken>? _onRequest;
    private int _port;
    private int _authenticatedClients;
    private readonly object _lifecycle = new();
    private readonly object _clientGate = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly CancellationToken _stopping;
    private readonly HashSet<TcpClient> _clients = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private bool _started;
    private bool _stopped;

    private const int MaxLineBytes = 1024 * 1024; // 1 MiB

    /// <summary>Idle timeout before authentication succeeds; overridable in tests.</summary>
    internal double PreAuthIdleSeconds { get; set; } = 15;
    /// <summary>Idle timeout after authentication succeeds (while no command is in flight); overridable in tests.</summary>
    internal double IdleSeconds { get; set; } = 120;
    /// <summary>Idle check timer interval in ms; overridable in tests.</summary>
    internal int IdleCheckMs { get; set; } = 2000;

    /// <summary>Clients served at once; further connects wait in the listen backlog.</summary>
    internal const int MaxConnections = 4;

    /// <param name="authToken">
    /// The token the add-in wrote into its TargetDescriptor. Every incoming envelope's
    /// <c>auth_token</c> must match this value.
    /// </param>
    public TcpTransportServer(string authToken)
    {
        _authToken = authToken ?? throw new ArgumentNullException(nameof(authToken));
        _stopping = _stop.Token;
    }

    public bool IsRunning => _running;
    public CancellationToken Stopping => _stopping;
    public int Port => _port;
    public bool IsClientConnected => Volatile.Read(ref _authenticatedClients) > 0;
    public DateTime? LastCommandTime { get; private set; }
    public string ConnectionInfo => $"TCP:{_port}";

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
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(32);
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _onRequest = onRequest;
                _running = true;
                _listenThread = new Thread(ListenLoop) { IsBackground = true, Name = "BimwrightInventor.TcpTransportServer" };
                _listenThread.Start();
            }
            catch
            {
                _running = false;
                _stopped = true;
                _stop.Cancel();
                _listener?.Stop();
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
            try { _listener?.Stop(); } catch { }
            lock (_clientGate) { foreach (var client in _clients) { try { client.Close(); } catch { } } }
            thread = _listenThread;
        }
        if (thread != null && thread.IsAlive && Thread.CurrentThread != thread && !thread.Join(2000))
            throw new TimeoutException("The Inventor TCP listener has not stopped; do not replace its lifetime.");
    }

    public void Dispose() { Stop(); _stop.Dispose(); }

    private void ListenLoop()
    {
        while (_running)
        {
            TcpClient? client = null;
            try
            {
                _slots.Wait(_stopping);   // a free slot first; Stop cancels the wait
                try { client = _listener!.AcceptTcpClient(); }
                catch { _slots.Release(); throw; }
                lock (_clientGate)
                {
                    if (!_running) { client.Close(); _slots.Release(); break; }
                    _clients.Add(client);
                }
                var accepted = client;
                new Thread(() => ServeClient(accepted)) { IsBackground = true, Name = "BimwrightInventor.TcpClient" }.Start();
            }
            catch (Exception) when (!_running)
            {
                break; // clean shutdown
            }
            catch
            {
                // A broken listener ends this lifetime; never retry a permanent accept error in a tight loop.
                break;
            }
        }
        _running = false;
        try { _stop.Cancel(); } catch { }
    }

    private void ServeClient(TcpClient client)
    {
        try { HandleClient(client); }
        catch { /* client disconnect or IO error */ }
        finally
        {
            try { client.Close(); } catch { }
            lock (_clientGate) _clients.Remove(client);
            _slots.Release();
        }
    }

    private static bool IsTcpPeerDisconnected(TcpClient client)
    {
        try
        {
            var s = client.Client;
            if (s == null || !s.Connected) return true;
            return s.Poll(0, SelectMode.SelectRead) && s.Available == 0;
        }
        catch { return true; }
    }

    private void HandleClient(TcpClient client)
    {
        // Idle timer manages pre-auth (15s) and post-auth (120s while idle); no fixed ReceiveTimeout
        // so long-running commands (>120s) are never killed while in flight.
        client.ReceiveTimeout = 0;
        client.SendTimeout = 5000;
        int authenticated = 0;
        try
        {
            var stream = client.GetStream();
            var reader = new StreamReader(stream, Encoding.UTF8);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            long activity = Stopwatch.GetTimestamp();
            int inFlight = 0;
            var pollMs = Math.Max(25, IdleCheckMs);
            using var idle = new Timer(_ =>
            {
                if (Volatile.Read(ref inFlight) != 0) return;
                var limit = Volatile.Read(ref authenticated) == 0 ? PreAuthIdleSeconds : IdleSeconds;
                if ((Stopwatch.GetTimestamp() - Interlocked.Read(ref activity)) / (double)Stopwatch.Frequency >= limit)
                {
                    try { client.Close(); } catch { }
                }
            }, null, pollMs, pollMs);

            var requestTimestamps = new Queue<DateTime>();
            var policyLatch = new ConnectionPolicyLatch();
            const int RateLimitMax = 20;
            var rateLimitWindow = TimeSpan.FromSeconds(10);

            while (_running && client.Connected)
            {
                string? line;
                try
                {
                    line = NdjsonLineReader.ReadLineBounded(reader, MaxLineBytes, out bool overflow);
                    if (overflow)
                    {
                        TryWrite(writer, ErrorJson(Guid.Empty, InventorErrorCodes.INVALID_ARGUMENT, "Request exceeded 1 MiB size limit."));
                        break;
                    }
                    if (line == null) break; // client disconnected
                }
                catch (IOException)
                {
                    break; // receive timeout or broken pipe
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
                    TryWrite(writer, ErrorJson(id, InventorErrorCodes.UNAUTHORIZED, "Invalid or missing authorization token."));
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
                    TryWrite(writer, ErrorJson(id, InventorErrorCodes.API_ERROR, "Rate limit: 20 requests / 10 seconds per connection."));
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
                        if (IsTcpPeerDisconnected(client))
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
                    if (!TryWrite(writer, response)) break;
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

    private static bool TryWrite(StreamWriter writer, string text)
    {
        try { writer.WriteLine(text); return true; }
        catch { return false; }
    }

    private static string ErrorJson(Guid id, string code, string message)
        => JsonConvert.SerializeObject(InventorCommandResult.Fail(id, code, message, new InventorResponseMeta()));
}
