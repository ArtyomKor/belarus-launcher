using Belarus.Launcher.Core.Http;
using Belarus.Launcher.Core.Manager;
using Belarus.Launcher.Core.Models;
using Belarus.Launcher.Core.Services;
using Belarus.Launcher.Core.Storage;
using Belarus.Launcher.Core.Validators;
using Belarus.Launcher.Manager;
using Belarus.Launcher.ViewModels;
using Belarus.Launcher.ViewModels.Validators;
using Belarus.Launcher.Views;

using Microsoft.Extensions.DependencyInjection;

namespace Belarus.Launcher.Injection;

internal static class ServiceCollectionExtensions
{
    // GitHub API may be unreachable without a VPN. Short timeouts keep the splash screen
    // from freezing for the default 100 seconds per request.
    private static readonly TimeSpan ConnectionCheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GitHubApiTimeout = TimeSpan.FromSeconds(20);

    private static readonly Action<IServiceProvider, HttpClient> _configureClient = (_, httpClient) =>
        HttpClientConfiguration.Configure(httpClient, UriStorage.BelarusApiUri, UriStorage.GitHubToken);

    public static IServiceCollection AddManagers(this IServiceCollection services)
    {
        services.AddSingleton<IWindowManager, WindowManager>();
        services.AddHttpClient<IFileDownloadManager, FileDownloadManager>()
           .ConfigurePrimaryHttpMessageHandler(HttpClientConfiguration.CreateHttpHandler)
           .ConfigureHttpClient(_configureClient);
        services.AddSingleton<UserManager>();
        services.AddHttpClient<InitializerManager>()
           .ConfigurePrimaryHttpMessageHandler(HttpClientConfiguration.CreateHttpHandler)
           .ConfigureHttpClient(_configureClient)
           .ConfigureHttpClient(client => client.Timeout = ConnectionCheckTimeout);
        services.AddSingleton<IApplicationLocaleManager, LocalizationManager>();
        services.AddScoped<ISplashScreenManager, SplashScreenManager>();

        return services;
    }

    public static IServiceCollection AddServices(this IServiceCollection services)
    {
        services.AddHttpClient<IGitStorageApiService, GitHubApiService>()
            .ConfigurePrimaryHttpMessageHandler(HttpClientConfiguration.CreateHttpHandler)
            .ConfigureHttpClient(_configureClient)
            .ConfigureHttpClient(client => client.Timeout = GitHubApiTimeout);
        services.AddTransient<IGameReleaseService, GameReleaseService>();
        services.AddTransient<IReleaseComparerService<GitHubRelease>, ReleaseComparerService>();
        services.AddTransient<IUpdaterService, UpdaterService>();
        services.AddTransient<IDownloadResourcesService, DownloadResourcesService>();
        services.AddSingleton<ISteamService, SteamService>();
        services.AddSingleton<ISteamP2PProxyService, SteamP2PProxyService>();

        return services;
    }

    public static IServiceCollection AddPresentationServices(this IServiceCollection services)
    {
        services.AddViewModels();
        services.AddViews();

        return services;
    }

    public static IServiceCollection AddViewModels(this IServiceCollection services)
    {
        services.AddTransient<SplashScreenViewModel>();
        services.AddTransient<LinkViewModel>();
        services.AddTransient<NewsSliderViewModel>();
        services.AddSingleton<LauncherViewModel>();
        services.AddTransient<DownloadMenuViewModel>();
        services.AddTransient<GameMenuViewModel>();
        services.AddTransient<AuthorizationViewModel>();
        services.AddSingleton<StartGameViewModel>();
        services.AddSingleton<MainWindowViewModel>();

        return services;
    }

    public static IServiceCollection AddViews(this IServiceCollection services)
    {
        services.AddTransient<AuthorizationView>();
        services.AddTransient<DownloadMenuView>();
        services.AddSingleton<GameMenuView>();
        services.AddSingleton<LauncherView>();
        services.AddSingleton<LinkView>();
        services.AddSingleton<NewsSliderView>();
        services.AddTransient<NewsView>();
        services.AddTransient<SplashScreenView>();
        services.AddSingleton<StartGameView>();

        return services;
    }

    public static IServiceCollection AddValidators(this IServiceCollection services)
    {
        services.AddTransient<GameDirectoryValidator>();
        services.AddTransient<AuthenticationViewModelValidator>();
        services.AddTransient<StartGameViewModelValidator>();
        services.AddTransient<IAuthenticationValidator, AuthenticationValidator>();
        services.AddTransient<IStartGameValidator, StartGameValidator>();

        return services;
    }
}
