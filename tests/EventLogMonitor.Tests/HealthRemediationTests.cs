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

public sealed class HealthRemediationTests
{
    [Fact]
    public async Task HealthIncludesRemediationForDegradedChecks()
    {
        var snapshotPath = Path.Combine(Path.GetTempPath(), $"eventlogmonitor-remediation-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(snapshotPath, """
{
  "Running": true,
  "Status": "Running",
  "LastStartedAtUtc": "2026-12-01T08:00:00Z",
  "LastStatusUpdatedAtUtc": "2026-12-01T08:00:00Z",
  "LastEventProcessedAtUtc": "2026-12-01T08:00:00Z",
  "Logs": [],
  "EnabledRuleCount": 0,
  "LastError": "Sample error"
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
                check.GetProperty("name").GetString() == "enabled-rules" &&
                !string.IsNullOrWhiteSpace(check.GetProperty("remediation").GetString()));
            Assert.Contains(checks, check =>
                check.GetProperty("name").GetString() == "configured-logs" &&
                !string.IsNullOrWhiteSpace(check.GetProperty("remediation").GetString()));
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
                    options.HeartbeatMaxAgeMinutes = 1;
                    options.LastProcessedEventMaxAgeMinutes = 1;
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
