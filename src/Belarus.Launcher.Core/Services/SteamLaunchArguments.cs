namespace Belarus.Launcher.Core.Services;

/// <summary>
/// Разбор аргументов, с которыми Steam запускает игру после принятия приглашения в лобби.
/// </summary>
public static class SteamLaunchArguments
{
    private const string ConnectLobbyArgument = "+connect_lobby";

    public static bool TryGetLobbyId(IReadOnlyList<string> arguments, out ulong lobbyId)
    {
        lobbyId = 0;

        for (var i = 0; i < arguments.Count - 1; i++)
        {
            if (!arguments[i].Equals(ConnectLobbyArgument, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ulong.TryParse(arguments[i + 1], out var parsed) && parsed != 0)
            {
                lobbyId = parsed;
                return true;
            }
        }

        return false;
    }
}
