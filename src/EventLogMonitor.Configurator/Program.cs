using System.Windows.Forms;
using Microsoft.Extensions.Logging;

namespace EventLogMonitor.Configurator;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var configPath = args.Length > 0 ? args[0] : null;
        using var loggerFactory = LoggingBootstrapper.CreateLoggerFactory(configPath);
        var logger = loggerFactory.CreateLogger<MainForm>();
        Application.Run(new MainForm(configPath, logger));
    }
}
