using Belarus.Launcher.Core.Models;
using Belarus.Launcher.Core.Storage;

using Microsoft.Extensions.Logging;

namespace Belarus.Launcher.Core.Services;

/// <summary>
/// Combines the game data from two GitHub repositories:
/// <list type="bullet">
/// <item>the original repository (<see cref="UriStorage.BelarusApiUri"/>) is the base;</item>
/// <item>the personal overlay repository (<see cref="UriStorage.OverlayApiUri"/>) overrides it.</item>
/// </list>
/// Assets and hash manifest entries from the overlay win by file name.
/// </summary>
public class GameReleaseService(
    ILogger<GameReleaseService>? logger,
    IGitStorageApiService gitStorageApiService) : IGameReleaseService
{
    private readonly ILogger<GameReleaseService>? _logger = logger;
    private readonly IGitStorageApiService _gitStorageApiService = gitStorageApiService;

    public async Task<GameReleaseResult?> GetReleaseAsync(CancellationToken cancellationToken = default)
    {
        // Both repositories are queried in parallel: a blocked or slow network must not double the wait.
        var baseReleaseTask = GetReleaseSafeAsync(UriStorage.BelarusApiUri, cancellationToken);
        var overlayReleaseTask = GetReleaseSafeAsync(UriStorage.OverlayApiUri, cancellationToken);
        await Task.WhenAll(baseReleaseTask, overlayReleaseTask);

        var baseRelease = await baseReleaseTask;
        var overlayRelease = await overlayReleaseTask;

        if (baseRelease is null && overlayRelease is null)
        {
            _logger?.LogError("Neither the base nor the overlay Mod-Data release is available");
            return null;
        }

        var release = BuildCombinedRelease(baseRelease, overlayRelease);
        var hashResources = await BuildCombinedHashResourcesAsync(baseRelease, overlayRelease, cancellationToken);

        if (hashResources is null)
        {
            // A partially downloaded manifest would make the launcher think only a few files exist.
            // Treat it as a failed release check and fall back to the local cache.
            _logger?.LogError("Failed to download the game hash manifest. The cached release will be used");
            return null;
        }

        _logger?.LogInformation(
            "Combined game release {Tag}: {Assets} assets, {Files} hash entries",
            release.TagName, release.Assets?.Count ?? 0, hashResources.Count);

        return new GameReleaseResult(release, hashResources);
    }

    private async Task<GitHubRelease?> GetReleaseSafeAsync(Uri repository, CancellationToken cancellationToken)
    {
        try
        {
            return await _gitStorageApiService.GetLastReleaseAsync(repository, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger?.LogError("Failed to get the last release from {Repository}: {Message}", repository, exception.Message);
            return null;
        }
    }

    private static GitHubRelease BuildCombinedRelease(GitHubRelease? baseRelease, GitHubRelease? overlayRelease)
    {
        // Start from the base release (or the overlay if the base is missing) so all metadata stays valid.
        var source = baseRelease ?? overlayRelease!;

        var assets = new Dictionary<string, Asset>(StringComparer.OrdinalIgnoreCase);
        AddAssets(assets, baseRelease);
        AddAssets(assets, overlayRelease);

        var tags = new List<string>(2);
        if (baseRelease is not null)
        {
            tags.Add(baseRelease.TagName);
        }
        if (overlayRelease is not null && !tags.Contains(overlayRelease.TagName, StringComparer.OrdinalIgnoreCase))
        {
            tags.Add(overlayRelease.TagName);
        }

        var combined = new GitHubRelease
        {
            Url = source.Url,
            AssetsUrl = source.AssetsUrl,
            UploadUrl = source.UploadUrl,
            HtmlUrl = source.HtmlUrl,
            Id = source.Id,
            NodeId = source.NodeId,
            // The tag changes whenever either repository publishes a new release,
            // so ReleaseComparerService detects any update.
            TagName = string.Join('+', tags),
            TargetCommitish = source.TargetCommitish,
            Name = source.Name,
            Draft = false,
            PreRelease = false,
            CreatedAt = source.CreatedAt,
            PublishedAt = source.PublishedAt,
            TarballUrl = source.TarballUrl,
            ZipballUrl = source.ZipballUrl,
            Body = source.Body,
            // Keep the order deterministic, because the serialized release is used to detect changes.
            Assets = assets.Values
                .OrderBy(asset => asset.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
        };

        return combined;
    }

    private static void AddAssets(Dictionary<string, Asset> assets, GitHubRelease? release)
    {
        if (release?.Assets is null)
        {
            return;
        }

        foreach (var asset in release.Assets)
        {
            if (asset is null || string.IsNullOrWhiteSpace(asset.Name))
            {
                continue;
            }

            // Later (overlay) assets replace earlier (base) ones with the same name.
            assets[asset.Name] = asset;
        }
    }

    private async Task<IList<GameResource>?> BuildCombinedHashResourcesAsync(
        GitHubRelease? baseRelease,
        GitHubRelease? overlayRelease,
        CancellationToken cancellationToken)
    {
        var resources = new Dictionary<string, GameResource>(StringComparer.OrdinalIgnoreCase);

        var baseResourcesTask = GetHashResourcesSafeAsync(baseRelease, cancellationToken);
        var overlayResourcesTask = GetHashResourcesSafeAsync(overlayRelease, cancellationToken);
        await Task.WhenAll(baseResourcesTask, overlayResourcesTask);

        var baseResources = await baseResourcesTask;
        if (baseRelease is not null && baseResources is null)
        {
            return null;
        }

        AddHashResources(resources, baseResources, allowedTitles: null);

        var overlayResources = await overlayResourcesTask;
        if (overlayRelease is not null && overlayResources is null)
        {
            return null;
        }
        // Only files that are actually uploaded to the overlay release may override the base manifest.
        // Otherwise the expected hash and the download URL could belong to different versions.
        var overlayAssets = overlayRelease?.Assets?
            .Select(asset => asset.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        AddHashResources(resources, overlayResources, overlayAssets);

        return resources.Values.ToList();
    }

    private async Task<IList<GameResource>?> GetHashResourcesSafeAsync(GitHubRelease? release, CancellationToken cancellationToken)
    {
        if (release is null)
        {
            return null;
        }

        try
        {
            return await _gitStorageApiService
                .DownloadJsonFromReleaseAsync<IList<GameResource>>(release, FileNameStorage.HashResources, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                "Failed to download {FileName} from release {Tag}: {Message}",
                FileNameStorage.HashResources, release.TagName, exception.Message);
            return null;
        }
    }

    private static void AddHashResources(
        Dictionary<string, GameResource> resources,
        IList<GameResource>? gameResources,
        IReadOnlySet<string>? allowedTitles)
    {
        if (gameResources is null)
        {
            return;
        }

        foreach (var resource in gameResources)
        {
            if (resource is null || string.IsNullOrWhiteSpace(resource.Title))
            {
                continue;
            }

            if (allowedTitles is not null && !allowedTitles.Contains(resource.Title))
            {
                continue;
            }

            // A file is identified by its directory and name; the overlay always wins.
            var key = $"{resource.Directory}/{resource.Title}";
            resources[key] = resource;
        }
    }
}
