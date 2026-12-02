using System.Net;
using System.Text.Json;
using Azure.Core;
using EventLogMonitor;
using EventLogMonitor.WebhookReceiver;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace EventLogMonitor.Tests;

public sealed class HealthEndpointTests
{
    [Fact]
    public async Task BasicHealthReturnsServiceUnavailableWhenServiceSnapshotMissing()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unhealthy", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("basic", document.RootElement.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task FullHealthChecksNotificationChannels()
    {
        var snapshotPath = Path.Combine(Path.GetTempPath(), $"eventlogmonitor-health-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(snapshotPath, """
{
  "Running": true,
  "Status": "Running",
  "LastStartedAtUtc": "2026-12-01T08:00:00Z",
  "LastStatusUpdatedAtUtc": "2099-12-01T08:00:00Z",
  "LastEventProcessedAtUtc": "2099-12-01T08:00:00Z",
  "LastNotificationSuccessAtUtc": "2099-12-01T08:00:00Z",
  "Logs": ["Application", "System"],
  "EnabledRuleCount": 2
}
""");

        try
        {
            using var factory = CreateFactory(snapshotPath);
            using var client = factory.CreateClient();

            using var response = await client.GetAsync("/health?mode=full");
            var payload = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            using var document = JsonDocument.Parse(payload);
            Assert.Equal("degraded", document.RootElement.GetProperty("status").GetString());
            Assert.Equal(3, document.RootElement.GetProperty("notifications").GetArrayLength());
        }
        finally
        {
            if (File.Exists(snapshotPath))
                File.Delete(snapshotPath);
        }
    }

    private static WebApplicationFactory<EventLogMonitor.WebhookReceiver.WebhookReceiverProgram> CreateFactory(string? snapshotPath = null) =>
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
                    options.ServiceStatusPath = snapshotPath ?? Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json");
                    options.HealthCheckEmail = "health@example.com";
                    options.HealthCheckPhone = "+15550000000";
                    options.HeartbeatMaxAgeMinutes = 15;
                    options.LastProcessedEventMaxAgeMinutes = 60;
                    options.LastNotificationSuccessMaxAgeMinutes = 120;
                });
                services.PostConfigure<SmsProviderOptions>(options =>
                {
                    options.Enabled = false;
                    options.Url = "https://sms.example.com/api/send";
                });
                services.RemoveAll<TokenCredential>();
                services.RemoveAll<IHttpClientFactory>();
                services.AddSingleton<IHttpClientFactory>(new DefaultHttpClientFactory(new SuccessHandler()));
                services.AddSingleton<TokenCredential>(new FakeCredential());
                services.AddHttpClient("graph-email").ConfigurePrimaryHttpMessageHandler(() => new SuccessHandler());
                services.AddHttpClient("sms-provider").ConfigurePrimaryHttpMessageHandler(() => new SuccessHandler());
                services.AddTransient(_ => new DefaultHttpClientFactory(new SuccessHandler()));
            });
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Notifications:Email:Enabled"] = "false",
                    ["Notifications:Email:Enabled"] = "false",
                    ["Notifications:MailWebhook:Enabled"] = "true",
                    ["Notifications:MailWebhook:Url"] = "https://localhost/api/email/simplesend",
                    ["Notifications:SmsWebhook:Enabled"] = "true",
                    ["Notifications:SmsWebhook:Url"] = "https://localhost/api/sms/webhook",
                    ["Notifications:SmsWebhook:PhoneNumbers:0"] = "+15550000000"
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

    private sealed class SuccessHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}")
            });
    }

    private sealed class DefaultHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
