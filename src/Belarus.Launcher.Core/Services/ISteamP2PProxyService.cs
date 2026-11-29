using System;
using System.Collections.Generic;
using System.Text;

namespace Belarus.Launcher.Core.Services;

public interface ISteamP2PProxyService : IDisposable
{
    bool IsRunning { get; }
    int LocalProxyPort { get; }

    /// <summary>
    /// Запускает туннель на стороне хоста: пересылает пакеты от друзей из Steam в локальный сервер игры (127.0.0.1:gameServerPort).
    /// </summary>
    void StartHostProxy(int gameServerPort = 5446);

    /// <summary>
    /// Запускает туннель на стороне клиента: слушает локальный порт и пересылает пакеты игры хосту в Steam.
    /// </summary>
    int StartClientProxy(ulong hostSteamId);

    void Stop();
}
