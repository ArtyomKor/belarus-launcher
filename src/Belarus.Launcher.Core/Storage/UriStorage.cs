namespace Belarus.Launcher.Core.Storage;

/// <summary>
/// Адреса GitHub-репозиториев, зашитые в exe.
/// </summary>
public static class UriStorage
{
    public const string OwnerLogin = "ArtyomKor";

    // Обновления самого лаунчера.
    public const string LauncherRepository = "ArtyomKor/belarus-launcher";

    // Данные игры: база — оригинальный репозиторий, оверлей — свой.
    public const string ModDataRepository = "Belarus-Mod/Mod-Data";
    public const string OverlayModDataRepository = "ArtyomKor/Mod-Data";

    public static Uri LauncherApiUri => new($"https://api.github.com/repos/{LauncherRepository}/");
    public static Uri BelarusApiUri => new($"https://api.github.com/repos/{ModDataRepository}/");
    public static Uri OverlayApiUri => new($"https://api.github.com/repos/{OverlayModDataRepository}/");

    public static Uri AuthorUri => new($"https://github.com/{OwnerLogin}/");
    public static Uri LauncherUri => new($"https://github.com/{LauncherRepository}/");

    // Для публичных репозиториев токен не нужен.
    public static string GitHubToken => string.Empty;
}
