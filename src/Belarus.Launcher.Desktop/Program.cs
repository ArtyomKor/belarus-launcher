using System.Diagnostics;

using Avalonia;
using ReactiveUI.Avalonia;

using Belarus.Launcher.Core.Exceptions;
using Belarus.Launcher.Core.Logger;
using Belarus.Launcher.Core.Services;
using Belarus.Launcher.Core.Storage;

using Microsoft.Extensions.Logging;

using Serilog;

namespace Belarus.Launcher.Desktop;

internal class Program
{
    // Два лаунчера с одним Steam-аккаунтом ломают Steam-колбэки и P2P.
    // Локальное имя — совместимость со старыми сборками, Global\ — защита между сессиями Windows.
    private const string _mutexName = "Belarus.Launcher.Desktop";
    private const string _globalMutexName = @"Global\Belarus.Launcher.Desktop";
    private static Mutex? _mutex;
    private static Mutex? _globalMutex;
    private static Microsoft.Extensions.Logging.ILogger? _logger;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        var pathLog = Path.Combine(DirectoryStorage.LauncherLogs, FileNameStorage.LauncherLog);
        var factory = LoggerFactory.Create(builder => builder.AddSerilog(LogManager.GetOrCreateLogger(pathLog)));
        _logger = factory.CreateLogger<Program>();

        // Steamworks.NET глотает исключения из колбэков через Console.WriteLine,
        // а у WinExe консоли нет. Перенаправляем Console в лог, чтобы это не терялось.
        Console.SetOut(new LoggerTextWriter(_logger!, LogLevel.Warning));
        Console.SetError(new LoggerTextWriter(_logger!, LogLevel.Error));

        GlobalExceptionHandler.Initialize(_logger);
        _logger.LogInformation("{Info}", InformationPrinter.GetStartupInfo("Belarus Launcher"));
        LogSteamAppIdFiles();

        try
        {
            _mutex = new Mutex(initiallyOwned: false, _mutexName, out bool isLocalMutexCreated);
            _globalMutex = new Mutex(initiallyOwned: false, _globalMutexName, out bool isGlobalMutexCreated);

            if (!isLocalMutexCreated || !isGlobalMutexCreated)
            {
                _logger.LogWarning("Another launcher instance is already running. Steam P2P needs exactly one launcher instance, exiting");

                // Steam мог запустить второй экземпляр с "+connect_lobby <id>":
                // передаём аргументы уже работающему лаунчеру, иначе принятие приглашения "ничего не делает".
                SingleInstanceBridge.TrySendArguments(args, _logger);

                Log.CloseAndFlush();
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create the single-instance mutex");
        }

        LogOtherLauncherInstances();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

        Log.CloseAndFlush();
        _mutex?.Dispose();
        _globalMutex?.Dispose();
        factory.Dispose();
    }

    private static void LogSteamAppIdFiles()
    {
        var directories = new[]
        {
            Directory.GetCurrentDirectory(),
            Path.GetDirectoryName(Environment.ProcessPath) ?? string.Empty,
        };

        foreach (var directory in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(directory))
            {
                continue;
            }

            var path = Path.Combine(directory, "steam_appid.txt");
            try
            {
                if (File.Exists(path))
                {
                    _logger?.LogInformation("steam_appid.txt '{Path}' = '{AppId}'", path, File.ReadAllText(path).Trim());
                }
                else
                {
                    _logger?.LogInformation("steam_appid.txt was not found at '{Path}'", path);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to read '{Path}'", path);
            }
        }
    }

    private static void LogOtherLauncherInstances()
    {
        try
        {
            var processName = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
            if (string.IsNullOrEmpty(processName))
            {
                return;
            }

            var otherProcessIds = Process.GetProcessesByName(processName)
                .Where(process => process.Id != Environment.ProcessId)
                .Select(process => process.Id)
                .ToArray();

            if (otherProcessIds.Length > 0)
            {
                _logger?.LogWarning(
                    "Detected {Count} other launcher process(es) with name '{ProcessName}': {ProcessIds}. Multiple launchers on one Steam account break Steam callbacks and P2P",
                    otherProcessIds.Length,
                    processName,
                    string.Join(", ", otherProcessIds));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to check for other launcher instances");
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .WithInterFont()
                .LogToTrace()
                .UseReactiveUI(rxui =>
                {
                    rxui.WithExceptionHandler(GlobalExceptionHandler.GetObservable());
                });
    }
}
