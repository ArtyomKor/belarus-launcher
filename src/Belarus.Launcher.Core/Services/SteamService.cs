using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;

using Belarus.Launcher.Core.Models;

using Microsoft.Extensions.Logging;

using Steamworks;

namespace Belarus.Launcher.Core.Services;

public sealed class SteamService(ILogger<SteamService> logger) : ISteamService
{
    private static readonly TimeSpan LobbyOperationTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CallbackRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CallbackHeartbeatInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CallbackWatchdogInterval = TimeSpan.FromSeconds(15);

    private readonly ILogger<SteamService> _logger = logger;
    private readonly object _initLock = new();

    private CancellationTokenSource? _callbacksCts;
    private Thread? _callbacksThread;
    private Timer? _callbacksWatchdog;
    private long _runCallbacksCount;
    private long _lastCallbacksTick;
    private long _lastCallbacksHeartbeatTick;

    private Callback<GameLobbyJoinRequested_t>? _lobbyJoinRequestedCallback;
    private Callback<LobbyChatMsg_t>? _lobbyChatMsgCallback;

    public bool IsInitialized { get; private set; }
    public ulong CurrentUserId => IsInitialized ? SteamUser.GetSteamID().m_SteamID : 0;
    public string CurrentUserName => IsInitialized ? SteamFriends.GetPersonaName() : string.Empty;
    public ulong CurrentLobbyId { get; private set; }

    public event Action<ulong>? OnLobbyJoinRequested;
    public event Action<ulong>? OnLobbyStateChanged;
    public event Action<ulong, string>? OnLobbyChatMessageReceived;

    public bool Initialize()
    {
        if (IsInitialized)
        {
            return true;
        }

        // Initialize может вызываться из разных мест (UserManager, StartGameViewModel, GameMenuViewModel).
        // SteamAPI.Init() не потокобезопасен и не должен выполняться параллельно.
        lock (_initLock)
        {
            if (IsInitialized)
            {
                return true;
            }

            try
            {
                if (!Packsize.Test() || !DllCheck.Test())
                {
                    _logger.LogError("Steamworks Packsize or DllCheck failed");
                    return false;
                }

                // NativeAOT: Steamworks.NET маршалит колбэки через generic-код в готовой сборке.
                // Без этого прогрева ILC не генерирует данные маршаллинга, и все колбэки молча теряются.
                WarmUpAotMarshalling();

                var initResult = SteamAPI.InitEx(out var initErrorMessage);
                IsInitialized = initResult == ESteamAPIInitResult.k_ESteamAPIInitResult_OK;
                if (!IsInitialized)
                {
                    _logger.LogWarning(
                        "SteamAPI.InitEx() returned {Result}: {Message}. Make sure the Steam client is running and logged on",
                        initResult,
                        initErrorMessage);
                    return false;
                }

                // Without this, SteamNetworkingMessages tries direct NAT traversal only.
                // Behind CGNAT/symmetric NAT that ends with "Misc timeout" (endReason=5003)
                // and relay=0, so initialize Steam Datagram Relay right after Steam init.
                InitializeRelayNetwork();

                RegisterCallbacks();

                _callbacksCts = new CancellationTokenSource();
                StartCallbacksLoop(_callbacksCts.Token);
                StartCallbacksWatchdog();

                LogSteamEnvironment();
                _logger.LogInformation("Steam initialized successfully for {User} ({SteamId})", CurrentUserName, CurrentUserId);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception during Steam initialization: {Message}", ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// В NativeAOT Steamworks.NET размаршаливает колбэки generic-кодом из готовой сборки.
    /// ILC не генерирует для него данные маршаллинга, пока тип структуры не «прогрет» явно.
    /// Без прогрева каждый колбэк падает с "missing structure marshalling data" и теряется молча.
    /// Если добавляется новый тип Callback&lt;T&gt;/CallResult&lt;T&gt;, его нужно добавить сюда.
    /// </summary>
    private static void WarmUpAotMarshalling()
    {
        TouchStructure<LobbyCreated_t>();
        TouchStructure<LobbyEnter_t>();
        TouchStructure<GameLobbyJoinRequested_t>();
        TouchStructure<LobbyChatMsg_t>();
        TouchStructure<SteamNetworkingMessagesSessionRequest_t>();
        TouchStructure<SteamNetworkingMessagesSessionFailed_t>();
        TouchStructure<SteamNetworkingMessage_t>();
        TouchStructure<SteamNetworkingIdentity>();
        TouchStructure<CallbackMsg_t>();
        TouchStructure<SteamAPICallCompleted_t>();
    }

    private static void TouchStructure<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.NonPublicConstructors)] T>()
        where T : struct
    {
        IntPtr pointer = IntPtr.Zero;
        try
        {
            pointer = Marshal.AllocHGlobal(Math.Max(1, Marshal.SizeOf<T>()));
            _ = Marshal.PtrToStructure<T>(pointer);

            try
            {
                Marshal.StructureToPtr<T>(default, pointer, fDeleteOld: false);
            }
            catch
            {
                // У некоторых структур есть fixed-буферы, для которых default не маршалится.
                // Для генерации данных чтения достаточно PtrToStructure.
            }
        }
        catch
        {
            // Прогрев — диагностика: ошибка одного типа не должна ломать инициализацию Steam.
        }
        finally
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(pointer);
            }
        }
    }

    /// <summary>
    /// Starts the Steam Datagram Relay network in the background. P2P sessions between players
    /// behind NAT can only be established through relay, so this must be called after Steam init.
    /// </summary>
    private void InitializeRelayNetwork()
    {
        try
        {
            SteamNetworkingUtils.InitRelayNetworkAccess();
            _logger.LogInformation("Steam relay network initialization requested");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize the Steam relay network");
        }
    }

    private void LogSteamEnvironment()
    {
        try
        {
            var pipe = SteamAPI.GetHSteamPipe();
            var user = SteamAPI.GetHSteamUser();
            _logger.LogInformation(
                "Steam environment: appId={AppId}, pipe={Pipe}, user={User}, processId={ProcessId}",
                SteamUtils.GetAppID(),
                pipe.m_HSteamPipe,
                user.m_HSteamUser,
                Environment.ProcessId);

            var interestingModules = new[] { "steam_api64.dll", "steamclient64.dll", "Steamworks.NET.dll" };
            foreach (var module in Process.GetCurrentProcess().Modules.Cast<ProcessModule>())
            {
                var moduleName = Path.GetFileName(module.FileName);
                if (!interestingModules.Any(name => name.Equals(moduleName, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                long size = 0;
                string version = "unknown";
                try
                {
                    size = new FileInfo(module.FileName).Length;
                    version = FileVersionInfo.GetVersionInfo(module.FileName).FileVersion ?? "unknown";
                }
                catch
                {
                    // Module info is diagnostic only.
                }

                _logger.LogInformation(
                    "Loaded Steam module {Name}: {Path} (size={Size}, version={Version})",
                    moduleName,
                    module.FileName,
                    size,
                    version);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to log the Steam environment");
        }
    }

    private void RegisterCallbacks()
    {
        _lobbyJoinRequestedCallback = Callback<GameLobbyJoinRequested_t>.Create(param =>
        {
            _logger.LogInformation("Lobby join requested: {LobbyId}", param.m_steamIDLobby.m_SteamID);
            InvokeSafely(() => OnLobbyJoinRequested?.Invoke(param.m_steamIDLobby.m_SteamID), "OnLobbyJoinRequested");
        });

        _lobbyChatMsgCallback = Callback<LobbyChatMsg_t>.Create(param =>
        {
            var lobbyId = new CSteamID(param.m_ulSteamIDLobby);
            var buffer = new byte[4096];
            var bytesRead = SteamMatchmaking.GetLobbyChatEntry(
                lobbyId,
                (int) param.m_iChatID,
                out _,
                buffer,
                buffer.Length,
                out _);

            if (bytesRead > 0)
            {
                var message = Encoding.UTF8.GetString(buffer, 0, bytesRead).TrimEnd('\0');
                InvokeSafely(() => OnLobbyChatMessageReceived?.Invoke(param.m_ulSteamIDUser, message), "OnLobbyChatMessageReceived");
            }
        });
    }

    private void StartCallbacksLoop(CancellationToken cancellationToken)
    {
        // Отдельный поток, а не async Task: цикл не должен зависеть от UI-потока
        // и SynchronizationContext. Если RunCallbacks() зависнет, это поймает watchdog.
        _callbacksThread = new Thread(() => RunCallbacksLoop(cancellationToken))
        {
            IsBackground = true,
            Name = "SteamCallbacks",
        };

        _callbacksThread.Start();
    }

    private void RunCallbacksLoop(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Steam callbacks loop started");
        Interlocked.Exchange(ref _lastCallbacksTick, Environment.TickCount64);
        Interlocked.Exchange(ref _lastCallbacksHeartbeatTick, Environment.TickCount64);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                SteamAPI.RunCallbacks();
                Interlocked.Exchange(ref _lastCallbacksTick, Environment.TickCount64);
            }
            catch (Exception ex)
            {
                // Если SteamAPI.RunCallbacks() упадёт, без этого catch цикл умрёт молча:
                // перестанут приходить и LobbyCreated, и SessionRequest, и всё остальное.
                _logger.LogError(ex, "SteamAPI.RunCallbacks() failed. Callbacks will be retried");
                Thread.Sleep(CallbackRetryDelay);
                continue;
            }

            LogCallbacksHeartbeat();
            Thread.Sleep(30);
        }

        _logger.LogInformation("Steam callbacks loop stopped");
    }

    private void StartCallbacksWatchdog()
    {
        _callbacksWatchdog?.Dispose();
        _callbacksWatchdog = new Timer(
            _ => CheckCallbacksPump(),
            state: null,
            CallbackWatchdogInterval,
            CallbackWatchdogInterval);
    }

    private void CheckCallbacksPump()
    {
        var sinceLastTick = Environment.TickCount64 - Interlocked.Read(ref _lastCallbacksTick);
        if (sinceLastTick < CallbackWatchdogInterval.TotalMilliseconds)
        {
            return;
        }

        try
        {
            _logger.LogWarning(
                "Steam callbacks pump has not ticked for {Seconds} s: SteamAPI.RunCallbacks() looks hung. steamRunning={SteamRunning}, loggedOn={LoggedOn}, appId={AppId}",
                TimeSpan.FromMilliseconds(sinceLastTick).TotalSeconds,
                SteamAPI.IsSteamRunning(),
                SteamUser.BLoggedOn(),
                SteamUtils.GetAppID());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Steam callbacks watchdog check failed");
        }
    }

    private void LogCallbacksHeartbeat()
    {
        var calls = Interlocked.Increment(ref _runCallbacksCount);
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastCallbacksHeartbeatTick) < CallbackHeartbeatInterval.TotalMilliseconds)
        {
            return;
        }

        Interlocked.Exchange(ref _lastCallbacksHeartbeatTick, now);

        var steamRunning = SteamAPI.IsSteamRunning();
        var loggedOn = SteamUser.BLoggedOn();
        var appId = SteamUtils.GetAppID();
        var pipe = SteamAPI.GetHSteamPipe().m_HSteamPipe;

        if (loggedOn)
        {
            _logger.LogDebug(
                "Steam callbacks pump: {Calls} RunCallbacks calls, steamRunning={SteamRunning}, loggedOn={LoggedOn}, appId={AppId}, pipe={Pipe}",
                calls,
                steamRunning,
                loggedOn,
                appId,
                pipe);
        }
        else
        {
            // Колбэки Steam (лобби, P2P-сессии) не приходят, если клиент не залогинен в Steam.
            _logger.LogWarning(
                "Steam callbacks pump: {Calls} RunCallbacks calls, steamRunning={SteamRunning}, loggedOn={LoggedOn}, appId={AppId}, pipe={Pipe}. Steam client is not logged on, lobbies and P2P sessions will not work",
                calls,
                steamRunning,
                loggedOn,
                appId,
                pipe);
        }
    }

    private void LogSteamState(string operation)
    {
        try
        {
            _logger.LogInformation(
                "{Operation}: steamRunning={SteamRunning}, loggedOn={LoggedOn}, appId={AppId}",
                operation,
                SteamAPI.IsSteamRunning(),
                SteamUser.BLoggedOn(),
                SteamUtils.GetAppID());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read Steam state for '{Operation}'", operation);
        }
    }

    private void InvokeSafely(Action action, string eventName)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception in Steam event handler '{EventName}'", eventName);
        }
    }

    public IReadOnlyList<SteamFriend> GetFriends()
    {
        if (!IsInitialized)
        {
            return Array.Empty<SteamFriend>();
        }

        var count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
        var friends = new List<SteamFriend>(count);
        var currentAppId = SteamUtils.GetAppID();

        for (var i = 0; i < count; i++)
        {
            var friendId = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
            var name = SteamFriends.GetFriendPersonaName(friendId);
            var state = SteamFriends.GetFriendPersonaState(friendId);
            var isOnline = state != EPersonaState.k_EPersonaStateOffline;

            var isSameGame = SteamFriends.GetFriendGamePlayed(friendId, out var gameInfo)
                             && gameInfo.m_gameID.AppID() == currentAppId;

            friends.Add(new SteamFriend(friendId.m_SteamID, name, isOnline, isSameGame));
        }

        return friends
            .OrderByDescending(f => f.IsPlayingSameGame)
            .ThenByDescending(f => f.IsOnline)
            .ThenBy(f => f.Name)
            .ToList();
    }

    public IReadOnlyList<ulong> GetLobbyMembers()
    {
        if (!IsInitialized || CurrentLobbyId == 0)
        {
            return Array.Empty<ulong>();
        }

        var lobby = new CSteamID(CurrentLobbyId);
        var count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        if (count <= 0)
        {
            return Array.Empty<ulong>();
        }

        var members = new List<ulong>(count);
        for (var i = 0; i < count; i++)
        {
            members.Add(SteamMatchmaking.GetLobbyMemberByIndex(lobby, i).m_SteamID);
        }

        return members;
    }

    public async Task<ulong?> CreateLobbyAsync(int maxMembers = 4, CancellationToken cancellationToken = default)
    {
        if (!IsInitialized)
        {
            return null;
        }

        LogSteamState("CreateLobby requested");

        var tcs = new TaskCompletionSource<ulong?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var cancellationReg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

        using var callResult = CallResult<LobbyCreated_t>.Create((param, failure) =>
        {
            if (failure || param.m_eResult != EResult.k_EResultOK)
            {
                _logger.LogError("Failed to create Steam lobby. Result: {Result}", param.m_eResult);
                tcs.TrySetResult(null);
                return;
            }

            CurrentLobbyId = param.m_ulSteamIDLobby;
            _logger.LogInformation("Steam lobby created: {LobbyId}", CurrentLobbyId);
            InvokeSafely(() => OnLobbyStateChanged?.Invoke(CurrentLobbyId), "OnLobbyStateChanged");
            tcs.TrySetResult(CurrentLobbyId);
        });

        var handle = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, maxMembers);
        if (handle.m_SteamAPICall == 0)
        {
            _logger.LogError(
                "Steam returned an invalid API call for CreateLobby: the request was rejected synchronously. Check that the Steam client is online and logged on");
            return null;
        }

        callResult.Set(handle);

        try
        {
            // Без таймаута при сбое Steam (или невалидном handle) лаунчер зависает навсегда:
            // главное окно так и не переходит на экран с друзьями, а лобби не существует.
            return await tcs.Task.WaitAsync(LobbyOperationTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            _logger.LogError("Timed out waiting for Steam lobby creation after {Timeout}. Steam callbacks may not be responding",
                LobbyOperationTimeout);
            return null;
        }
    }

    public async Task<bool> JoinLobbyAsync(ulong lobbyId, CancellationToken cancellationToken = default)
    {
        if (!IsInitialized)
        {
            return false;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var cancellationReg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));

        using var callResult = CallResult<LobbyEnter_t>.Create((param, failure) =>
        {
            if (failure || param.m_EChatRoomEnterResponse != (uint) EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                _logger.LogError("Failed to join Steam lobby {LobbyId}. Response: {Response}", lobbyId, param.m_EChatRoomEnterResponse);
                tcs.TrySetResult(false);
                return;
            }

            CurrentLobbyId = param.m_ulSteamIDLobby;
            _logger.LogInformation("Joined Steam lobby: {LobbyId}", CurrentLobbyId);
            InvokeSafely(() => OnLobbyStateChanged?.Invoke(CurrentLobbyId), "OnLobbyStateChanged");
            tcs.TrySetResult(true);
        });

        LogSteamState($"JoinLobby requested for {lobbyId}");

        var handle = SteamMatchmaking.JoinLobby(new CSteamID(lobbyId));
        if (handle.m_SteamAPICall == 0)
        {
            _logger.LogError(
                "Steam returned an invalid API call for JoinLobby {LobbyId}: the request was rejected synchronously",
                lobbyId);
            return false;
        }

        callResult.Set(handle);

        try
        {
            return await tcs.Task.WaitAsync(LobbyOperationTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            _logger.LogError("Timed out waiting for Steam lobby {LobbyId} join after {Timeout}", lobbyId, LobbyOperationTimeout);
            return false;
        }
    }

    public void LeaveLobby()
    {
        if (IsInitialized && CurrentLobbyId != 0)
        {
            SteamMatchmaking.LeaveLobby(new CSteamID(CurrentLobbyId));
            _logger.LogInformation("Left Steam lobby: {LobbyId}", CurrentLobbyId);
            CurrentLobbyId = 0;
            OnLobbyStateChanged?.Invoke(0);
        }
    }

    public void InviteFriend(ulong friendSteamId)
    {
        if (IsInitialized && CurrentLobbyId != 0)
        {
            SteamMatchmaking.InviteUserToLobby(new CSteamID(CurrentLobbyId), new CSteamID(friendSteamId));
            _logger.LogInformation("Invited friend {FriendId} to lobby {LobbyId}", friendSteamId, CurrentLobbyId);
        }
    }

    public bool SendLobbyMessage(string message)
    {
        if (!IsInitialized || CurrentLobbyId == 0 || string.IsNullOrEmpty(message))
        {
            return false;
        }

        var bytes = Encoding.UTF8.GetBytes(message + '\0');
        return SteamMatchmaking.SendLobbyChatMsg(new CSteamID(CurrentLobbyId), bytes, bytes.Length);
    }

    public void Dispose()
    {
        LeaveLobby();

        _callbacksWatchdog?.Dispose();
        _callbacksWatchdog = null;

        _callbacksCts?.Cancel();
        _callbacksCts?.Dispose();
        _callbacksCts = null;

        // Не вызываем SteamAPI.Shutdown(), пока поток колбэков ещё внутри RunCallbacks().
        _callbacksThread?.Join(TimeSpan.FromSeconds(2));
        _callbacksThread = null;

        if (IsInitialized)
        {
            SteamAPI.Shutdown();
            IsInitialized = false;
            _logger.LogInformation("Steam shutdown completed");
        }
    }
}
