using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Azure.Core;
using EventLogMonitor;
using EventLogMonitor.WebhookReceiver;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace EventLogMonitor.Tests;

public sealed class MailWebhookTests
{
    [Fact]
    public async Task EndpointSendsGraphPayloadWithoutSentCopy()
    {
        var graph = new CapturingHandler(HttpStatusCode.Accepted);
        using var factory = CreateFactory(graph);
        using var client = factory.CreateClient();
        using var form = Form(("To", " first@example.com "), ("To", "first@example.com"),
            ("To", "second@example.com"), ("Cc", "cc@example.com"), ("Bcc", "bcc@example.com"),
            ("Subject", "Test subject"), ("Body", "Test body"), ("IsHtml", "false"));
        var attachment = new ByteArrayContent(Encoding.UTF8.GetBytes("contents"));
        attachment.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(attachment, "Attachments", "test.txt");

        using var response = await client.PostAsync("/api/email/simplesend", form);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("https://graph.microsoft.com/v1.0/users/sender%40example.com/sendMail", graph.Uri);
        Assert.Equal("Bearer", graph.Authorization?.Scheme);
        using var document = JsonDocument.Parse(graph.Body!);
        var root = document.RootElement;
        Assert.False(root.GetProperty("saveToSentItems").GetBoolean());
        var message = root.GetProperty("message");
        Assert.Equal("Test subject", message.GetProperty("subject").GetString());
        Assert.Equal("Text", message.GetProperty("body").GetProperty("contentType").GetString());
        Assert.Equal("Test body", message.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal(2, message.GetProperty("toRecipients").GetArrayLength());
        Assert.Equal("cc@example.com", message.GetProperty("ccRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.Equal("bcc@example.com", message.GetProperty("bccRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        var sentFile = message.GetProperty("attachments")[0];
        Assert.Equal("#microsoft.graph.fileAttachment", sentFile.GetProperty("@odata.type").GetString());
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("contents")), sentFile.GetProperty("contentBytes").GetString());
    }

    [Fact]
    public async Task EndpointDefaultsToHtmlAndReportsGraphFailures()
    {
        var graph = new CapturingHandler(HttpStatusCode.BadRequest);
        using var factory = CreateFactory(graph);
        using var client = factory.CreateClient();
        using var form = Form(("To", "user@example.com"), ("Subject", "Test"));
        using var response = await client.PostAsync("/api/email/simplesend", form);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        using var document = JsonDocument.Parse(graph.Body!);
        Assert.Equal("HTML", document.RootElement.GetProperty("message").GetProperty("body").GetProperty("contentType").GetString());
    }

    [Fact]
    public async Task EndpointAcceptsAttachmentAtThreeMiBLimit()
    {
        var graph = new CapturingHandler(HttpStatusCode.Accepted);
        using var factory = CreateFactory(graph);
        using var client = factory.CreateClient();
        using var form = Form(("To", "user@example.com"), ("Subject", "Test"));
        form.Add(new ByteArrayContent(new byte[3 * 1024 * 1024]), "Attachments", "limit.dat");

        using var response = await client.PostAsync("/api/email/simplesend", form);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var document = JsonDocument.Parse(graph.Body!);
        var encoded = document.RootElement.GetProperty("message").GetProperty("attachments")[0].GetProperty("contentBytes").GetString();
        Assert.Equal(3 * 1024 * 1024, Convert.FromBase64String(encoded!).Length);
    }

    [Fact]
    public async Task EndpointRejectsMissingFieldsAndOversizedAttachments()
    {
        var graph = new CapturingHandler(HttpStatusCode.Accepted);
        using var factory = CreateFactory(graph);
        using var client = factory.CreateClient();
        using var noRecipient = Form(("Subject", "Test"));
        using var noSubject = Form(("To", "user@example.com"));
        using var invalidHtml = Form(("To", "user@example.com"), ("Subject", "Test"), ("IsHtml", "invalid"));
        using var bigAttachment = Form(("To", "user@example.com"), ("Subject", "Test"));
        using var bigRequest = Form(("To", "user@example.com"), ("Subject", "Test"));
        bigAttachment.Add(new ByteArrayContent(new byte[3 * 1024 * 1024 + 1]), "Attachments", "large.dat");
        bigRequest.Add(new ByteArrayContent(new byte[10 * 1024 * 1024]), "Attachments", "large.dat");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/email/simplesend", noRecipient)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/email/simplesend", noSubject)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/email/simplesend", invalidHtml)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/email/simplesend", bigAttachment)).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.PostAsync("/api/email/simplesend", bigRequest)).StatusCode);
        Assert.Null(graph.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task MonitorPostsMultipartAndReportsWebhookResult(HttpStatusCode status, bool expected)
    {
        var handler = new CapturingHandler(status);
        var options = new MailWebhookOptions
        {
            Enabled = true,
            To = ["first@example.com", "first@example.com", "second@example.com"],
            Url = "https://receiver.example.com/api/email/simplesend"
        };
        var dispatcher = new NotificationDispatcher(Options.Create(new EmailNotificationOptions()), Options.Create(options), Options.Create(new SmsWebhookOptions()),
            new SingleClientFactory(handler), NullLogger<NotificationDispatcher>.Instance, CreateServiceStatusWriter());
        var rule = new EventRule { Name = "Example", NotifyEmail = true, NotifySms = false };
        var item = new EventSnapshot("host", "Application", 42, "provider", 2, "Error",
            DateTime.UtcNow, 1, "event message", null, []);

        Assert.Equal(expected, await dispatcher.SendAsync(rule, item, CancellationToken.None));
        Assert.Equal(2, handler.ToValues.Count);
        Assert.Contains("event message", handler.Body);
        Assert.Contains("false", handler.Body);
    }

    [Fact]
    public async Task MonitorNotificationFlowsThroughReceiverToGraph()
    {
        var graph = new CapturingHandler(HttpStatusCode.Accepted);
        using var factory = CreateFactory(graph);
        using var client = factory.CreateClient();
        var options = new MailWebhookOptions
        {
            Enabled = true,
            To = ["admin@example.com"],
            Url = new Uri(client.BaseAddress!, "/api/email/simplesend").AbsoluteUri
        };
        var dispatcher = new NotificationDispatcher(Options.Create(new EmailNotificationOptions()), Options.Create(options), Options.Create(new SmsWebhookOptions()),
            new ExistingClientFactory(client), NullLogger<NotificationDispatcher>.Instance, CreateServiceStatusWriter());
        var rule = new EventRule { Name = "Example", NotifyEmail = true, NotifySms = false };
        var item = new EventSnapshot("host", "Application", 42, "provider", 2, "Error",
            DateTime.UtcNow, 1, "event message", null, []);

        Assert.True(await dispatcher.SendAsync(rule, item, CancellationToken.None));
        using var document = JsonDocument.Parse(graph.Body!);
        var message = document.RootElement.GetProperty("message");
        Assert.Equal("[host] Example: Application Event 42", message.GetProperty("subject").GetString());
        Assert.Contains("event message", message.GetProperty("body").GetProperty("content").GetString());
        Assert.Equal("Text", message.GetProperty("body").GetProperty("contentType").GetString());
        Assert.Equal("admin@example.com", message.GetProperty("toRecipients")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.False(document.RootElement.GetProperty("saveToSentItems").GetBoolean());
    }

    [Fact]
    public async Task SmtpFailureDoesNotPreventWebhook()
    {
        var handler = new CapturingHandler(HttpStatusCode.Accepted);
        var smtp = new EmailNotificationOptions { Enabled = true };
        var webhook = new MailWebhookOptions { Enabled = true, Url = "https://receiver.example.com/api/email/simplesend", To = ["user@example.com"] };
        var dispatcher = new NotificationDispatcher(Options.Create(smtp), Options.Create(webhook), Options.Create(new SmsWebhookOptions()),
            new SingleClientFactory(handler), NullLogger<NotificationDispatcher>.Instance, CreateServiceStatusWriter());
        var rule = new EventRule { Name = "Example", NotifyEmail = true, NotifySms = false };
        var item = new EventSnapshot("host", "Application", 42, "provider", 2, "Error",
            DateTime.UtcNow, 1, "event message", null, []);

        Assert.True(await dispatcher.SendAsync(rule, item, CancellationToken.None));
        Assert.NotNull(handler.Body);
    }

    [Fact]
    public async Task BothEnabledChannelsSendIndependently()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var smtpServer = AcceptSmtpAsync(listener, timeout.Token);
            var handler = new CapturingHandler(HttpStatusCode.Accepted);
            var smtp = new EmailNotificationOptions
            {
                Enabled = true, SmtpHost = "127.0.0.1",
                SmtpPort = ((IPEndPoint)listener.LocalEndpoint).Port, EnableSsl = false,
                From = "sender@example.com", To = ["smtp@example.com"]
            };
            var webhook = new MailWebhookOptions
            {
                Enabled = true, Url = "https://receiver.example.com/api/email/simplesend",
                To = ["webhook@example.com"]
            };
            var dispatcher = new NotificationDispatcher(Options.Create(smtp), Options.Create(webhook),
                Options.Create(new SmsWebhookOptions()), new SingleClientFactory(handler), NullLogger<NotificationDispatcher>.Instance, CreateServiceStatusWriter());
            var rule = new EventRule { Name = "Example", NotifyEmail = true, NotifySms = false };
            var item = new EventSnapshot("host", "Application", 42, "provider", 2, "Error",
                DateTime.UtcNow, 1, "event message", null, []);

            Assert.True(await dispatcher.SendAsync(rule, item, timeout.Token));
            Assert.Contains("smtp@example.com", await smtpServer);
            Assert.Equal(["webhook@example.com"], handler.ToValues);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task DisabledRuleDoesNotSendWebhook()
    {
        var handler = new CapturingHandler(HttpStatusCode.Accepted);
        var webhook = new MailWebhookOptions { Enabled = true, Url = "https://receiver.example.com/api/email/simplesend", To = ["user@example.com"] };
        var dispatcher = new NotificationDispatcher(Options.Create(new EmailNotificationOptions()), Options.Create(webhook),
            Options.Create(new SmsWebhookOptions()), new SingleClientFactory(handler), NullLogger<NotificationDispatcher>.Instance, CreateServiceStatusWriter());
        var rule = new EventRule { Name = "Example", NotifyEmail = false, NotifySms = false };
        var item = new EventSnapshot("host", "Application", 42, "provider", 2, "Error",
            DateTime.UtcNow, 1, "event message", null, []);

        Assert.False(await dispatcher.SendAsync(rule, item, CancellationToken.None));
        Assert.Null(handler.Body);
    }

    private static async Task<string> AcceptSmtpAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
        await writer.WriteLineAsync("220 localhost SMTP");
        var message = new StringBuilder();
        var inData = false;
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (inData)
            {
                if (line == ".")
                {
                    await writer.WriteLineAsync("250 accepted");
                    inData = false;
                }
                else
                    message.AppendLine(line);
            }
            else if (line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("354 end with dot");
                inData = true;
            }
            else if (line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync("221 bye");
                break;
            }
            else
                await writer.WriteLineAsync("250 OK");
        }
        return message.ToString();
    }

    [Fact]
    public async Task OpenApiDescribesSimpleSend()
    {
        using var factory = CreateFactory(new CapturingHandler(HttpStatusCode.Accepted));
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var endpoint = document.RootElement.GetProperty("paths").GetProperty("/api/email/simplesend").GetProperty("post");
        Assert.True(endpoint.GetProperty("requestBody").GetProperty("content").TryGetProperty("multipart/form-data", out _));
        Assert.True(endpoint.GetProperty("responses").TryGetProperty("202", out _));
    }

    private static WebApplicationFactory<EventLogMonitor.WebhookReceiver.WebhookReceiverProgram> CreateFactory(CapturingHandler graph) =>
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
                services.RemoveAll<TokenCredential>();
                services.AddSingleton<TokenCredential>(new FakeCredential());
                services.AddHttpClient("graph-email").ConfigurePrimaryHttpMessageHandler(() => graph);
            });
        });

    private static MultipartFormDataContent Form(params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        return form;
    }

    private static ServiceStatusWriter CreateServiceStatusWriter() =>
        new(Options.Create(new EventLogMonitorOptions()));

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.UtcNow.AddMinutes(5));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class ExistingClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class CapturingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public string? Uri { get; private set; }
        public string? Body { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public List<string> ToValues { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri?.AbsoluteUri;
            Authorization = request.Headers.Authorization;
            if (request.Content is MultipartFormDataContent multipart)
            {
                foreach (var part in multipart)
                    if (part.Headers.ContentDisposition?.Name?.Trim('"') == "To")
                        ToValues.Add(await part.ReadAsStringAsync(cancellationToken));
            }
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }
}
