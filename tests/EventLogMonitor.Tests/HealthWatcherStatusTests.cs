using System.Net;
using System.Text.Json;
using Azure.Core;
using EventLogMonitor;
using EventLogMonitor.WebhookReceiver;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace EventLogMonitor.Tests;

public sealed class HealthWatcherStatusTests
{
    [Fact]
    public async Task HealthReportsPerLogWatcherState()
    {
        var snapshotPath = Path.Combine(Path.GetTempPath(), $"eventlogmonitor-watchers-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(snapshotPath, """
{
  "Running": true,
  "Status": "Running",
  "LastStartedAtUtc": "2099-12-01T08:00:00Z",
  "LastStatusUpdatedAtUtc": "2099-12-01T08:00:00Z",
  "LastEventProcessedAtUtc": "2099-12-01T08:00:00Z",
  "Logs": ["Application", "System"],
  "EnabledRuleCount": 1,
  "WatcherStates": [
    {
      "LogName": "Application",
      "Subscribed": true,
      "ConsecutiveFailures": 0
    },
    {
      "LogName": "System",
      "Subscribed": false,
      "ConsecutiveFailures": 2,
      "LastError": "The handle is invalid."
    }
  ]
}
""");

        try
        {
            using var factory = CreateFactory(snapshotPath);
            using var client = factory.CreateClient();
            using var response = await client.GetAsync("/health");
            var payload = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(payload);
            var checks = document.RootElement.GetProperty("checks").EnumerateArray().ToList();

            Assert.Contains(checks, check =>
                check.GetProperty("name").GetString() == "watcher:Application" &&
                check.GetProperty("status").GetString() == "healthy");
            Assert.Contains(checks, check =>
                check.GetProperty("name").GetString() == "watcher:System" &&
                check.GetProperty("status").GetString() == "degraded");
        }
        finally
        {
            if (File.Exists(snapshotPath))
                File.Delete(snapshotPath);
        }
    }

    private static WebApplicationFactory<EventLogMonitor.WebhookReceiver.WebhookReceiverProgram> CreateFactory(string snapshotPath) =>
        new WebApplicationFactory<EventLogMonitor.WebhookReceiver.WebhookReceiverProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseContentRoot(Path.GetFullPath(@"..\..\..\..\..\src\EventLogMonitor.WebhookReceiver", AppContext.BaseDirectory));
            builder.ConfigureServices(services =>
            {
                services.PostConfigure<GraphOptions>(options =>
                {
                    options.TenantId = "tenant";
                    options.ClientId = "client";
                    options.ClientSecret = "secret";
                    options.MailboxAddress = "sender@example.com";
                });
                services.PostConfigure<HealthEndpointOptions>(options =>
                {
                    options.ServiceStatusPath = snapshotPath;
                    options.HeartbeatMaxAgeMinutes = 60;
                    options.LastProcessedEventMaxAgeMinutes = 60;
                });
                services.RemoveAll<TokenCredential>();
                services.AddSingleton<TokenCredential>(new FakeCredential());
            });
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Notifications:Email:Enabled"] = "false",
                    ["Notifications:MailWebhook:Enabled"] = "false",
                    ["Notifications:SmsWebhook:Enabled"] = "false"
                });
            });
        });

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.UtcNow.AddMinutes(30));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }
}
