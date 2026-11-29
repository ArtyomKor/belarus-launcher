namespace Belarus.Launcher.Core.Models;

public record SteamFriend(ulong SteamId, string Name, bool IsOnline, bool IsPlayingSameGame);
