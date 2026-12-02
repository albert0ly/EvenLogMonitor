using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Settings.Configuration;

namespace EventLogMonitor;

public sealed class FileLoggingOptions
{
    public bool Enabled { get; set; }
    public string Path { get; set; } = @"C:\ProgramData\EventLogMonitor\Logs\eventlogmonitor-.log";
    public RollingInterval RollingInterval { get; set; } = RollingInterval.Day;
    public bool RollOnFileSizeLimit { get; set; } = true;
    public long? FileSizeLimitBytes { get; set; } = 10 * 1024 * 1024;
    public int? RetainedFileCountLimit { get; set; } = 14;
    public bool Shared { get; set; } = false;
    public string OutputTemplate { get; set; } = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext} {Message:lj}{NewLine}{Exception}";
}

public sealed class EventLogSinkOptions
{
    public bool Enabled { get; set; } = true;
    public string LogName { get; set; } = "Application";
    public string SourceName { get; set; } = "EventLogMonitor";
    public LogEventLevel RestrictedToMinimumLevel { get; set; } = LogEventLevel.Information;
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
        return loggerConfiguration.WriteConfiguredFile(options);
    }

    public static LoggerConfiguration WriteConfiguredFile(this LoggerConfiguration loggerConfiguration, FileLoggingOptions options)
    {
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

    public static LoggerConfiguration WriteConfiguredEventLog(this LoggerConfiguration loggerConfiguration, IConfiguration configuration, string sectionPath)
    {
        var options = new EventLogSinkOptions();
        configuration.GetSection(sectionPath).Bind(options);
        return loggerConfiguration.WriteConfiguredEventLog(options);
    }

    public static LoggerConfiguration WriteConfiguredEventLog(this LoggerConfiguration loggerConfiguration, EventLogSinkOptions options)
    {
        if (!options.Enabled)
            return loggerConfiguration;

        return loggerConfiguration.WriteTo.EventLog(
            source: options.SourceName,
            manageEventSource: false,
            logName: options.LogName,
            restrictedToMinimumLevel: options.RestrictedToMinimumLevel,
            outputTemplate: "{Message:lj}{NewLine}{Exception}");
    }
}
