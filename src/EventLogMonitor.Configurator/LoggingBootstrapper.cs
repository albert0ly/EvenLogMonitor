using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serilog;

namespace EventLogMonitor.Configurator;

internal static class LoggingBootstrapper
{
    public static ILoggerFactory CreateLoggerFactory(string? configPath)
    {
        var configuration = BuildConfiguration(configPath);
        var logger = new LoggerConfiguration()
            .ApplySharedDefaults(configuration)
            .WriteConfiguredFile(configuration, "Logging:File")
            .WriteTo.Debug()
            .CreateLogger();

        return LoggerFactory.Create(builder => builder.AddSerilog(logger, dispose: true));
    }

    private static IConfiguration BuildConfiguration(string? configPath)
    {
        var builder = new ConfigurationBuilder();
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            var fullPath = Path.GetFullPath(configPath);
            var directory = Path.GetDirectoryName(fullPath);
            var fileName = Path.GetFileName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory) && File.Exists(fullPath))
            {
                builder.SetBasePath(directory);
                builder.AddJsonFile(fileName, optional: false, reloadOnChange: true);
                return builder.Build();
            }
        }

        builder.SetBasePath(AppContext.BaseDirectory);
        builder.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
        return builder.Build();
    }
}
