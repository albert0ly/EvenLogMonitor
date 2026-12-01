namespace EventLogMonitor.WebhookReceiver;

/// <summary>Multipart email request accepted by the simple send endpoint.</summary>
public sealed record SimpleSendEmailRequest
{
    public List<string>? To { get; init; }
    public List<string>? Cc { get; init; }
    public List<string>? Bcc { get; init; }
    public string? Subject { get; init; }
    public string? Body { get; init; }
    public bool? IsHtml { get; init; }
    public List<IFormFile>? Attachments { get; init; }
}
