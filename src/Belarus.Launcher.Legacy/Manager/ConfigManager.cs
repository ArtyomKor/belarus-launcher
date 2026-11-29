using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

using Belarus.Launcher.Core.Models;
using Belarus.Launcher.Core.Services;
using Belarus.Launcher.Core.Storage;

namespace Belarus.Launcher.Legacy.Manager;

public static class ConfigManager
{
    public static void SaveSettings(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrEmpty(settings.Username))
        {
            throw new Exception("Username not specified");
        }

        if (!Directory.Exists(DirectoryStorage.AppData))
        {
            Directory.CreateDirectory(DirectoryStorage.AppData);
        }

        using var fileStream = new FileStream(PathStorage.LauncherSetting,
            FileMode.Create);
        using var writer = new StreamWriter(fileStream);

        var options = new JsonSerializerOptions
        {
            AllowTrailingCommas = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            WriteIndented = true
        };
        var json = JsonSerializer.Serialize(settings, options);
        writer.Write(json);
    }

    public static UserSettings LoadSettings(ISteamService? steamService = null)
    {
        UserSettings settings;

        if (!File.Exists(PathStorage.LauncherSetting))
        {
            settings = new UserSettings();
        }
        else
        {
            try
            {
                var json = File.ReadAllText(PathStorage.LauncherSetting);
                settings = JsonSerializer.Deserialize<UserSettings>(json) ?? new UserSettings();
            }
            catch
            {
                settings = new UserSettings();
            }
        }

        if (steamService is { IsInitialized: true } && !string.IsNullOrWhiteSpace(steamService.CurrentUserName))
        {
            settings.Username = steamService.CurrentUserName;
        }

        return settings;
    }
}
