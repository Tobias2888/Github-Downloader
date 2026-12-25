using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Installation;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class AppImageIconTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ghd-appimage-" + Guid.NewGuid().ToString("N"));

    public AppImageIconTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task ConsecutiveAppImagesDoNotShareExtractedFiles()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Like the real extractor, ln leaves an existing .DirIcon link in place.
        string first = CreateAppImage("first", """
            mkdir -p squashfs-root/usr/icons
            echo first > squashfs-root/usr/icons/first.png
            ln -s usr/icons/first.png squashfs-root/first.png
            ln -s first.png squashfs-root/.DirIcon
            """);
        string second = CreateAppImage("second", """
            mkdir -p squashfs-root
            echo second > squashfs-root/second.svg
            ln -s second.svg squashfs-root/.DirIcon 2>/dev/null || true
            """);

        Assert.Equal("first", await ExtractIconAsync(first));
        Assert.Equal("second", await ExtractIconAsync(second));
        Assert.Empty(Directory.GetDirectories(FileManager.CachePath, "appimage-*"));
    }

    [Fact]
    public async Task LinksResolveRelativeToTheirOwnDirectory()
    {
        if (!OperatingSystem.IsLinux()) return;
        string appImage = CreateAppImage("nested", """
            mkdir -p squashfs-root/usr/icons
            echo nested > squashfs-root/usr/icons/real.png
            ln -s real.png squashfs-root/usr/icons/alias.png
            ln -s usr/icons/alias.png squashfs-root/.DirIcon
            """);
        Assert.Equal("nested", await ExtractIconAsync(appImage));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("ln -s missing.png squashfs-root/.DirIcon")]
    [InlineData("ln -s .DirIcon squashfs-root/.DirIcon")]
    [InlineData("ln -s /etc/hostname squashfs-root/.DirIcon")]
    [InlineData("ln -s /etc squashfs-root/usr; ln -s usr/passwd squashfs-root/.DirIcon")]
    [InlineData("mkdir ../outside-$$; echo secret > ../outside-$$/icon.png; ln -s ../../outside-$$ squashfs-root/usr; ln -s usr/icon.png squashfs-root/.DirIcon")]
    [InlineData("ln -s loop squashfs-root/loop; ln -s loop/icon.png squashfs-root/.DirIcon")]
    public async Task UnusableDirIconFallsBackToTheDesktopEntryIcon(string command)
    {
        if (!OperatingSystem.IsLinux()) return;
        string appImage = CreateAppImage("fallback", $"""
            mkdir -p squashfs-root
            {command}
            echo wrong > squashfs-root/launch-error.svg
            echo app > squashfs-root/org.example.App.svg
            echo Icon=org.example.App > squashfs-root/app.desktop
            """);
        Assert.Equal("app", await ExtractIconAsync(appImage));
    }

    [Fact]
    public async Task LinkedFoldersInsideTheAppImageWork()
    {
        if (!OperatingSystem.IsLinux()) return;
        // Some AppImages extract to AppDir and only link squashfs-root to it.
        string appImage = CreateAppImage("linked-folder", """
            mkdir -p AppDir/usr/share/icons AppDir/usr/lib
            ln -s AppDir squashfs-root
            echo linked > AppDir/usr/share/icons/app.png
            ln -s ../share/icons AppDir/usr/lib/icons
            ln -s usr/lib/icons/app.png AppDir/.DirIcon
            """);
        Assert.Equal("linked", await ExtractIconAsync(appImage));
    }

    [Fact]
    public async Task AnExtractedFolderThatIsALinkToTheOutsideIsIgnored()
    {
        if (!OperatingSystem.IsLinux()) return;
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, ".DirIcon"), "secret");
        Assert.Null(await ExtractIconAsync(CreateAppImage("linked-root", $"ln -s '{outside}' squashfs-root")));
    }

    [Fact]
    public async Task MissingIconDoesNotFailTheInstallation()
    {
        if (!OperatingSystem.IsLinux()) return;
        string appImage = CreateAppImage("no-icon", "mkdir -p squashfs-root");
        Assert.Null(await ExtractIconAsync(appImage));
    }

    private async Task<string?> ExtractIconAsync(string appImage)
    {
        string icon = appImage + ".icon";
        await PackageInstaller.ExtractAppImageIconAsync(appImage, icon);
        return File.Exists(icon) ? (await File.ReadAllTextAsync(icon)).Trim() : null;
    }

    private string CreateAppImage(string name, string script)
    {
        string path = Path.Combine(_root, name + ".AppImage");
        File.WriteAllText(path, "#!/bin/sh\nset -e\n" + script.ReplaceLineEndings("\n") + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
