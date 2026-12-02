using Serilog;
using Serilog.Events;
using Serilog.Settings.Configuration;

namespace EventLogMonitor.WebhookReceiver;

public sealed class FileLoggingOptions
{
    public bool Enabled { get; set; }
    public string Path { get; set; } = @"C:\ProgramData\EventLogMonitor\Logs\webhookreceiver-.log";
    public RollingInterval RollingInterval { get; set; } = RollingInterval.Day;
    public bool RollOnFileSizeLimit { get; set; } = true;
    public long? FileSizeLimitBytes { get; set; } = 10 * 1024 * 1024;
    public int? RetainedFileCountLimit { get; set; } = 14;
    public bool Shared { get; set; }
    public string OutputTemplate { get; set; } = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}";
}

public static class SerilogSetup
{
    public const string LoggingSectionName = "Serilog";

    public static LoggerConfiguration ApplySharedDefaults(this LoggerConfiguration loggerConfiguration, IConfiguration configuration)
    {
        loggerConfiguration
            .ReadFrom.Configuration(configuration, new ConfigurationReaderOptions
            {
                SectionName = LoggingSectionName
            })
            .Enrich.FromLogContext();

        return loggerConfiguration;
    }

    public static LoggerConfiguration WriteConfiguredFile(this LoggerConfiguration loggerConfiguration, IConfiguration configuration, string sectionPath)
    {
        var options = new FileLoggingOptions();
        configuration.GetSection(sectionPath).Bind(options);
        if (!options.Enabled)
            return loggerConfiguration;

        var fullPath = Environment.ExpandEnvironmentVariables(options.Path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        return loggerConfiguration.WriteTo.File(
            path: fullPath,
            rollingInterval: options.RollingInterval,
            rollOnFileSizeLimit: options.RollOnFileSizeLimit,
            fileSizeLimitBytes: options.FileSizeLimitBytes,
            retainedFileCountLimit: options.RetainedFileCountLimit,
            shared: options.Shared,
            outputTemplate: options.OutputTemplate);
    }
}
