using System.Net.Http.Headers;
using System.Net.Http.Json;
using Azure.Core;
using Microsoft.Extensions.Options;

namespace EventLogMonitor.WebhookReceiver;

public interface IGraphEmailSender
{
    Task SendAsync(SimpleSendEmailRequest request, CancellationToken cancellationToken);
}

public sealed class GraphEmailSender(
    IOptions<GraphOptions> options,
    IHttpClientFactory httpClientFactory,
    Func<TokenCredential> credentialFactory) : IGraphEmailSender
{
    private readonly GraphOptions _options = options.Value;

    public async Task SendAsync(SimpleSendEmailRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.TenantId) ||
            string.IsNullOrWhiteSpace(_options.ClientId) ||
            string.IsNullOrWhiteSpace(_options.ClientSecret) ||
            string.IsNullOrWhiteSpace(_options.MailboxAddress))
            throw new InvalidOperationException("Graph TenantId, ClientId, ClientSecret and MailboxAddress must be configured.");

        var attachments = new List<object>();
        foreach (var file in (request.Attachments ?? []).Where(file => file.Length > 0))
        {
            await using var stream = file.OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken);
            attachments.Add(new Dictionary<string, object>
            {
                ["@odata.type"] = "#microsoft.graph.fileAttachment",
                ["name"] = file.FileName,
                ["contentType"] = string.IsNullOrWhiteSpace(file.ContentType) ? "application/octet-stream" : file.ContentType,
                ["contentBytes"] = Convert.ToBase64String(buffer.ToArray())
            });
        }

        var token = await credentialFactory().GetTokenAsync(
            new TokenRequestContext(["https://graph.microsoft.com/.default"]), cancellationToken);
        var payload = new
        {
            message = new
            {
                subject = request.Subject,
                body = new { contentType = request.IsHtml != false ? "HTML" : "Text", content = request.Body ?? "" },
                toRecipients = ToRecipients(request.To),
                ccRecipients = ToRecipients(request.Cc),
                bccRecipients = ToRecipients(request.Bcc),
                attachments
            },
            saveToSentItems = false
        };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(_options.MailboxAddress)}/sendMail");
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        httpRequest.Content = JsonContent.Create(payload);
        using var response = await httpClientFactory.CreateClient("graph-email").SendAsync(httpRequest, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static object[] ToRecipients(IEnumerable<string>? addresses) =>
        (addresses ?? []).Where(address => !string.IsNullOrWhiteSpace(address))
            .Select(address => address.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(address => (object)new { emailAddress = new { address } })
            .ToArray();
}
