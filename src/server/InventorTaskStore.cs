using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace Bimwright.Ipt.Server;

/// <summary>
/// Carries the active MCP task identity and host-dispatch state across the background execution
/// created by <c>WithTasks</c> (SEP-2663), binding <c>taskId</c> 1:1 to <see cref="PluginClient"/>'s
/// wire <c>requestId</c>.
/// </summary>
internal sealed class InventorTaskContext
{
    private static readonly AsyncLocal<InventorTaskContext?> Slot = new();

    internal static InventorTaskContext? Current
    {
        get => Slot.Value;
        set => Slot.Value = value;
    }

    internal string TaskId { get; }
    internal InventorTaskStore Store { get; }
    internal DateTimeOffset DeadlineUtc { get; }
    internal volatile bool DispatchedToHost;

    internal InventorTaskContext(string taskId, InventorTaskStore store, DateTimeOffset deadlineUtc)
    {
        TaskId = taskId;
        Store = store;
        DeadlineUtc = deadlineUtc;
    }

    internal bool TryMarkDispatched(string command, CancellationToken ct)
    {
        if (!Store.TryMarkDispatched(TaskId, command, ct))
            return false;
        DispatchedToHost = true;
        return true;
    }
}

/// <summary>
/// <see cref="IMcpTaskStore"/> for Inventor MCP Tasks (BW-MCP-UPGRADE-001: TASK-OPT-IN, TASK-ON-OPERATION,
/// TASK-CANCEL-HONEST / FC-BUSY-04, TASK-TIMING). Binds each MCP task 1:1 to <see cref="PluginClient"/>'s
/// wire request ID, keeps <c>Working</c> tasks alive while Inventor's STA thread executes, refuses to claim
/// <c>Cancelled</c> after wire dispatch, and retains completed results for at least 1 hour after completion.
/// </summary>
internal sealed class InventorTaskStore : IMcpTaskStore
{
    // TASK-TIMING: Claude Code recommends keeping task results >= 1h and polling 10-30s for >1m work.
    internal static readonly TimeSpan RecommendedTimeToLive = TimeSpan.FromHours(1);
    internal const long RecommendedPollIntervalMs = 10_000;

    // Short bounded wait on Working tasks in GetTaskAsync, so a fast task (for example a quick interference
    // check) ends on the client's first tasks/get instead of after a 10 s poll sleep (rvt-mcp parity).
    internal static readonly TimeSpan DefaultGetWaitTimeout = TimeSpan.FromMilliseconds(500);

    private static readonly long SweepIntervalTicks = TimeSpan.FromSeconds(30).Ticks;

    private sealed class TaskRecord
    {
        public readonly object Sync = new();
        public McpTaskInfo Info = null!;
        public bool DispatchedToHost;
        public bool CancelRequestedAfterDispatch;
        public readonly TaskCompletionSource<bool> TerminalSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<string, TaskRecord> _tasks = new(StringComparer.Ordinal);
    private readonly TimeSpan? _defaultTimeToLive;
    private readonly long _defaultPollIntervalMs;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _getWaitTimeout;
    private long _lastSweepTicks;

    public event Action<InputResponseReceivedEventArgs>? InputResponseReceived;

    internal InventorTaskStore(
        TimeSpan? timeToLive = null,
        long pollIntervalMs = RecommendedPollIntervalMs,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? getWaitTimeout = null)
    {
        if (pollIntervalMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(pollIntervalMs), "Poll interval must be positive.");
        var waitTimeout = getWaitTimeout ?? DefaultGetWaitTimeout;
        if (waitTimeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(getWaitTimeout), "Get wait timeout must be non-negative.");
        _getWaitTimeout = waitTimeout;
        _defaultTimeToLive = timeToLive ?? RecommendedTimeToLive;
        _defaultPollIntervalMs = pollIntervalMs;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _lastSweepTicks = _utcNow().UtcTicks;
    }

    // Must stay synchronous (no async/await) so setting InventorTaskContext.Current mutates the caller's
    // ExecutionContext in RunAsTaskAsync before Task.Run captures it for ExecuteTaskAsync.
    public Task<McpTaskInfo> CreateTaskAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = _utcNow();
        SweepExpired(now);

        var taskId = Guid.NewGuid().ToString("N");
        var info = new McpTaskInfo(
            taskId,
            McpTaskStatus.Working,
            now,
            now,
            _defaultTimeToLive,
            _defaultPollIntervalMs,
            $"Starting in gateway (requestId={taskId}), not yet dispatched to Inventor.");

        _tasks[taskId] = new TaskRecord { Info = info };
        var deadline = _defaultTimeToLive is { } ttl && ttl > TimeSpan.Zero ? now + ttl : now + RecommendedTimeToLive;
        InventorTaskContext.Current = new InventorTaskContext(taskId, this, deadline);
        McpFeatureLogging.LogTaskCreate(taskId);

        return Task.FromResult(info);
    }

    internal bool TryMarkDispatched(string taskId, string command, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !_tasks.TryGetValue(taskId, out var record))
            return false;

        var wireCommand = StripInventorPrefix(command);
        var isReadOnly = ToolCatalog.IsReadOnly(wireCommand);
        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status) || record.CancelRequestedAfterDispatch || ct.IsCancellationRequested)
                return false;

            record.DispatchedToHost = true;
            record.Info = record.Info with
            {
                LastUpdatedAt = _utcNow(),
                StatusMessage = isReadOnly
                    ? $"Running in Inventor (requestId={taskId}). Read-only task; ends if this stdio server exits."
                    : $"Running in Inventor (requestId={taskId}). Tasks on stdio end if this server exits; check inventor_health and the document or output files before retrying."
            };
            McpFeatureLogging.LogTaskDispatch(taskId, wireCommand, isReadOnly);
            return true;
        }
    }

    public async Task<McpTaskInfo?> GetTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(taskId))
            return null;

        if (!_tasks.TryGetValue(taskId, out var record))
        {
            McpFeatureLogging.LogTaskGet(taskId, "missing", "missing");
            return null;
        }

        if (_getWaitTimeout > TimeSpan.Zero && !record.TerminalSignal.Task.IsCompleted)
        {
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delayTask = Task.Delay(_getWaitTimeout, delayCts.Token);
            var winner = await Task.WhenAny(record.TerminalSignal.Task, delayTask).ConfigureAwait(false);
            delayCts.Cancel();
            if (winner == delayTask)
                cancellationToken.ThrowIfCancellationRequested();
        }

        var now = _utcNow();
        lock (record.Sync)
        {
            if (IsExpired(record.Info, now))
            {
                _tasks.TryRemove(taskId, out _);
                McpFeatureLogging.LogTaskGet(taskId, "expired", "memory");
                return null;
            }

            McpFeatureLogging.LogTaskGet(taskId, FormatStatus(record.Info.Status), "memory");
            return record.Info;
        }
    }

    public Task SetCompletedAsync(string taskId, JsonElement result, CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        var isError = IsToolErrorResult(result);
        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
                return Task.CompletedTask;

            var afterCancel = record.CancelRequestedAfterDispatch;
            string message;
            if (afterCancel)
            {
                message = isError
                    ? $"Completed with error after cancellation was requested (requestId={taskId}). Inventor could not stop the in-progress STA command; inspect this result, call inventor_health, and verify the document or output files before retrying."
                    : $"Completed after cancellation was requested (requestId={taskId}). Inventor could not stop the in-progress STA command; inspect this result, call inventor_health, and verify the document or output files before retrying.";
            }
            else
            {
                message = isError
                    ? $"Completed with error (requestId={taskId}); inspect this result before retrying."
                    : $"Completed (requestId={taskId}).";
            }

            record.Info = record.Info with
            {
                Status = McpTaskStatus.Completed,
                Result = result,
                StatusMessage = message,
                LastUpdatedAt = _utcNow(),
            };
            McpFeatureLogging.LogTaskComplete(taskId, isError, afterCancel);
        }

        record.TerminalSignal.TrySetResult(true);

        return Task.CompletedTask;
    }

    public Task SetFailedAsync(string taskId, JsonElement error, CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
                return Task.CompletedTask;

            var afterCancel = record.CancelRequestedAfterDispatch;
            var message = afterCancel
                ? $"Failed after cancellation was requested (requestId={taskId}); call inventor_health and inspect the document or output files before retrying."
                : record.Info.StatusMessage;

            record.Info = record.Info with
            {
                Status = McpTaskStatus.Failed,
                Error = error,
                StatusMessage = message,
                LastUpdatedAt = _utcNow(),
            };
            McpFeatureLogging.LogTaskFail(taskId, afterCancel);
        }

        record.TerminalSignal.TrySetResult(true);

        return Task.CompletedTask;
    }

    public Task<bool> SetCancelledAsync(string taskId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(taskId))
            return Task.FromResult(false);

        if (!_tasks.TryGetValue(taskId, out var record))
        {
            McpFeatureLogging.LogTaskCancel(taskId, "missing");
            return Task.FromResult(false);
        }

        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
            {
                McpFeatureLogging.LogTaskCancel(taskId, "terminal");
                return Task.FromResult(false);
            }

            // TASK-CANCEL-HONEST (FC-BUSY-04): once written to the Inventor add-in, the STA command
            // cannot be aborted mid-flight. Keep Working with an honest warning rather than claiming Cancelled.
            if (record.DispatchedToHost)
            {
                record.CancelRequestedAfterDispatch = true;
                record.Info = record.Info with
                {
                    StatusMessage = $"Cancellation requested after dispatch to Inventor (requestId={taskId}). Inventor cannot abort an in-progress STA command; it may still be running or have written files. Wait for the final outcome, call inventor_health, and inspect the document or output files before retrying.",
                    LastUpdatedAt = _utcNow(),
                };
                McpFeatureLogging.LogTaskCancel(taskId, "post_dispatch");
                return Task.FromResult(false);
            }

            record.Info = record.Info with
            {
                Status = McpTaskStatus.Cancelled,
                StatusMessage = $"Cancelled before dispatch to Inventor (requestId={taskId}); nothing started.",
                LastUpdatedAt = _utcNow(),
            };
            McpFeatureLogging.LogTaskCancel(taskId, "pre_dispatch");
        }

        record.TerminalSignal.TrySetResult(true);
        return Task.FromResult(true);
    }

    public Task ResolveInputRequestsAsync(
        string taskId,
        IDictionary<string, InputResponse> inputResponses,
        CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        var resolved = new List<InputResponseReceivedEventArgs>();
        lock (record.Sync)
        {
            if (!IsTerminal(record.Info.Status) && record.Info.InputRequests is { Count: > 0 } currentRequests && inputResponses != null)
            {
                var remaining = currentRequests.ToImmutableDictionary();
                foreach (var kvp in inputResponses)
                {
                    if (remaining.ContainsKey(kvp.Key))
                    {
                        remaining = remaining.Remove(kvp.Key);
                        resolved.Add(new InputResponseReceivedEventArgs
                        {
                            TaskId = taskId,
                            RequestId = kvp.Key,
                            Response = kvp.Value,
                        });
                    }
                }

                record.Info = record.Info with
                {
                    InputRequests = remaining,
                    Status = remaining.Count == 0 ? McpTaskStatus.Working : McpTaskStatus.InputRequired,
                    LastUpdatedAt = _utcNow(),
                };
            }
        }

        foreach (var args in resolved)
            InputResponseReceived?.Invoke(args);

        return Task.CompletedTask;
    }

    public Task SetInputRequestsAsync(
        string taskId,
        IDictionary<string, InputRequest> inputRequests,
        CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
                return Task.CompletedTask;

            var merged = record.Info.InputRequests?.ToImmutableDictionary() ?? ImmutableDictionary<string, InputRequest>.Empty;
            if (inputRequests != null)
            {
                foreach (var kvp in inputRequests)
                    merged = merged.SetItem(kvp.Key, kvp.Value);
            }

            record.Info = record.Info with
            {
                InputRequests = merged,
                Status = McpTaskStatus.InputRequired,
                LastUpdatedAt = _utcNow(),
            };
        }

        return Task.CompletedTask;
    }

    internal static bool IsExpired(McpTaskInfo info, DateTimeOffset now)
        => IsTerminal(info.Status)
            && info.TimeToLive is { } ttl
            && now - info.LastUpdatedAt > ttl;

    internal void SweepExpired(DateTimeOffset now)
    {
        var last = Volatile.Read(ref _lastSweepTicks);
        if (now.UtcTicks - last < SweepIntervalTicks)
            return;
        if (Interlocked.CompareExchange(ref _lastSweepTicks, now.UtcTicks, last) != last)
            return;

        foreach (var kvp in _tasks)
        {
            var expired = false;
            lock (kvp.Value.Sync)
                expired = IsExpired(kvp.Value.Info, now);
            if (expired)
                _tasks.TryRemove(kvp.Key, out _);
        }
    }

    private static bool IsTerminal(McpTaskStatus status)
        => status is McpTaskStatus.Completed or McpTaskStatus.Failed or McpTaskStatus.Cancelled;

    private static string StripInventorPrefix(string command)
        => !string.IsNullOrEmpty(command) && command.StartsWith("inventor_", StringComparison.Ordinal)
            ? command.Substring("inventor_".Length)
            : command ?? "";

    private static bool IsToolErrorResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
            return false;
        if (result.TryGetProperty("isError", out var isErrorProp) && isErrorProp.ValueKind == JsonValueKind.True)
            return true;
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array && content.GetArrayLength() > 0)
        {
            var first = content[0];
            if (first.ValueKind == JsonValueKind.Object
                && first.TryGetProperty("text", out var textProp)
                && textProp.ValueKind == JsonValueKind.String)
            {
                var text = textProp.GetString();
                if (!string.IsNullOrWhiteSpace(text) && text.TrimStart().StartsWith("{", StringComparison.Ordinal))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(text);
                        if (doc.RootElement.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.False)
                            return true;
                    }
                    catch (JsonException) { }
                }
            }
        }
        return false;
    }

    private static string FormatStatus(McpTaskStatus status) => status switch
    {
        McpTaskStatus.Working => "working",
        McpTaskStatus.Completed => "completed",
        McpTaskStatus.Failed => "failed",
        McpTaskStatus.Cancelled => "cancelled",
        McpTaskStatus.InputRequired => "input_required",
        _ => "unknown",
    };
}
