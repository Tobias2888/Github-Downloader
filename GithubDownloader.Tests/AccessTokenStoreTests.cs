using GithubDownloader.Core.Configuration;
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
        Assert.Null(store.Lookup());

        store.Store("ghp_first");
        store.Store("ghp_second");
        Assert.Equal("ghp_second", store.Lookup());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.Path));
        }

        store.Clear();
        Assert.Null(store.Lookup());
        store.Clear();
    }

    [Fact]
    public void FileStoreTreatsEmptyFileAsNoToken()
    {
        FileAccessTokenStore store = new(Path.Combine(_directory, "github-token"));
        Directory.CreateDirectory(_directory);
        File.WriteAllText(store.Path, "\n");
        Assert.Null(store.Lookup());
    }
}
