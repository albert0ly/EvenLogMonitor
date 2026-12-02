using System.Text.Json;
using Microsoft.Extensions.Options;

namespace EventLogMonitor;

public sealed class ServiceStatusWriter
{
    private readonly string _path;
    private readonly EventLogMonitorOptions _options;
    private readonly object _sync = new();

    public ServiceStatusWriter(IOptions<EventLogMonitorOptions> options)
    {
        _options = options.Value;
        _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "EventLogMonitor", "service-status.json");
    }

    public Task MarkStartedAsync(CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.Running = true;
        snapshot.Status = "Running";
        snapshot.LastStartedAtUtc = DateTimeOffset.UtcNow;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Logs = _options.Logs.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        snapshot.EnabledRuleCount = _options.Rules.Count(r => r.Enabled);
        snapshot.LastError = null;
    }, cancellationToken);

    public Task MarkEventReceivedAsync(CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.LastEventReceivedAtUtc = DateTimeOffset.UtcNow;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Running = true;
        snapshot.Status = "Running";
    }, cancellationToken);

    public Task MarkEventProcessedAsync(CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.LastEventProcessedAtUtc = DateTimeOffset.UtcNow;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Running = true;
        snapshot.Status = "Running";
    }, cancellationToken);

    public Task MarkNotificationAttemptAsync(CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.LastNotificationAttemptAtUtc = DateTimeOffset.UtcNow;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Running = true;
        snapshot.Status = "Running";
    }, cancellationToken);

    public Task MarkNotificationSuccessAsync(CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.LastNotificationSuccessAtUtc = DateTimeOffset.UtcNow;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Running = true;
        snapshot.Status = "Running";
        snapshot.LastError = null;
    }, cancellationToken);

    public Task MarkErrorAsync(string message, CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.LastError = message;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Running = true;
        snapshot.Status = "RunningWithErrors";
    }, cancellationToken);

    public Task MarkStoppedAsync(CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.Running = false;
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
        snapshot.Status = "Stopped";
    }, cancellationToken);

    public Task UpdateWatcherStatesAsync(IReadOnlyList<WatcherLogState> watcherStates, CancellationToken cancellationToken) => WriteAsync(snapshot =>
    {
        snapshot.WatcherStates = watcherStates
            .Select(state => new WatcherStateSnapshot
            {
                LogName = state.LogName,
                Subscribed = state.Subscribed,
                ConsecutiveFailures = state.ConsecutiveFailures,
                LastSubscribeAttemptAtUtc = state.LastSubscribeAttemptAtUtc,
                LastEventReceivedAtUtc = state.LastEventReceivedAtUtc,
                LastFailureAtUtc = state.LastFailureAtUtc,
                LastRecoveredAtUtc = state.LastRecoveredAtUtc,
                LastError = state.LastError
            })
            .ToArray();
        snapshot.LastStatusUpdatedAtUtc = DateTimeOffset.UtcNow;
    }, cancellationToken);

    private Task WriteAsync(Action<ServiceRuntimeSnapshot> apply, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            var snapshot = ReadSnapshot();
            apply(snapshot);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
        }

        return Task.CompletedTask;
    }

    private ServiceRuntimeSnapshot ReadSnapshot()
    {
        if (!File.Exists(_path))
            return new ServiceRuntimeSnapshot();

        try
        {
            return JsonSerializer.Deserialize<ServiceRuntimeSnapshot>(File.ReadAllText(_path)) ?? new ServiceRuntimeSnapshot();
        }
        catch
        {
            return new ServiceRuntimeSnapshot();
        }
    }

    private sealed class ServiceRuntimeSnapshot
    {
        public bool Running { get; set; }
        public string Status { get; set; } = "Unknown";
        public DateTimeOffset? LastStartedAtUtc { get; set; }
        public DateTimeOffset? LastStatusUpdatedAtUtc { get; set; }
        public DateTimeOffset? LastEventReceivedAtUtc { get; set; }
        public DateTimeOffset? LastEventProcessedAtUtc { get; set; }
        public DateTimeOffset? LastNotificationAttemptAtUtc { get; set; }
        public DateTimeOffset? LastNotificationSuccessAtUtc { get; set; }
        public string? LastError { get; set; }
        public string[] Logs { get; set; } = [];
        public int EnabledRuleCount { get; set; }
        public WatcherStateSnapshot[] WatcherStates { get; set; } = [];
    }
}

public sealed class WatcherStateSnapshot
{
    public string LogName { get; set; } = string.Empty;
    public bool Subscribed { get; set; }
    public int ConsecutiveFailures { get; set; }
    public DateTimeOffset? LastSubscribeAttemptAtUtc { get; set; }
    public DateTimeOffset? LastEventReceivedAtUtc { get; set; }
    public DateTimeOffset? LastFailureAtUtc { get; set; }
    public DateTimeOffset? LastRecoveredAtUtc { get; set; }
    public string? LastError { get; set; }
}
