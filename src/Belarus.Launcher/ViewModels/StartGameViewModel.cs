using System.Collections.ObjectModel;

using Belarus.Launcher.Core.Manager;
using Belarus.Launcher.Core.Models;
using Belarus.Launcher.Core.Services;
using Belarus.Launcher.ViewModels.Validators;

using Microsoft.Extensions.Logging;

using ReactiveUI;
using ReactiveUI.Primitives.Disposables;
using ReactiveUI.SourceGenerators;

namespace Belarus.Launcher.ViewModels;

public partial class StartGameViewModel : ReactiveValidationObject, IDisposable
{
    private readonly ILogger<StartGameViewModel>? _logger;
    private readonly IWindowManager _windowManager;
    private readonly UserManager _userManager;
    private readonly ISteamService _steamService;
    private readonly ISteamP2PProxyService _p2pProxyService;
    private readonly StartGameViewModelValidator _startGameViewModelValidator;
    private MultipleDisposable? _disposables;

    public IApplicationLocaleManager Localization { get; private set; }
    [Reactive] public partial string IpAddress { get; set; }
    [Reactive] public partial ObservableCollection<SteamFriend> Friends { get; set; } = new();
    [Reactive] public partial bool IsSteamConnected { get; set; }
    [Reactive] public partial bool IsInLobby { get; set; }
    [Reactive] public partial string LobbyStatusText { get; set; } = "Не в лобби";

    public ReactiveCommand<RxVoid, RxVoid> RefreshFriendsCommand { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> CreateLobbyCommand { get; private set; } = null!;
    public ReactiveCommand<ulong, RxVoid> InviteFriendCommand { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> LeaveLobbyCommand { get; private set; } = null!;

    public ReactiveCommand<RxVoid, RxVoid> StartGame { get; private set; } = null!;
    public ReactiveCommand<MainWindowViewModel, RxVoid> Back { get; private set; } = null!;

    public StartGameViewModel(ILogger<StartGameViewModel>? logger, UserManager userManager,
        IWindowManager windowManager, IApplicationLocaleManager localization,
        StartGameViewModelValidator startGameViewModelValidator,
        ISteamService steamSevice,
        ISteamP2PProxyService p2pProxyService)
    {
        Localization = localization;
        _logger = logger;
        _logger?.LogInformation("StartGameViewModel ctor");

        _userManager = userManager;
        _steamService = steamSevice;
        _p2pProxyService = p2pProxyService;

        IsSteamConnected = _steamService.IsInitialized || _steamService.Initialize();
        if (IsSteamConnected)
        {
            RefreshFriends();

            // Когда друг присылает приглашение через Steam, автоматически входим в лобби
            _steamService.OnLobbyJoinRequested += async lobbyId =>
            {
                var joined = await _steamService.JoinLobbyAsync(lobbyId);
                if (joined)
                {
                    IsInLobby = true;
                    LobbyStatusText = $"Подключен к лобби #{lobbyId}";
                }
            };

            // В конструкторе StartGameViewModel:
            _steamService.OnLobbyStateChanged += lobbyId =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdateLobbyState(lobbyId));
            };

            // Проверяем, вдруг лобби уже было создано из GameMenuViewModel до открытия этого экрана
            UpdateLobbyState(_steamService.CurrentLobbyId);

            // Steam запускает игру с "+connect_lobby <id>" после принятия приглашения.
            if (SteamLaunchArguments.TryGetLobbyId(Environment.GetCommandLineArgs(), out var lobbyIdFromCommandLine))
            {
                _logger?.LogInformation("Launcher was started with a Steam lobby join request: {LobbyId}", lobbyIdFromCommandLine);
                _ = JoinLobbyFromCommandLineAsync(lobbyIdFromCommandLine);
            }
        }

        if (_userManager is null)
        {
            throw new NullReferenceException("User manager object is null");
        }
        if (_userManager.UserSettings is null)
        {
            throw new NullReferenceException("User settings object is null");
        }

        IpAddress = _userManager.UserSettings.IpAddress;

        _windowManager = windowManager;
        _startGameViewModelValidator = startGameViewModelValidator;

        SetupCommands();
    }

    private void UpdateLobbyState(ulong lobbyId)
    {
        if (lobbyId != 0)
        {
            IsInLobby = true;
            LobbyStatusText = $"Лобби активно (ID: {lobbyId})";
            IpAddress = "127.0.0.1"; // Чтобы валидатор разблокировал кнопку "Начать игру"
            RefreshFriends();
        }
        else
        {
            IsInLobby = false;
            LobbyStatusText = "Не в лобби";
        }
    }


    private void RefreshFriends()
    {
        if (!_steamService.IsInitialized) return;
        Friends = new ObservableCollection<SteamFriend>(_steamService.GetFriends());
    }

    private async Task JoinLobbyFromCommandLineAsync(ulong lobbyId)
    {
        var joined = await _steamService.JoinLobbyAsync(lobbyId);
        if (joined)
        {
            IsInLobby = true;
            LobbyStatusText = $"Подключен к лобби #{lobbyId}";
        }
    }


    private async Task CreateLobbyImpl()
    {
        var lobbyId = await _steamService.CreateLobbyAsync(maxMembers: 4);
        if (lobbyId is null)
        {
            LobbyStatusText = "Не удалось создать лобби. Проверьте, что Steam запущен";
            _logger?.LogError("Failed to create Steam lobby from the friends screen");
            return;
        }

        // Создатель лобби — хост: поднимаем P2P-мост, чтобы друзья могли подключиться.
        if (!_p2pProxyService.IsRunning)
        {
            _p2pProxyService.StartHostProxy(gameServerPort: 5446);
        }

        IsInLobby = true;
        LobbyStatusText = $"Ваше лобби создано (ID: {lobbyId})";
    }

    private void InviteFriendImpl(ulong friendSteamId)
    {
        _steamService.InviteFriend(friendSteamId);
    }

    private void LeaveLobbyImpl()
    {
        _steamService.LeaveLobby();
        _p2pProxyService.Stop();
        IsInLobby = false;
        LobbyStatusText = "Не в лобби";
    }

    private void SetupCommands()
    {
        StartGame = ReactiveCommand.Create(StartGameImpl, this.IsValid());
        Back = ReactiveCommand.Create<MainWindowViewModel>(BackImpl);

        // Обязательно добавьте эти 4 строки:
        RefreshFriendsCommand = ReactiveCommand.Create(RefreshFriends);
        CreateLobbyCommand = ReactiveCommand.CreateFromTask(CreateLobbyImpl);
        InviteFriendCommand = ReactiveCommand.Create<ulong>(InviteFriendImpl);
        LeaveLobbyCommand = ReactiveCommand.Create(LeaveLobbyImpl);

        Localization.WhenAnyValue(x => x.Locale)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ =>
            {
                _disposables?.Dispose();
                SetupValidation();
            });
    }


    private void SetupValidation()
    {
        _logger?.LogInformation("StartGameViewModel: setup validation");

        _disposables = [
            _startGameViewModelValidator.EnsureIpAddressNotEmpty(this),
            _startGameViewModelValidator.EnsureValidIpAddressOrUrl(this)
        ];
    }

    private void StartGameImpl()
    {
        if (_userManager is null)
        {
            throw new NullReferenceException("User manager object is null");
        }
        if (_userManager.UserSettings is null)
        {
            throw new NullReferenceException("User settings object is null");
        }

        if (string.IsNullOrWhiteSpace(IpAddress))
        {
            throw new Exception(Localization.GetStringByKey("LocalizedStrings.NoIpAddressEntered"));
        }

        string targetAddress;

        if (_steamService.IsInitialized && _steamService.CurrentLobbyId != 0)
        {
            var hostSteamId = Steamworks.SteamMatchmaking.GetLobbyOwner(
                new Steamworks.CSteamID(_steamService.CurrentLobbyId)).m_SteamID;

            if (hostSteamId == 0)
            {
                // Владелец уже вышел из лобби: туннель строить не к кому.
                _logger?.LogError("Steam lobby {LobbyId} has no owner, leaving the stale lobby",
                    _steamService.CurrentLobbyId);
                _steamService.LeaveLobby();
                IsInLobby = false;
                LobbyStatusText = "Хозяин лобби вышел. Создайте лобби заново";
                return;
            }

            if (hostSteamId == _steamService.CurrentUserId)
            {
                // Мы хост: сервер уже запущен на localhost, прокси уже слушает порт 5445
                if (!_p2pProxyService.IsRunning)
                {
                    _p2pProxyService.StartHostProxy(gameServerPort: 5446);
                }
                targetAddress = "localhost";
            }
            else
            {
                // Мы клиент: поднимаем локальный порт и шлем пакеты хосту в Steam
                int proxyPort = _p2pProxyService.IsRunning
                    ? _p2pProxyService.LocalProxyPort
                    : _p2pProxyService.StartClientProxy(hostSteamId);
                targetAddress = $"127.0.0.1";
            }
        }
        else
        {
            // Обычный режим по IP без Steam
            targetAddress = IpAddress;
        }
        _logger.LogInformation($"Connecting to: {targetAddress}");
        var process = Core.Launcher.Launch(path: @"binaries\xrEngine.exe",
            arguments: [
                @$"-start -center_screen -silent_error_mode client({targetAddress}/name={_userManager.UserSettings.Username})"
            ]);

        process?.Start();

        // Если работает P2P-мост, НЕ закрываем лаунчер полностью, иначе туннель оборвется!
        if (!_p2pProxyService.IsRunning)
        {
            _windowManager.Close();
        }
        else
        {
            // Сворачиваем окно или ждем закрытия игры в фоне
            _ = Task.Run(async () =>
            {
                if (process is not null)
                {
                    await process.WaitForExitAsync();
                }
                _p2pProxyService.Stop();
            });
        }
    }

    private void BackImpl(MainWindowViewModel mainWindowViewModel)
    {
        mainWindowViewModel.ShowLauncherImpl();
    }

    protected new virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            ValidationContext.Dispose();

            if (_disposables is not null)
            {
                _disposables?.Dispose();
                _disposables = null;
            }
        }
    }

    public new void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
