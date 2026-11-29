using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

using Microsoft.Extensions.Logging;

using Steamworks;

namespace Belarus.Launcher.Core.Services;

public sealed class SteamP2PProxyService(ILogger<SteamP2PProxyService> logger, ISteamService steamService) : ISteamP2PProxyService
{
    private const int VirtualChannel = 0;
    private const int KeepAliveChannel = 1;
    private const int MaxMessagesPerBatch = 64;
    private const int MaxKeepAliveMessagesPerBatch = 8;

    // Windows reports ICMP "port unreachable" as WSAECONNRESET (10054) on the next UDP receive.
    // For a proxy this is normal when the game/server socket is not listening yet, so disable it.
    private const int SioUdpConnReset = -1744830452;

    private static readonly byte[] KeepAlivePacket = [0];
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SendErrorLogInterval = TimeSpan.FromSeconds(10);

    private readonly ILogger<SteamP2PProxyService> _logger = logger;
    private readonly ISteamService _steamService = steamService;

    private CancellationTokenSource? _cts;
    private UdpClient? _mainUdpClient;
    private Callback<SteamNetworkingMessagesSessionRequest_t>? _sessionRequestCallback;
    private Callback<SteamNetworkingMessagesSessionFailed_t>? _sessionFailedCallback;

    private long _lastSendErrorLogTick;
    private long _lastClientHeartbeatTick;
    private long _lastHostHeartbeatTick;

    private bool _isHost;
    private ulong _hostSteamId;
    private SteamNetworkingIdentity _hostIdentity;

    // Для хоста: каждому подключившемуся другу выделяем отдельный локальный UDP-сокет,
    // чтобы сервер X-Ray различал игроков по разным локальным портам!
    private readonly ConcurrentDictionary<ulong, UdpClient> _hostClientSockets = new();

    public bool IsRunning { get; private set; }
    public int LocalProxyPort { get; private set; }

    public void StartHostProxy(int gameServerPort = 5446)
    {
        Stop();
        EnsureRelayNetwork();
        EnsureSessionCallback();

        _cts = new CancellationTokenSource();
        IsRunning = true;
        _isHost = true;
        LocalProxyPort = gameServerPort;
        _lastSendErrorLogTick = 0;

        var gameEndPoint = new IPEndPoint(IPAddress.Loopback, gameServerPort);
        _ = Task.Run(() => HostReceiveFromSteamLoopAsync(gameEndPoint, _cts.Token));

        _logger.LogInformation(
            "Steam P2P Host Proxy started. Forwarding to 127.0.0.1:{Port}. Waiting for session requests from friends",
            gameServerPort);

        AcceptSessionsWithFriendsInGame();
    }

    public int StartClientProxy(ulong hostSteamId)
    {
        Stop();
        EnsureRelayNetwork();
        EnsureSessionCallback();

        const int proxyPort = 5446;

        _mainUdpClient = new UdpClient(
            new IPEndPoint(IPAddress.Any, proxyPort));
        DisableUdpConnectionReset(_mainUdpClient);

        LocalProxyPort = proxyPort;

        _cts = new CancellationTokenSource();
        IsRunning = true;
        _isHost = false;
        _hostSteamId = hostSteamId;
        _lastSendErrorLogTick = 0;

        _hostIdentity = new SteamNetworkingIdentity();
        _hostIdentity.SetSteamID64(hostSteamId);

        var hostIdentity = _hostIdentity;

        _ = Task.Run(() => ClientForwardToSteamLoopAsync(hostIdentity, _cts.Token));
        _ = Task.Run(() => ClientReceiveFromSteamLoopAsync(_cts.Token));

        _logger.LogInformation(
            "Steam P2P Client Proxy started on 127.0.0.1:{Port} -> Host {HostId}",
            LocalProxyPort,
            hostSteamId);

        return LocalProxyPort;
    }

    // Страховка на случай, если SteamNetworkingMessagesSessionRequest_t не дошёл до нас:
    // заранее разрешаем сессии от друзей, которые сейчас в той же игре.
    private void AcceptSessionsWithFriendsInGame()
    {
        if (!_steamService.IsInitialized)
        {
            return;
        }

        try
        {
            foreach (var friend in _steamService.GetFriends().Where(friend => friend.IsPlayingSameGame))
            {
                var identity = new SteamNetworkingIdentity();
                identity.SetSteamID64(friend.SteamId);

                var accepted = SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
                _logger.LogInformation(
                    "Pre-accepted P2P session with friend {SteamId} ({Name}): {Accepted}",
                    friend.SteamId,
                    friend.Name,
                    accepted);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to pre-accept P2P sessions with friends");
        }
    }

    /// <summary>
    /// Ensures the Steam Datagram Relay network is initialized. Calling it again is safe and
    /// forces a retry if the first attempt failed.
    /// </summary>
    private void EnsureRelayNetwork()
    {
        if (!_steamService.IsInitialized)
        {
            return;
        }

        try
        {
            SteamNetworkingUtils.InitRelayNetworkAccess();
            var availability = SteamNetworkingUtils.GetRelayNetworkStatus(out _);
            _logger.LogInformation("Steam relay network status: {Availability}", availability);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize the Steam relay network");
        }
    }

    private void EnsureSessionCallback()
    {
        // Автоматически принимаем входящие P2P-сессии от участников текущего лобби
        _sessionRequestCallback ??= Callback<SteamNetworkingMessagesSessionRequest_t>.Create(param =>
        {
            var senderId = param.m_identityRemote.GetSteamID64();
            var accepted = SteamNetworkingMessages.AcceptSessionWithUser(ref param.m_identityRemote);

            if (accepted)
            {
                _logger.LogInformation("Accepted P2P session request from {SteamId}", senderId);
            }
            else
            {
                _logger.LogWarning("Failed to accept P2P session request from {SteamId}", senderId);
            }
        });

        _sessionFailedCallback ??= Callback<SteamNetworkingMessagesSessionFailed_t>.Create(param =>
        {
            var info = param.m_info;
            var peerId = info.m_identityRemote.GetSteamID64();

            string endDebug;
            try
            {
                endDebug = info.m_szEndDebug;
            }
            catch
            {
                endDebug = string.Empty;
            }

            _logger.LogWarning(
                "[P2P] Session with {Peer} failed: state={State}, endReason={EndReason}, relay={Relay}, debug='{Debug}'",
                peerId,
                info.m_eState,
                info.m_eEndReason,
                info.m_idPOPRelay,
                endDebug);
        });
    }

    // --- ЛОГИКА КЛИЕНТА (ДРУГА) ---

    private async Task ClientForwardToSteamLoopAsync(SteamNetworkingIdentity hostIdentity, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested && _mainUdpClient is not null)
            {
                UdpReceiveResult result;
                try
                {
                    result = await _mainUdpClient.ReceiveAsync(token);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // ICMP port unreachable from the game process; keep the tunnel alive.
                    continue;
                }

                // The game may reconnect with a new local port after a level change,
                // so always forward responses to the latest observed endpoint.
                if (_clientGameEndPoint is null || !_clientGameEndPoint.Equals(result.RemoteEndPoint))
                {
                    _logger.LogInformation("[CLIENT] Game endpoint: {Endpoint}", result.RemoteEndPoint);
                    _clientGameEndPoint = result.RemoteEndPoint;
                }

                // Отправляем пакет от локального xrEngine хосту через Steam
                var handle = GCHandle.Alloc(result.Buffer, GCHandleType.Pinned);
                try
                {
                    var sendResult = SteamNetworkingMessages.SendMessageToUser(
                        ref hostIdentity,
                        handle.AddrOfPinnedObject(),
                        (uint) result.Buffer.Length,
                        Constants.k_nSteamNetworkingSend_UnreliableNoDelay,
                        VirtualChannel);

                    if (sendResult != EResult.k_EResultOK)
                    {
                        LogSendErrorThrottled(sendResult);
                    }
                }
                finally
                {
                    handle.Free();
                }

            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in ClientForwardToSteamLoop");
        }
    }

    private volatile IPEndPoint? _clientGameEndPoint;

    private async Task ClientReceiveFromSteamLoopAsync(CancellationToken token)
    {
        var msgPointers = new IntPtr[MaxMessagesPerBatch];
        var keepAlivePointers = new IntPtr[MaxKeepAliveMessagesPerBatch];
        _lastClientHeartbeatTick = Environment.TickCount64;

        try
        {
            while (!token.IsCancellationRequested)
            {
                int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(VirtualChannel, msgPointers, MaxMessagesPerBatch);
                if (count > 0)
                {
                    _lastClientHeartbeatTick = Environment.TickCount64;
                }

                for (int i = 0; i < count; i++)
                {
                    var netMsg = Marshal.PtrToStructure<SteamNetworkingMessage_t>(msgPointers[i]);

                    try
                    {
                        if (_clientGameEndPoint is not null && _mainUdpClient is not null && netMsg.m_cbSize > 0)
                        {
                            var buffer = new byte[netMsg.m_cbSize];
                            Marshal.Copy(netMsg.m_pData, buffer, 0, netMsg.m_cbSize);
                            await _mainUdpClient.SendAsync(buffer, buffer.Length, _clientGameEndPoint);
                        }
                    }
                    finally
                    {
                        SteamNetworkingMessage_t.Release(msgPointers[i]);
                    }
                }

                DrainKeepAliveChannel(keepAlivePointers);

                if (count == 0)
                {
                    LogClientHeartbeatIfIdle();
                    await Task.Delay(2, token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in ClientReceiveFromSteamLoop");
        }
    }

    private void LogClientHeartbeatIfIdle()
    {
        var now = Environment.TickCount64;
        if (now - _lastClientHeartbeatTick < HeartbeatInterval.TotalMilliseconds)
        {
            return;
        }

        _logger.LogDebug(
            "[CLIENT] No Steam P2P packets from host for {Seconds} s. The host is not answering: check that the host launcher is running and the host proxy is started",
            HeartbeatInterval.TotalSeconds);
        _lastClientHeartbeatTick = now;

        PingPeers();
    }

    private void LogSendErrorThrottled(EResult result)
    {
        var now = Environment.TickCount64;
        if (now - _lastSendErrorLogTick < SendErrorLogInterval.TotalMilliseconds)
        {
            return;
        }

        _lastSendErrorLogTick = now;
        _logger.LogWarning("[CLIENT] Steam P2P send to host failed with {Result}", result);
    }

    // --- ЛОГИКА ХОСТА (СЕРВЕРА) ---

    private async Task HostReceiveFromSteamLoopAsync(IPEndPoint gameServerEndPoint, CancellationToken token)
    {
        var msgPointers = new IntPtr[MaxMessagesPerBatch];
        var keepAlivePointers = new IntPtr[MaxKeepAliveMessagesPerBatch];
        _lastHostHeartbeatTick = Environment.TickCount64;

        try
        {
            while (!token.IsCancellationRequested)
            {
                int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(VirtualChannel, msgPointers, MaxMessagesPerBatch);
                if (count > 0)
                {
                    _lastHostHeartbeatTick = Environment.TickCount64;
                }

                for (int i = 0; i < count; i++)
                {
                    var netMsg = Marshal.PtrToStructure<SteamNetworkingMessage_t>(msgPointers[i]);
                    try
                    {
                        ulong senderId = netMsg.m_identityPeer.GetSteamID64();

                        if (netMsg.m_cbSize > 0)
                        {
                            var buffer = new byte[netMsg.m_cbSize];
                            Marshal.Copy(netMsg.m_pData, buffer, 0, netMsg.m_cbSize);

                            var clientSocket = GetOrCreateHostSocketForPeer(senderId, netMsg.m_identityPeer, token);
                            await clientSocket.SendAsync(buffer, buffer.Length, gameServerEndPoint);
                        }
                    }
                    finally
                    {
                        SteamNetworkingMessage_t.Release(msgPointers[i]);
                    }
                }

                DrainKeepAliveChannel(keepAlivePointers);

                if (count == 0)
                {
                    LogHostHeartbeatIfIdle();
                    await Task.Delay(2, token);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in HostReceiveFromSteamLoop");
        }
    }

    private void LogHostHeartbeatIfIdle()
    {
        var now = Environment.TickCount64;
        if (now - _lastHostHeartbeatTick < HeartbeatInterval.TotalMilliseconds)
        {
            return;
        }

        _logger.LogDebug(
            "[HOST] Proxy is alive, no Steam P2P packets received for {Seconds} s. Waiting for friends to connect",
            HeartbeatInterval.TotalSeconds);
        _lastHostHeartbeatTick = now;

        PingPeers();
    }

    private void PingPeers()
    {
        try
        {
            if (_isHost)
            {
                var selfId = _steamService.CurrentUserId;
                foreach (var memberId in _steamService.GetLobbyMembers())
                {
                    if (memberId == 0 || memberId == selfId)
                    {
                        continue;
                    }

                    var identity = new SteamNetworkingIdentity();
                    identity.SetSteamID64(memberId);

                    LogConnectionState("[HOST]", memberId, ref identity);
                    SendKeepAlive("[HOST]", memberId, ref identity);
                }
            }
            else if (_hostSteamId != 0)
            {
                LogConnectionState("[CLIENT]", _hostSteamId, ref _hostIdentity);
                SendKeepAlive("[CLIENT]", _hostSteamId, ref _hostIdentity);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to ping P2P peers");
        }
    }

    // Keepalive на отдельном канале: по документации SendMessageToUser неявно создаёт сессию
    // и принимает встречный запрос. Так туннель поднимается, даже если SessionRequest не дошёл.
    private void SendKeepAlive(string prefix, ulong peerId, ref SteamNetworkingIdentity identity)
    {
        var handle = GCHandle.Alloc(KeepAlivePacket, GCHandleType.Pinned);
        try
        {
            var result = SteamNetworkingMessages.SendMessageToUser(
                ref identity,
                handle.AddrOfPinnedObject(),
                (uint) KeepAlivePacket.Length,
                Constants.k_nSteamNetworkingSend_UnreliableNoDelay,
                KeepAliveChannel);

            if (result == EResult.k_EResultOK)
            {
                _logger.LogDebug("{Prefix} Keepalive -> {Peer}: {Result}", prefix, peerId, result);
            }
            else
            {
                _logger.LogDebug("{Prefix} Keepalive -> {Peer} failed: {Result}", prefix, peerId, result);
            }
        }
        finally
        {
            handle.Free();
        }
    }

    private void LogConnectionState(string prefix, ulong peerId, ref SteamNetworkingIdentity identity)
    {
        try
        {
            var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out var info, out var status);
            _logger.LogDebug(
                "{Prefix} P2P session with {Peer}: state={State}, ping={Ping} ms, outPkt/s={OutPackets}, inPkt/s={InPackets}, relay={Relay}",
                prefix,
                peerId,
                state,
                status.m_nPing,
                status.m_flOutPacketsPerSec,
                status.m_flInPacketsPerSec,
                info.m_idPOPRelay);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Prefix} Failed to get P2P session state for {Peer}", prefix, peerId);
        }
    }

    private static void DisableUdpConnectionReset(UdpClient client)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            // Disable SIO_UDP_CONNRESET: ICMP port unreachable must not surface as SocketException 10054.
            client.Client.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
        }
        catch (Exception)
        {
            // Some socket providers do not support this option; the receive loops also ignore 10054.
        }
    }

    private static void DrainKeepAliveChannel(IntPtr[] pointers)
    {
        var count = SteamNetworkingMessages.ReceiveMessagesOnChannel(KeepAliveChannel, pointers, pointers.Length);
        for (var i = 0; i < count; i++)
        {
            SteamNetworkingMessage_t.Release(pointers[i]);
        }
    }

    private UdpClient GetOrCreateHostSocketForPeer(ulong peerSteamId, SteamNetworkingIdentity peerIdentity, CancellationToken token)
    {
        return _hostClientSockets.GetOrAdd(peerSteamId, id => CreateHostSocketForPeer(id, peerIdentity, token));
    }

    private UdpClient CreateHostSocketForPeer(ulong peerSteamId, SteamNetworkingIdentity peerIdentity, CancellationToken token)
    {
        var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        DisableUdpConnectionReset(udp);

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    UdpReceiveResult response;
                    try
                    {
                        response = await udp.ReceiveAsync(token);
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        // The game server socket is temporarily unavailable; do not kill the peer loop.
                        continue;
                    }

                    var handle = GCHandle.Alloc(response.Buffer, GCHandleType.Pinned);
                    try
                    {
                        var identity = peerIdentity;
                        var sendResult = SteamNetworkingMessages.SendMessageToUser(
                            ref identity,
                            handle.AddrOfPinnedObject(),
                            (uint) response.Buffer.Length,
                            Constants.k_nSteamNetworkingSend_UnreliableNoDelay,
                            VirtualChannel);

                        if (sendResult != EResult.k_EResultOK)
                        {
                            _logger.LogWarning(
    "[HOST] Steam P2P send to SteamID {SteamId} failed with {Result}",
    peerSteamId,
    sendResult);
                        }
                    }
                    finally
                    {
                        handle.Free();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error forwarding response to peer {PeerId}", peerSteamId);
            }
        }, token);

        return udp;
    }

    public void Stop()
    {
        IsRunning = false;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;

        _mainUdpClient?.Close();
        _mainUdpClient?.Dispose();
        _mainUdpClient = null;

        foreach (var socket in _hostClientSockets.Values)
        {
            socket.Close();
            socket.Dispose();
        }
        _hostClientSockets.Clear();

        // Перестаём автоматически принимать P2P-сессии, когда прокси остановлен,
        // иначе клиент будет считать сессию установленной, а пакеты будут пропадать.
        _sessionRequestCallback?.Dispose();
        _sessionRequestCallback = null;
    }

    public void Dispose() => Stop();
}
