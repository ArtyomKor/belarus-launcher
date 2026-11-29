using Belarus.Launcher.Core.Models;

using Steamworks;

namespace Belarus.Launcher.Core.Services;

public interface ISteamService : IDisposable
{
    bool IsInitialized { get; }
    ulong CurrentUserId { get; }
    string CurrentUserName { get; }
    ulong CurrentLobbyId { get; }

    event Action<ulong>? OnLobbyJoinRequested;
    event Action<ulong>? OnLobbyStateChanged;

    event Action<ulong, string>? OnLobbyChatMessageReceived;

    bool Initialize();
    IReadOnlyList<SteamFriend> GetFriends();
    IReadOnlyList<ulong> GetLobbyMembers();
    Task<ulong?> CreateLobbyAsync(int maxMembers = 4, CancellationToken cancellationToken = default);
    Task<bool> JoinLobbyAsync(ulong lobbyId, CancellationToken cancellationToken = default);
    void LeaveLobby();
    void InviteFriend(ulong friendSteamId);
    bool SendLobbyMessage(string message);
}
