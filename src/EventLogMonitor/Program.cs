using EventLogMonitor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});

builder.Services.Configure<FileLoggingOptions>(builder.Configuration.GetSection("Logging:File"));
builder.Services.Configure<EventLogSinkOptions>(builder.Configuration.GetSection("Logging:EventLog"));

builder.Services.AddSerilog((services, loggerConfiguration) =>
{
    loggerConfiguration
        .ApplySharedDefaults(builder.Configuration)
        .WriteConfiguredFile(builder.Configuration, "Logging:File")
        .WriteConfiguredEventLog(builder.Configuration, "Logging:EventLog");
});

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Event Log Monitor";
});

builder.Services.Configure<EventLogMonitorOptions>(builder.Configuration.GetSection("EventLogMonitor"));
builder.Services.Configure<EmailNotificationOptions>(builder.Configuration.GetSection("Notifications:Email"));
builder.Services.Configure<MailWebhookOptions>(builder.Configuration.GetSection("Notifications:MailWebhook"));
builder.Services.Configure<SmsWebhookOptions>(builder.Configuration.GetSection("Notifications:SmsWebhook"));
builder.Services.AddHttpClient("sms-webhook", client =>
{
    client.Timeout = TimeSpan.FromSeconds(20);
}).ConfigurePrimaryHttpMessageHandler(services =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<SmsWebhookOptions>>().Value;
    var handler = new HttpClientHandler();
    if (options.IgnoreCertificateErrors)
        handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
    return handler;
});
builder.Services.AddHttpClient("mail-webhook", client =>
{
    client.Timeout = TimeSpan.FromSeconds(90);
}).ConfigurePrimaryHttpMessageHandler(services =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<MailWebhookOptions>>().Value;
    var handler = new HttpClientHandler { AllowAutoRedirect = false };
    if (options.IgnoreCertificateErrors)
        handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
    return handler;
});
builder.Services.AddSingleton<ServiceStatusWriter>();
builder.Services.AddSingleton<WatcherStatusTracker>();
builder.Services.AddSingleton<NotificationDispatcher>();
builder.Services.AddSingleton<IisWorkerProcessMap>();
builder.Services.AddHostedService<IisWorkerProcessMap>(sp => sp.GetRequiredService<IisWorkerProcessMap>());
builder.Services.AddHostedService<EventLogMonitorWorker>();

await builder.Build().RunAsync();

namespace EventLogMonitor
{
    public partial class MonitorProgram
    {
    }
}
