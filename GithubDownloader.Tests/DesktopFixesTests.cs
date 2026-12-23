using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Models;
using GithubDownloader.Desktop;
using GithubDownloader.Desktop.Models;
using GithubDownloader.Desktop.Views;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class DesktopFixesTests : IDisposable
{
    private readonly string _settingsPath = Path.Combine(FileManager.AppdataPath, "appsettings.json");
    private readonly string? _previousSettings;

    public DesktopFixesTests()
    {
        Directory.CreateDirectory(FileManager.AppdataPath);
        _previousSettings = File.Exists(_settingsPath) ? File.ReadAllText(_settingsPath) : null;
    }

    [Fact]
    public void RepositoryWithoutPublishedReleaseIsNotAnUpdate()
    {
        Repo noRelease = new() { Url = "", Name = "owner/none", CurrentInstallTag = "v1", Tag = "", HasRelease = false };

        Assert.False(App.HasAvailableUpdates([noRelease]));
    }

    [Fact]
    public void NewerReleaseIsAnUpdate()
    {
        Repo upToDate = new() { Url = "", Name = "owner/current", CurrentInstallTag = "v2", Tag = "v2" };
        Repo outdated = new() { Url = "", Name = "owner/old", CurrentInstallTag = "v1", Tag = "v2" };

        Assert.False(App.HasAvailableUpdates([upToDate]));
        Assert.True(App.HasAvailableUpdates([upToDate, outdated]));
    }

    [Theory]
    [InlineData("owner/app")]
    [InlineData("OWNER/App")]
    public void TrackedRepositoryIsDetectedCaseInsensitively(string name)
    {
        Repo[] tracked = [new() { Url = "", Name = "owner/app" }];

        Assert.True(HomeView.IsAlreadyTracked(tracked, name));
        Assert.False(HomeView.IsAlreadyTracked(tracked, "owner/other"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void InvalidUpdateIntervalFallsBackToDefault(int interval)
    {
        File.WriteAllText(_settingsPath, $"{{\"CheckForUpdatesInterval\":{interval}}}");

        AppSettings settings = AppSettings.Load(writeLogs: false);

        Assert.Equal(SharedSettings.DefaultCheckForUpdatesInterval, settings.Shared.CheckForUpdatesInterval);
    }

    [Fact]
    public void ValidUpdateIntervalIsKept()
    {
        File.WriteAllText(_settingsPath, "{\"CheckForUpdatesInterval\":17}");

        Assert.Equal(17, AppSettings.Load(writeLogs: false).Shared.CheckForUpdatesInterval);
    }

    public void Dispose()
    {
        // Loading moved the shared settings to their own file.
        File.Delete(SharedSettings.FilePath);
        if (_previousSettings is not null) File.WriteAllText(_settingsPath, _previousSettings);
        else if (File.Exists(_settingsPath)) File.Delete(_settingsPath);
    }
}
