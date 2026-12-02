using EventLogMonitor.WebhookReceiver;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<FileLoggingOptions>(builder.Configuration.GetSection("Logging:File"));
builder.Services.AddSerilog((services, loggerConfiguration) =>
{
    loggerConfiguration
        .ApplySharedDefaults(builder.Configuration)
        .WriteConfiguredFile(builder.Configuration, "Logging:File")
        .WriteTo.Console(restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Information);
});

builder.Services.Configure<SmsProviderOptions>(builder.Configuration.GetSection("SmsProvider"));
builder.Services.Configure<GraphOptions>(builder.Configuration.GetSection("Graph"));
builder.Services.Configure<HealthEndpointOptions>(builder.Configuration.GetSection("Health"));
builder.Services.AddSingleton<TokenCredential>(services =>
{
    var options = services.GetRequiredService<IOptions<GraphOptions>>().Value;
    if (string.IsNullOrWhiteSpace(options.TenantId) ||
        string.IsNullOrWhiteSpace(options.ClientId) ||
        string.IsNullOrWhiteSpace(options.ClientSecret) ||
        string.IsNullOrWhiteSpace(options.MailboxAddress))
        throw new InvalidOperationException("Graph TenantId, ClientId, ClientSecret and MailboxAddress must be configured.");
    return new ClientSecretCredential(options.TenantId, options.ClientId, options.ClientSecret);
});
builder.Services.AddSingleton<Func<TokenCredential>>(services => services.GetRequiredService<TokenCredential>);
builder.Services.AddSingleton<IGraphEmailSender, GraphEmailSender>();
builder.Services.AddHttpClient("graph-email", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHttpClient("sms-provider", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<SmsProviderSender>();

var app = builder.Build();

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.MapGet("/", () => Results.Ok("Webhook receiver is running."));
app.MapHealthEndpoint();
app.MapEmailEndpoints();

app.MapPost("/api/sms/webhook", async (SmsWebhookRequest request, SmsProviderSender sender, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Message))
        return Results.BadRequest("User cannot send SMS. Message is required.");

    if (request.PhoneNumbers is null || request.PhoneNumbers.Count == 0)
        return Results.BadRequest("User cannot send SMS. Phone numbers are required.");

    var result = await sender.SendAsync(request, cancellationToken);
    return Results.Ok(result);
});

app.Run();

namespace EventLogMonitor.WebhookReceiver
{
    public partial class WebhookReceiverProgram
    {
    }
}
