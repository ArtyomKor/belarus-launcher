using Serilog;
using Serilog.Sinks.SystemConsole.Themes;

namespace Belarus.Launcher.Core.Logger;

public static class LogManager
{
    private static readonly string _outputTemplate = "{Timestamp:HH:mm:ss} [{Level:u3}] [{ThreadName}:{ThreadId}] {Message:lj}{NewLine}{Exception}";
    private static readonly object _syncRoot = new();
    private static ILogger? _sharedLogger;

    /// <summary>
    /// Один общий логгер на процесс. Раньше Program и App создавали два Serilog-синка
    /// на один файл: второй получал lock и писал в LauncherReport-..._001.log,
    /// из-за чего старт и работа приложения оказывались в разных файлах.
    /// </summary>
    public static ILogger GetOrCreateLogger(string pathLog)
    {
        lock (_syncRoot)
        {
            return _sharedLogger ??= CreateLogger(pathLog);
        }
    }

    public static ILogger CreateLogger(string pathLog)
    {
        return BaseLoggerConfiguration(pathLog)
            .CreateLogger();
    }

    public static ILogger CreateLoggerConsole(string pathLog)
    {
        return BaseLoggerConfiguration(pathLog)
            .WriteTo.Console(theme: AnsiConsoleTheme.Code, outputTemplate: _outputTemplate)
            .CreateLogger();
    }

    private static LoggerConfiguration BaseLoggerConfiguration(string pathLog)
    {
        const long fileSizeLimitBytes = 50 * 1024 * 1024;

        return new LoggerConfiguration()
            .Enrich.WithThreadId()
            .Enrich.WithThreadName()
            .Enrich.WithProperty(name: "ThreadName", value: "MainThread")
            .WriteTo.Debug(outputTemplate: _outputTemplate)
            .WriteTo.File(
                $"{pathLog}.log",
                outputTemplate: _outputTemplate,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: fileSizeLimitBytes,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: 5);
    }
}
