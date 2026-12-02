using System.Text.Json;

namespace EventLogMonitor;

public sealed class WatcherStatusTracker
{
    private readonly object _sync = new();
    private readonly Dictionary<string, WatcherLogState> _states = new(StringComparer.OrdinalIgnoreCase);

    public void MarkSubscribed(string logName)
    {
        lock (_sync)
        {
            var state = GetOrCreate(logName);
            state.LogName = logName;
            state.Subscribed = true;
            state.ConsecutiveFailures = 0;
            state.LastSubscribeAttemptAtUtc = DateTimeOffset.UtcNow;
            state.LastRecoveredAtUtc = DateTimeOffset.UtcNow;
            state.LastError = null;
        }
    }

    public void MarkSubscribeFailed(string logName, string error)
    {
        lock (_sync)
        {
            var state = GetOrCreate(logName);
            state.LogName = logName;
            state.Subscribed = false;
            state.LastSubscribeAttemptAtUtc = DateTimeOffset.UtcNow;
            state.ConsecutiveFailures++;
            state.LastError = error;
        }
    }

    public void MarkReadSuccess(string logName)
    {
        lock (_sync)
        {
            var state = GetOrCreate(logName);
            state.LogName = logName;
            state.Subscribed = true;
            state.LastEventReceivedAtUtc = DateTimeOffset.UtcNow;
            state.ConsecutiveFailures = 0;
            state.LastError = null;
        }
    }

    public int MarkReadFailure(string logName, string error)
    {
        lock (_sync)
        {
            var state = GetOrCreate(logName);
            state.LogName = logName;
            state.Subscribed = false;
            state.LastFailureAtUtc = DateTimeOffset.UtcNow;
            state.ConsecutiveFailures++;
            state.LastError = error;
            return state.ConsecutiveFailures;
        }
    }

    public IReadOnlyList<WatcherLogState> Snapshot()
    {
        lock (_sync)
        {
            return _states.Values
                .Select(state => new WatcherLogState(state.LogName)
                {
                    Subscribed = state.Subscribed,
                    ConsecutiveFailures = state.ConsecutiveFailures,
                    LastSubscribeAttemptAtUtc = state.LastSubscribeAttemptAtUtc,
                    LastEventReceivedAtUtc = state.LastEventReceivedAtUtc,
                    LastFailureAtUtc = state.LastFailureAtUtc,
                    LastRecoveredAtUtc = state.LastRecoveredAtUtc,
                    LastError = state.LastError
                })
                .OrderBy(state => state.LogName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    private WatcherLogState GetOrCreate(string logName)
    {
        if (_states.TryGetValue(logName, out var state))
            return state;

        state = new WatcherLogState(logName);
        _states[logName] = state;
        return state;
    }
}

public sealed class WatcherLogState
{
    public WatcherLogState(string logName)
    {
        LogName = logName;
    }

    public string LogName { get; set; }
    public bool Subscribed { get; set; }
    public int ConsecutiveFailures { get; set; }
    public DateTimeOffset? LastSubscribeAttemptAtUtc { get; set; }
    public DateTimeOffset? LastEventReceivedAtUtc { get; set; }
    public DateTimeOffset? LastFailureAtUtc { get; set; }
    public DateTimeOffset? LastRecoveredAtUtc { get; set; }
    public string? LastError { get; set; }
}
