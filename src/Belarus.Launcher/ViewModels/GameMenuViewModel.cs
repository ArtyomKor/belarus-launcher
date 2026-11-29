using Avalonia.Threading;

using Belarus.Launcher.Core.Helpers;
using Belarus.Launcher.Core.Manager;
using Belarus.Launcher.Core.Services;
using Belarus.Launcher.Core.Storage;

using Microsoft.Extensions.Logging;

using ReactiveUI;
using ReactiveUI.SourceGenerators;

namespace Belarus.Launcher.ViewModels;

public partial class GameMenuViewModel : ReactiveObject
{
    private readonly ILogger<GameMenuViewModel>? _logger;
    private readonly IWindowManager _windowManager;
    private readonly ILauncherStorage _launcherStorage;
    private readonly UserManager _userManager;
    private readonly ISteamService _steamService;
    private readonly ISteamP2PProxyService _p2pProxyService;

    public IApplicationLocaleManager Localization { get; private set; }
    public ReactiveCommand<MainWindowViewModel, RxVoid> PlayGame { get; private set; }
    public ReactiveCommand<MainWindowViewModel, RxVoid> StartServer { get; private set; }
    public ReactiveCommand<LauncherViewModel, RxVoid> CheckUpdates { get; private set; }
    public ReactiveCommand<RxVoid, RxVoid> Close { get; private set; }

    [Reactive] public partial bool IsStartServer { get; set; } = false;

    public GameMenuViewModel(ILogger<GameMenuViewModel>? logger, IWindowManager windowManager,
        UserManager userManager, ILauncherStorage launcherStorage, IApplicationLocaleManager localeManager,
        ISteamService steamService, ISteamP2PProxyService p2pProxyService)
    {
        Localization = localeManager;
        _logger = logger;
        _windowManager = windowManager;
        _userManager = userManager;
        _launcherStorage = launcherStorage;
        _steamService = steamService;
        _p2pProxyService = p2pProxyService;

        SetupCommands();

        PlayGame = PlayGame ?? throw new NullReferenceException(nameof(PlayGame));
        StartServer = StartServer ?? throw new NullReferenceException(nameof(StartServer));
        CheckUpdates = CheckUpdates ?? throw new NullReferenceException(nameof(CheckUpdates));
        Close = Close ?? throw new NullReferenceException(nameof(Close));

        _logger?.LogInformation("Current nickname: {Username}", _userManager?.UserSettings?.Username);
    }

    private void SetupCommands()
    {
        var canExecuteServer = this.WhenAnyValue(x => x.IsStartServer,
                startServer => startServer == false)
            .ObserveOn(RxSchedulers.MainThreadScheduler);
        var isGitHubConnection = this.WhenAnyValue(x => x._launcherStorage.IsCheckGitHubConnection);

        PlayGame = ReactiveCommand.Create<MainWindowViewModel>(PlayGameImpl);
        // Передаем MainWindowViewModel, чтобы после старта сервера открыть экран с друзьями
        StartServer = ReactiveCommand.CreateFromTask<MainWindowViewModel>(StartServerImplAsync, canExecuteServer);
        CheckUpdates = ReactiveCommand.CreateFromTask<LauncherViewModel>(CheckUpdatesImplAsync, isGitHubConnection);
        Close = ReactiveCommand.Create(_windowManager.Close);
    }

    private async Task CheckUpdatesImplAsync(LauncherViewModel launcherViewModel)
    {
        await launcherViewModel.SelectUpdateMenuAsync();
    }

    private void PlayGameImpl(MainWindowViewModel mainWindowViewModel)
    {
        if (_userManager?.UserSettings is null)
        {
            throw new NullReferenceException("User settings object is null");
        }

        if (IsStartServer)
        {
            // ВАЖНО: Не вызываем ProcessHelper.KillServers(), иначе убьем только что запущенный сервер!
            var launch = Core.Launcher.Launch(path: @"binaries\xrEngine.exe",
                arguments: [
                    @$"-start client(localhost/name={_userManager.UserSettings.Username})"
                ]);

            if (launch is null) return;
            launch.Start();

            // Если активен P2P-мост для друзей, НЕ закрываем окно лаунчера, чтобы не разорвать соединение
            if (!_p2pProxyService.IsRunning)
            {
                _windowManager.Close();
            }
        }
        else
        {
            ProcessHelper.KillServers();
            mainWindowViewModel.ShowStartGameImpl();
        }
    }

    private async Task StartServerImplAsync(MainWindowViewModel mainWindowViewModel)
    {
        ProcessHelper.KillAllXrEngine();

        var launch = Core.Launcher.Launch(path: @"binaries\xrEngine.exe",
            arguments: [
                "-dedicated",
                "-i",
                @"-start server(belarus_lobby/fmp/timelimit=60) client(localhost)",
            ]);

        if (launch is null) return;

        launch.EnableRaisingEvents = true;
        launch.Exited += LaunchOnExited;
        launch.Start();

        IsStartServer = true;

        // Автоматически поднимаем Steam P2P-прокси и создаем лобби
        if (_steamService.IsInitialized || _steamService.Initialize())
        {
            _p2pProxyService.StartHostProxy(gameServerPort: 5446);

            var lobbyId = await _steamService.CreateLobbyAsync(maxMembers: 4);
            if (lobbyId is null)
            {
                _logger?.LogWarning("Server started, but Steam lobby was not created. Friends will not be able to join via Steam");
            }
            else
            {
                _logger?.LogInformation("Server started with Steam lobby {LobbyId}", lobbyId);
            }

            // Открываем экран StartGameView в любом случае: лобби может не создаться из-за Steam,
            // но сервер уже запущен и должен быть доступен напрямую по IP.
            mainWindowViewModel.ShowStartGameImpl();
        }
    }

    private void LaunchOnExited(object? sender, EventArgs e)
    {
        _logger?.LogInformation("Dedicated server process exited; waiting for a possible restart after level change");

        _ = Task.Run(async () =>
        {
            // sv_changelevel may restart the dedicated server process. Level loading can take
            // over a minute, so keep the P2P tunnel and lobby alive across that gap.
            await Task.Delay(TimeSpan.FromSeconds(120));

            var serverRestarted = false;
            try
            {
                serverRestarted = ProcessHelper.GetServerProcesses().Any();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Failed to check whether the dedicated server restarted");
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (serverRestarted)
                {
                    IsStartServer = true;
                    _logger?.LogInformation("Dedicated server restarted; keeping Steam P2P proxy and lobby");
                    return;
                }

                IsStartServer = false;
                _logger?.LogInformation("Dedicated server stopped; stopping Steam P2P proxy and leaving lobby");
                _p2pProxyService.Stop();
                _steamService.LeaveLobby();
            });
        });
    }
}
