using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Providers;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class AccessTokenStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ghd-token-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    [Fact]
    public void FileStoreKeepsTokenReadableOnlyByOwner()
    {
        FileAccessTokenStore store = new(Path.Combine(_directory, "data", "github-token"));
        Assert.Null(store.Lookup(ProviderInstance.GitHub));

        store.Store(ProviderInstance.GitHub, "ghp_first");
        store.Store(ProviderInstance.GitHub, "ghp_second");
        Assert.Equal("ghp_second", store.Lookup(ProviderInstance.GitHub));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.PathOf(ProviderInstance.GitHub)));
        }

        store.Clear(ProviderInstance.GitHub);
        Assert.Null(store.Lookup(ProviderInstance.GitHub));
        store.Clear(ProviderInstance.GitHub);
    }

    [Fact]
    public void FileStoreTreatsEmptyFileAsNoToken()
    {
        FileAccessTokenStore store = new(Path.Combine(_directory, "github-token"));
        Directory.CreateDirectory(_directory);
        File.WriteAllText(store.PathOf(ProviderInstance.GitHub), "\n");
        Assert.Null(store.Lookup(ProviderInstance.GitHub));
    }
}
