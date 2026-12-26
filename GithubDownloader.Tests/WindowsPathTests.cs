using GithubDownloader.Cli;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class WindowsPathTests
{
    private const string Folder = @"C:\Program Files\tobias2888\Github-Downloader\";

    [Theory]
    [InlineData(@"%SystemRoot%\system32;C:\Tools\", @"%SystemRoot%\system32;C:\Tools\;C:\Program Files\tobias2888\Github-Downloader")]
    [InlineData(@"C:\Tools;", @"C:\Tools;C:\Program Files\tobias2888\Github-Downloader")]
    [InlineData("", @"C:\Program Files\tobias2888\Github-Downloader")]
    [InlineData(@"C:\Tools;c:\program files\tobias2888\github-downloader\;D:\", @"C:\Tools;c:\program files\tobias2888\github-downloader\;D:\")]
    [InlineData("\"C:\\Program Files\\tobias2888\\Github-Downloader\"", "\"C:\\Program Files\\tobias2888\\Github-Downloader\"")]
    public void AddingKeepsOtherEntriesAndAddsTheFolderOnce(string path, string expected) =>
        Assert.Equal(expected, WindowsPath.Change(path, Folder, add: true));

    [Theory]
    [InlineData(@"%SystemRoot%\system32;C:\Program Files\tobias2888\Github-Downloader;C:\Tools\", @"%SystemRoot%\system32;C:\Tools\")]
    [InlineData(@"C:\Tools;C:\PROGRAM FILES\tobias2888\Github-Downloader\", @"C:\Tools")]
    [InlineData(@"C:\Tools;;C:\Program Files\tobias2888\Github-Downloader-Other;", @"C:\Tools;;C:\Program Files\tobias2888\Github-Downloader-Other;")]
    public void RemovingOnlyTakesOutTheFolder(string path, string expected) =>
        Assert.Equal(expected, WindowsPath.Change(path, Folder, add: false));

    [Fact]
    public void LongPathsAreNotCutOff()
    {
        string path = string.Join(';', Enumerable.Range(0, 2000).Select(index => $@"C:\Tools\{index}"));

        string added = WindowsPath.Change(path, Folder, add: true);

        Assert.StartsWith(path + ";", added);
        Assert.Equal(path, WindowsPath.Change(added, Folder, add: false));
    }

    [Theory]
    [InlineData("add")]
    [InlineData("other")]
    public void OutsideWindowsNothingIsChanged(string action)
    {
        if (OperatingSystem.IsWindows()) return;
        using StringWriter error = new();

        Assert.Equal(2, WindowsPath.Execute([WindowsPath.Command, action], error));
        Assert.NotEmpty(error.ToString());
    }
}
