namespace EventLogMonitor.WebhookReceiver;

public sealed class GraphOptions
{
    public string TenantId { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string MailboxAddress { get; set; } = "";
}
