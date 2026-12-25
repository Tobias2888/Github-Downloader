using System.Reflection;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Operations;
using GithubDownloader.Desktop.Models;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class SharedSettingsTests : IDisposable
{
    private static readonly FieldInfo DesktopPath = typeof(AppSettings).GetField("_appSettingsFilePath", BindingFlags.NonPublic | BindingFlags.Static)!;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghd-shared-settings-" + Guid.NewGuid().ToString("N"));
    private readonly string _previousPath = SharedSettings.FilePath;
    private readonly string _previousDesktopPath = (string)DesktopPath.GetValue(null)!;

    public SharedSettingsTests()
    {
        Directory.CreateDirectory(_root);
        SharedSettings.FilePath = Path.Combine(_root, "settings.json");
        DesktopPath.SetValue(null, Path.Combine(_root, "appsettings.json"));
    }

    [Fact]
    public void SettingsOfOlderVersionsSurviveTheDesktopAppSavingItsOwn()
    {
        File.WriteAllText(Path.Combine(_root, "appsettings.json"), """
            {"WindowState":0,"AutoCheckForUpdates":false,"CheckForUpdatesInterval":17,"GlobalDownloadPath":"/data",
             "DefaultAssetRule":"*.zip","LocalInstallerVersionsToKeep":null,"LogsToKeep":7,"Notifications":{"Enabled":false}}
            """);
        Assert.Null(LocalInstallerRetention.LoadLimit());

        AppSettings settings = AppSettings.Load();
        settings.Save();

        Assert.False(AppSettings.Load().Notifications.Enabled);
        Assert.DoesNotContain("LogsToKeep", File.ReadAllText(Path.Combine(_root, "appsettings.json")));
        SharedSettings shared = SharedSettings.Load();
        Assert.False(shared.AutoCheckForUpdates);
        Assert.Equal(17, shared.CheckForUpdatesInterval);
        Assert.Equal("/data", shared.GlobalDownloadPath);
        Assert.Equal("*.zip", shared.DefaultAssetRule);
        Assert.Null(shared.LocalInstallerVersionsToKeep);
        Assert.Equal(7, shared.LogsToKeep);
        Assert.Null(LocalInstallerRetention.LoadLimit());
    }

    [Fact]
    public void ImportingAnOlderExportReplacesTheSharedSettings()
    {
        string source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "repos.json"), "[]");
        File.WriteAllText(Path.Combine(source, "appsettings.json"), "{\"CheckForUpdatesInterval\":17}");
        string archive = Path.Combine(_root, "old.zip");
        ConfigurationArchive.Export(archive, InstallerExportMode.None, source);
        new SharedSettings { CheckForUpdatesInterval = 99 }.Save();

        ConfigurationArchive.Import(archive, _root);

        Assert.Equal(17, SharedSettings.Load().CheckForUpdatesInterval);
    }

    [Fact]
    public async Task ConfigurationCannotBeReplacedWhileAnOperationRuns()
    {
        string cached = Path.Combine(FileManager.CachePath, "downloading");
        Directory.CreateDirectory(FileManager.CachePath);
        await File.WriteAllTextAsync(cached, "partial");
        string repositories = Path.Combine(_root, "repos.json");
        await File.WriteAllTextAsync(repositories, "[]");
        using (RunningOperations.Begin())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => FileManager.ImportRepoConfig(repositories));
            await Assert.ThrowsAsync<InvalidOperationException>(() => FileManager.LoadRepos());
            Assert.Throws<InvalidOperationException>(() => ConfigurationArchive.Import(repositories, _root));
            Assert.True(File.Exists(cached));
        }
        Assert.False(RunningOperations.Any);
        File.Delete(cached);
    }

    public void Dispose()
    {
        SharedSettings.FilePath = _previousPath;
        DesktopPath.SetValue(null, _previousDesktopPath);
        Directory.Delete(_root, recursive: true);
    }
}
