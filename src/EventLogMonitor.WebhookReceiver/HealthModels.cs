namespace EventLogMonitor.WebhookReceiver;

public sealed class HealthEndpointOptions
{
    public string ServiceStatusPath { get; set; } = @"C:\ProgramData\EventLogMonitor\service-status.json";
    public string HealthCheckEmail { get; set; } = string.Empty;
    public string HealthCheckPhone { get; set; } = string.Empty;
    public int HeartbeatMaxAgeMinutes { get; set; } = 15;
    public int LastProcessedEventMaxAgeMinutes { get; set; } = 60;
    public int LastNotificationSuccessMaxAgeMinutes { get; set; } = 120;
}

public sealed class ServiceStatusSnapshot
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

public sealed class NotificationProbeRequest
{
    public List<string>? To { get; init; }
    public string? Subject { get; init; }
    public string? Body { get; init; }
    public bool? IsHtml { get; init; }
}

public sealed class GraphProbeResult
{
    public bool Configured { get; set; }
    public bool TokenAcquired { get; set; }
    public bool SendMailEndpointReachable { get; set; }
    public string? Status { get; set; }
    public string? Detail { get; set; }
}

public sealed class ChannelHealthResult
{
    public string Channel { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public bool Configured { get; set; }
    public bool Checked { get; set; }
    public bool Healthy { get; set; }
    public string Status { get; set; } = "not_checked";
    public string? Detail { get; set; }
    public int? StatusCode { get; set; }
    public object? Response { get; set; }
    public GraphProbeResult? Graph { get; set; }
}

public sealed class HealthReport
{
    public string Status { get; set; } = "unknown";
    public string Mode { get; set; } = "basic";
    public DateTimeOffset CheckedAtUtc { get; set; }
    public string Machine { get; set; } = Environment.MachineName;
    public ServiceHealthSummary Service { get; set; } = new();
    public List<ChannelHealthResult> Notifications { get; set; } = [];
    public List<HealthCheckResultItem> Checks { get; set; } = [];
}

public sealed class ServiceHealthSummary
{
    public string Name { get; set; } = "Event Log Monitor";
    public bool Running { get; set; }
    public bool RegisteredAsWindowsService { get; set; }
    public string Status { get; set; } = "unknown";
    public string? Detail { get; set; }
    public string RuntimeMode { get; set; } = "unknown";
    public ServiceStatusSnapshot? Snapshot { get; set; }
}

public sealed class HealthCheckResultItem
{
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = "unknown";
    public string? Detail { get; set; }
    public string? Remediation { get; set; }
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