using Belarus.Launcher.Core.Models;

namespace Belarus.Launcher.Core.Services;

/// <summary>
/// Builds a combined game release from two GitHub repositories:
/// the original Mod-Data repository (base) and the personal overlay repository (priority).
/// </summary>
public interface IGameReleaseService
{
    Task<GameReleaseResult?> GetReleaseAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Combined release plus the merged hash manifest of all game files.
/// </summary>
public sealed record GameReleaseResult(GitHubRelease Release, IList<GameResource> HashResources);
