using System.Text.Json;
using FileLib;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Repositories;
using LoggerLib;

namespace GithubDownloader.Core.Configuration;

/// <summary>Settings that apply to every interface. Settings of a single app, such as its window state, stay in that app.</summary>
public sealed class SharedSettings
{
    public const string FileName = "settings.json";
    public const int DefaultCheckForUpdatesInterval = 5;

    /// <summary>Held these settings, together with the desktop app's own, before they were split.</summary>
    internal const string LegacyFileName = "appsettings.json";

    internal static string FilePath { get; set; } = Path.Join(FileManager.AppdataPath, FileName);
    private static string LegacyFilePath => Path.Join(Path.GetDirectoryName(FilePath), LegacyFileName);

    /// <summary>The file that currently holds the settings; it may not exist.</summary>
    internal static string CurrentFilePath => File.Exists(FilePath) ? FilePath : LegacyFilePath;

    private int _logsToKeep = 30;

    public bool AutoCheckForUpdates { get; set; } = true;
    public int CheckForUpdatesInterval { get; set; } = DefaultCheckForUpdatesInterval;
    public string GlobalDownloadPath { get; set; } = DirectoryHelper.GetUserDirPath();
    public string DefaultAssetRule { get; set; } = AssetSelection.GetDefaultRule();
    public int? LocalInstallerVersionsToKeep { get; set; } = LocalInstallerRetention.DefaultVersionsToKeep;

    /// <summary>-1 keeps all log files.</summary>
    public int LogsToKeep
    {
        get => _logsToKeep;
        set => _logsToKeep = value == -1 || value >= 1 ? value : -1;
    }

    public static SharedSettings Load()
    {
        string path = CurrentFilePath;
        if (!File.Exists(path)) return new SharedSettings();

        SharedSettings settings = Deserialize(File.ReadAllText(path));
        // A timer interval of zero or less is invalid; the settings UI and import never allow it.
        if (settings.CheckForUpdatesInterval <= 0) settings.CheckForUpdatesInterval = DefaultCheckForUpdatesInterval;
        if (settings.LocalInstallerVersionsToKeep < 0) settings.LocalInstallerVersionsToKeep = LocalInstallerRetention.DefaultVersionsToKeep;
        // The desktop app drops these settings from the old file when it saves its own, so move them first.
        if (path != FilePath) settings.Save();
        return settings;
    }

    /// <exception cref="InvalidDataException">The settings are incomplete or contain an invalid value.</exception>
    internal static SharedSettings Parse(string json)
    {
        SharedSettings settings = Deserialize(json);
        if (settings.CheckForUpdatesInterval <= 0) throw new InvalidDataException("Invalid update interval.");
        if (settings.LocalInstallerVersionsToKeep < 0) throw new InvalidDataException("Invalid installer retention setting.");
        return settings;
    }

    private static SharedSettings Deserialize(string json)
    {
        SharedSettings settings = JsonSerializer.Deserialize<SharedSettings>(json) ?? new SharedSettings();
        settings.DefaultAssetRule ??= AssetSelection.GetDefaultRule();
        settings.GlobalDownloadPath ??= DirectoryHelper.GetUserDirPath();
        return settings;
    }

    internal string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            AtomicFile.WriteAllText(FilePath, ToJson());
        }
        catch (Exception exception)
        {
            if (Logger.HasFileBeenCreated) _ = Logger.LogE($"Shared settings save failed ({exception.GetType().Name})");
            throw;
        }
    }
}
