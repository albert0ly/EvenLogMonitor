using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Net.Security;
using System.ServiceProcess;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Options;

namespace EventLogMonitor.WebhookReceiver;

public static class HealthEndpointMapper
{
    public static void MapHealthEndpoint(this WebApplication app)
    {
        app.MapGet("/health", async (
            HttpContext context,
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory,
            SmsProviderSender smsProviderSender,
            Func<TokenCredential> credentialFactory,
            IOptions<GraphOptions> graphOptions,
            IOptions<SmsProviderOptions> smsProviderOptions,
            IOptions<HealthEndpointOptions> healthOptions,
            CancellationToken cancellationToken) =>
        {
            var mode = string.Equals(context.Request.Query["mode"], "full", StringComparison.OrdinalIgnoreCase)
                ? "full"
                : "basic";
            var report = new HealthReport
            {
                Mode = mode,
                CheckedAtUtc = DateTimeOffset.UtcNow
            };

            var serviceSnapshot = await GetServiceStatusAsync(healthOptions.Value.ServiceStatusPath, cancellationToken);
            var service = OperatingSystem.IsWindows()
                ? GetWindowsServiceStatus()
                : (running: false, detail: "Windows service checks are only supported on Windows.");
            var serviceHealthy = service.running || serviceSnapshot?.Running == true;
            report.Service = new ServiceHealthSummary
            {
                Running = serviceHealthy,
                Status = serviceHealthy ? "healthy" : "unhealthy",
                Detail = service.detail,
                Snapshot = serviceSnapshot
            };
            report.Checks.Add(new HealthCheckResultItem
            {
                Name = "eventlogmonitor-service",
                Status = report.Service.Status,
                Detail = service.detail,
                Remediation = serviceHealthy ? null : "Verify the Windows service exists, is installed, and can start under its configured account."
            });

            if (mode == "full")
            {
                report.Notifications.Add(await CheckSmtpAsync(configuration.GetSection("Notifications:Email"), healthOptions.Value, cancellationToken));
                report.Notifications.Add(await CheckMailWebhookAsync(httpClientFactory, graphOptions.Value, credentialFactory, configuration.GetSection("Notifications:MailWebhook"), healthOptions.Value, cancellationToken));
                report.Notifications.Add(await CheckSmsWebhookAsync(httpClientFactory, smsProviderSender, smsProviderOptions.Value, configuration.GetSection("Notifications:SmsWebhook"), healthOptions.Value, cancellationToken));
            }

            AddSnapshotChecks(report, serviceSnapshot, healthOptions.Value, mode == "full", report.Notifications);
            report.Status = ComputeOverallStatus(report);
            var statusCode = report.Status == "healthy"
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable;
            return Results.Json(report, statusCode: statusCode);
        })
        .WithName("Health")
        .WithSummary("Checks Event Log Monitor and notification delivery health")
        .WithDescription("Use /health for basic status and /health?mode=full to probe notification channels.");
    }

    private static void AddSnapshotChecks(HealthReport report, ServiceStatusSnapshot? snapshot, HealthEndpointOptions options, bool fullMode, IReadOnlyCollection<ChannelHealthResult> notifications)
    {
        if (snapshot is null)
        {
            report.Checks.Add(new HealthCheckResultItem
            {
                Name = "service-status-snapshot",
                Status = "degraded",
                Detail = "Service status snapshot file was not found.",
                Remediation = "Start the Windows service and verify it can write to the configured service status path."
            });
            return;
        }

        var now = DateTimeOffset.UtcNow;
        report.Checks.Add(new HealthCheckResultItem
        {
            Name = "enabled-rules",
            Status = snapshot.EnabledRuleCount > 0 ? "healthy" : "degraded",
            Detail = $"Enabled rules: {snapshot.EnabledRuleCount}.",
            Remediation = snapshot.EnabledRuleCount > 0 ? null : "Enable at least one monitoring rule in the service configuration."
        });

        report.Checks.Add(new HealthCheckResultItem
        {
            Name = "configured-logs",
            Status = snapshot.Logs.Length > 0 ? "healthy" : "degraded",
            Detail = snapshot.Logs.Length > 0
                ? $"Logs: {string.Join(", ", snapshot.Logs)}"
                : "No logs are configured.",
            Remediation = snapshot.Logs.Length > 0 ? null : "Configure one or more Windows Event Logs for the monitor to subscribe to."
        });

        AddAgeCheck(report, "service-heartbeat", snapshot.LastStatusUpdatedAtUtc, options.HeartbeatMaxAgeMinutes, now,
            "Service status was updated recently.",
            "Service status snapshot is stale. The service may be hung or not updating health state.");

        AddAgeCheck(report, "last-event-processed", snapshot.LastEventProcessedAtUtc, options.LastProcessedEventMaxAgeMinutes, now,
            "Recent event processing activity detected.",
            "No event has been processed within the configured threshold.");

        if (fullMode && notifications.Any(channel => channel.Enabled))
        {
            AddAgeCheck(report, "last-notification-success", snapshot.LastNotificationSuccessAtUtc, options.LastNotificationSuccessMaxAgeMinutes, now,
                "Notification success timestamp is recent.",
                "No successful notification was recorded within the configured threshold.");
        }

        if (snapshot.LastStartedAtUtc is not null)
        {
            report.Checks.Add(new HealthCheckResultItem
            {
                Name = "service-start-time",
                Status = "healthy",
                Detail = $"Last started at {snapshot.LastStartedAtUtc:O}."
            });
        }

        if (!string.IsNullOrWhiteSpace(snapshot.LastError))
        {
            report.Checks.Add(new HealthCheckResultItem
            {
                Name = "service-last-error",
                Status = "degraded",
                Detail = snapshot.LastError,
                Remediation = "Review the service logs and fix the last recorded processing or delivery error."
            });
        }
    }

    private static void AddAgeCheck(
        HealthReport report,
        string name,
        DateTimeOffset? value,
        int maxAgeMinutes,
        DateTimeOffset now,
        string healthyMessage,
        string staleMessage)
    {
        if (maxAgeMinutes <= 0)
            return;

        if (value is null)
        {
            report.Checks.Add(new HealthCheckResultItem
            {
                Name = name,
                Status = "degraded",
                Detail = "No timestamp has been recorded yet.",
                Remediation = GetRemediation(name)
            });
            return;
        }

        var age = now - value.Value;
        var status = age <= TimeSpan.FromMinutes(maxAgeMinutes) ? "healthy" : "degraded";
        report.Checks.Add(new HealthCheckResultItem
        {
            Name = name,
            Status = status,
            Detail = status == "healthy"
                ? $"{healthyMessage} Last value: {value:O}; age: {age.TotalMinutes:F1} minutes."
                : $"{staleMessage} Last value: {value:O}; age: {age.TotalMinutes:F1} minutes; threshold: {maxAgeMinutes} minutes.",
            Remediation = status == "healthy" ? null : GetRemediation(name)
        });
    }

    private static string? GetRemediation(string name) => name switch
    {
        "service-heartbeat" => "Check whether the Windows service is hung, blocked on Event Log access, or unable to update its status file.",
        "last-event-processed" => "Confirm new Windows events are arriving and that at least one enabled rule can process them.",
        "last-notification-success" => "Verify notification credentials, webhook URLs, and downstream provider availability.",
        _ => null
    };

    private static async Task<ServiceStatusSnapshot?> GetServiceStatusAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return null;

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<ServiceStatusSnapshot>(stream, cancellationToken: cancellationToken);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (bool running, string detail) GetWindowsServiceStatus()
    {
        if (!OperatingSystem.IsWindows())
            return (false, "Windows service checks are only supported on Windows.");

        try
        {
            using var controller = new ServiceController("Event Log Monitor");
            return (controller.Status == ServiceControllerStatus.Running, $"Windows service status: {controller.Status}.");
        }
        catch (InvalidOperationException ex)
        {
            return (false, $"Windows service query failed: {ex.Message}");
        }
    }

    private static async Task<ChannelHealthResult> CheckSmtpAsync(IConfiguration configuration, HealthEndpointOptions healthOptions, CancellationToken cancellationToken)
    {
        var result = new ChannelHealthResult { Channel = "email" };
        var enabled = configuration.GetValue<bool>("Enabled");
        result.Enabled = enabled;
        if (!enabled)
        {
            result.Status = "disabled";
            result.Healthy = true;
            result.Detail = "SMTP notification channel is disabled.";
            result.Response = new { remediation = "Enable Notifications:Email only if SMTP delivery is required." };
            return result;
        }

        var host = configuration["SmtpHost"];
        var from = configuration["From"];
        var recipients = configuration.GetSection("To").Get<string[]>() ?? [];
        var healthRecipient = string.IsNullOrWhiteSpace(healthOptions.HealthCheckEmail)
            ? recipients.FirstOrDefault()
            : healthOptions.HealthCheckEmail;
        result.Configured = !string.IsNullOrWhiteSpace(host) && !string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(healthRecipient);
        result.Checked = true;

        if (!result.Configured)
        {
            result.Status = "degraded";
            result.Detail = "SMTP is enabled but SmtpHost, From, or health check recipient is missing.";
            result.Response = new { remediation = "Set Notifications:Email:SmtpHost, From, and Health:HealthCheckEmail (or a default To recipient)." };
            return result;
        }

        try
        {
            var port = configuration.GetValue("SmtpPort", 587);
            using var client = new System.Net.Sockets.TcpClient();
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(host!, port, connectCts.Token);

            var enableSsl = configuration.GetValue("EnableSsl", true);
            if (port == 465)
            {
                using var sslStream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false, static (_, _, _, _) => true);
                await sslStream.AuthenticateAsClientAsync(host!);
            }

            await SendSmtpHealthMessageAsync(configuration, from!, healthRecipient!, cancellationToken);
            result.Healthy = true;
            result.Status = "healthy";
            result.Detail = $"SMTP health email sent to {healthRecipient} via {host}:{port}.";
        }
        catch (Exception ex)
        {
            result.Status = "unhealthy";
            result.Detail = ex.Message;
            result.Response = new { remediation = "Verify SMTP connectivity, TLS mode, credentials, and recipient configuration." };
        }

        return result;
    }

    private static async Task SendSmtpHealthMessageAsync(IConfiguration configuration, string from, string to, CancellationToken cancellationToken)
    {
        using var mail = new MailMessage
        {
            From = new MailAddress(from),
            Subject = $"EventLogMonitor SMTP health check {DateTimeOffset.UtcNow:O}",
            Body = "This is an automated SMTP health check message.",
            IsBodyHtml = false
        };
        mail.To.Add(to);

        using var client = new SmtpClient(configuration["SmtpHost"], configuration.GetValue("SmtpPort", 587))
        {
            EnableSsl = configuration.GetValue("EnableSsl", true),
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false
        };

        var userName = configuration["UserName"];
        if (!string.IsNullOrWhiteSpace(userName))
            client.Credentials = new NetworkCredential(userName, configuration["Password"]);

        await client.SendMailAsync(mail, cancellationToken);
    }

    private static async Task<ChannelHealthResult> CheckMailWebhookAsync(
        IHttpClientFactory httpClientFactory,
        GraphOptions graphOptions,
        Func<TokenCredential> credentialFactory,
        IConfiguration configuration,
        HealthEndpointOptions healthOptions,
        CancellationToken cancellationToken)
    {
        var result = new ChannelHealthResult { Channel = "mailWebhook" };
        var enabled = configuration.GetValue<bool>("Enabled");
        result.Enabled = enabled;
        if (!enabled)
        {
            result.Status = "disabled";
            result.Healthy = true;
            result.Detail = "Mail webhook channel is disabled.";
            result.Response = new { remediation = "Enable Notifications:MailWebhook only when Graph-based mail delivery is needed." };
            return result;
        }

        var url = configuration["Url"];
        var recipients = configuration.GetSection("To").Get<string[]>() ?? [];
        var probeRecipient = string.IsNullOrWhiteSpace(healthOptions.HealthCheckEmail) ? recipients.FirstOrDefault() : healthOptions.HealthCheckEmail;
        result.Configured = Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(probeRecipient);
        result.Checked = true;

        if (!result.Configured)
        {
            result.Status = "degraded";
            result.Detail = "Mail webhook is enabled but Url or health check recipient is missing.";
            result.Response = new { remediation = "Set Notifications:MailWebhook:Url and Health:HealthCheckEmail (or a default MailWebhook recipient)." };
            return result;
        }

        result.Graph = await ProbeGraphAsync(graphOptions, credentialFactory, cancellationToken);

        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(probeRecipient!), "To");
            content.Add(new StringContent($"EventLogMonitor health check {DateTimeOffset.UtcNow:O}"), "Subject");
            content.Add(new StringContent("This is an automated health check message."), "Body");
            content.Add(new StringContent("false"), "IsHtml");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            using var response = await httpClientFactory.CreateClient("graph-email").SendAsync(request, cancellationToken);
            result.StatusCode = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            result.Response = string.IsNullOrWhiteSpace(body) ? null : body;
            result.Healthy = response.IsSuccessStatusCode;
            result.Status = response.IsSuccessStatusCode ? "healthy" : "unhealthy";
            result.Detail = response.IsSuccessStatusCode
                ? "Mail webhook accepted the health check message."
                : $"Mail webhook returned {(int)response.StatusCode} {response.ReasonPhrase}.";
        }
        catch (Exception ex)
        {
            result.Status = "unhealthy";
            result.Detail = ex.Message;
            result.Response = new { remediation = "Verify webhook reachability, Graph credentials, and receiver application settings." };
        }

        return result;
    }

    private static async Task<GraphProbeResult> ProbeGraphAsync(GraphOptions options, Func<TokenCredential> credentialFactory, CancellationToken cancellationToken)
    {
        var result = new GraphProbeResult
        {
            Configured = !string.IsNullOrWhiteSpace(options.TenantId) &&
                         !string.IsNullOrWhiteSpace(options.ClientId) &&
                         !string.IsNullOrWhiteSpace(options.ClientSecret) &&
                         !string.IsNullOrWhiteSpace(options.MailboxAddress)
        };

        if (!result.Configured)
        {
            result.Status = "degraded";
            result.Detail = "Graph credentials or mailbox address are missing.";
            return result;
        }

        try
        {
            var token = await credentialFactory().GetTokenAsync(new TokenRequestContext(["https://graph.microsoft.com/.default"]), cancellationToken);
            result.TokenAcquired = !string.IsNullOrWhiteSpace(token.Token);
            result.SendMailEndpointReachable = true;
            result.Status = result.TokenAcquired ? "healthy" : "degraded";
            result.Detail = result.TokenAcquired
                ? $"Graph token acquired for mailbox {options.MailboxAddress}."
                : "Graph token was empty.";
        }
        catch (Exception ex)
        {
            result.Status = "unhealthy";
            result.Detail = ex.Message;
        }

        return result;
    }

    private static async Task<ChannelHealthResult> CheckSmsWebhookAsync(
        IHttpClientFactory httpClientFactory,
        SmsProviderSender smsProviderSender,
        SmsProviderOptions smsProviderOptions,
        IConfiguration configuration,
        HealthEndpointOptions healthOptions,
        CancellationToken cancellationToken)
    {
        var result = new ChannelHealthResult { Channel = "smsWebhook" };
        var enabled = configuration.GetValue<bool>("Enabled");
        result.Enabled = enabled;
        if (!enabled)
        {
            result.Status = "disabled";
            result.Healthy = true;
            result.Detail = "SMS webhook channel is disabled.";
            result.Response = new { remediation = "Enable Notifications:SmsWebhook only when SMS delivery is required." };
            return result;
        }

        var url = configuration["Url"];
        var configuredPhones = configuration.GetSection("PhoneNumbers").Get<string[]>() ?? [];
        var phone = string.IsNullOrWhiteSpace(healthOptions.HealthCheckPhone) ? configuredPhones.FirstOrDefault() : healthOptions.HealthCheckPhone;
        result.Configured = Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(phone);
        result.Checked = true;

        if (!result.Configured)
        {
            result.Status = "degraded";
            result.Detail = "SMS webhook is enabled but Url or health check phone is missing.";
            result.Response = new { remediation = "Set Notifications:SmsWebhook:Url and Health:HealthCheckPhone (or a default phone number)." };
            return result;
        }

        var request = new SmsWebhookRequest
        {
            Message = $"EventLogMonitor health check {DateTimeOffset.UtcNow:O}",
            PhoneNumbers = [phone!],
            Subject = "EventLogMonitor health check",
            Rule = "Health check",
            Machine = Environment.MachineName,
            Log = "Health",
            EventId = 0,
            Provider = "HealthEndpoint",
            Time = DateTimeOffset.UtcNow.ToString("O")
        };

        try
        {
            using var response = await httpClientFactory.CreateClient().PostAsJsonAsync(uri, request, cancellationToken);
            result.StatusCode = (int)response.StatusCode;
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            result.Response = string.IsNullOrWhiteSpace(body) ? null : body;
            result.Healthy = response.IsSuccessStatusCode;
            result.Status = response.IsSuccessStatusCode ? "healthy" : "unhealthy";
            result.Detail = response.IsSuccessStatusCode
                ? "SMS webhook accepted the health check message."
                : $"SMS webhook returned {(int)response.StatusCode} {response.ReasonPhrase}.";

            if (response.IsSuccessStatusCode)
            {
                var providerEnabled = smsProviderOptions.Enabled;
                result.Detail += providerEnabled
                    ? " Downstream provider is enabled."
                    : " Downstream provider is disabled.";

                var providerProbe = await smsProviderSender.SendAsync(request, cancellationToken);
                result.Response = providerProbe;
            }
        }
        catch (Exception ex)
        {
            result.Status = "unhealthy";
            result.Detail = ex.Message;
            result.Response = new { remediation = "Verify SMS webhook reachability, provider credentials, and downstream SMS provider availability." };
        }

        return result;
    }

    private static string ComputeOverallStatus(HealthReport report)
    {
        var statuses = report.Checks.Select(check => check.Status)
            .Concat(report.Notifications.Select(check => check.Status))
            .Append(report.Service.Status)
            .ToArray();

        if (statuses.Contains("unhealthy", StringComparer.OrdinalIgnoreCase))
            return "unhealthy";
        if (statuses.Contains("degraded", StringComparer.OrdinalIgnoreCase))
            return "degraded";
        return "healthy";
    }
}
