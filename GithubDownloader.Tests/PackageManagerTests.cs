using GithubDownloader.Core.Operations;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.History;
using GithubDownloader.Core;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Enums;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class PackageManagerTests
{
    [Theory]
    [InlineData("Warnung: komi-store: unknown key 'conflicts' in package description", true, LoggerLib.LogLevel.Warning)]
    [InlineData("Warnung: komi-store-1.9.4-1 ist aktuell -- Reinstalliere", true, LoggerLib.LogLevel.Warning)]
    [InlineData("warning: package is up to date", false, LoggerLib.LogLevel.Warning)]
    [InlineData(" W: package warning", true, LoggerLib.LogLevel.Warning)]
    [InlineData("error: failed to commit transaction", true, LoggerLib.LogLevel.Error)]
    [InlineData("Fehler: Installation fehlgeschlagen", true, LoggerLib.LogLevel.Error)]
    [InlineData("E: Could not get lock", false, LoggerLib.LogLevel.Error)]
    [InlineData("fatal: command failed", true, LoggerLib.LogLevel.Error)]
    [InlineData("Package manager diagnostic", true, LoggerLib.LogLevel.Warning)]
    [InlineData("Installing package", false, LoggerLib.LogLevel.Info)]
    public void PackageOutputUsesMessageSeverityRatherThanStderrAlone(string line, bool stderr, LoggerLib.LogLevel expected)
    {
        Assert.Equal(expected, PackageInstaller.ClassifyOutput(line, stderr));
    }

    [Fact]
    public void InstallerAuthorizationIsIsolatedBetweenInstances()
    {
        PackageInstaller desktop = new(new InstallationContext(Platform.Avalonia));
        PackageInstaller terminal = new(new InstallationContext(Platform.Terminal, "test-password"));
        System.Diagnostics.ProcessStartInfo desktopStart = desktop.CreatePackageInstallStartInfo("apt-get");
        System.Diagnostics.ProcessStartInfo terminalStart = terminal.CreatePackageInstallStartInfo("apt-get");
        Assert.Equal("/usr/bin/pkexec", desktopStart.FileName);
        Assert.False(desktopStart.RedirectStandardInput);
        Assert.Equal("/usr/bin/sudo", terminalStart.FileName);
        Assert.True(terminalStart.RedirectStandardInput);
        Assert.DoesNotContain("test-password", terminalStart.ArgumentList);
    }

    [Fact]
    public void RemovalUsesTheAuthorizationOfItsOwnOperation()
    {
        InstallationContext desktop = new(Platform.Avalonia);
        InstallationContext terminal = new(Platform.Terminal, "test-password");
        foreach (Func<string, InstallationContext, System.Diagnostics.ProcessStartInfo> create in new[]
                 { InstallationManager.CreateDebianRemovalStartInfo, InstallationManager.CreateArchRemovalStartInfo })
        {
            Assert.Equal("/usr/bin/pkexec", create("some-package", desktop).FileName);
            System.Diagnostics.ProcessStartInfo start = create("some-package", terminal);
            Assert.Equal("/usr/bin/sudo", start.FileName);
            Assert.True(start.RedirectStandardInput);
            Assert.DoesNotContain("test-password", start.ArgumentList);
        }
        Assert.DoesNotContain("test-password", terminal.ToString());
    }

    [Theory]
    [InlineData("app.pkg.tar.zst", true, true, true)]
    [InlineData("app.PKG.TAR.ZST", true, true, true)]
    [InlineData("app.pkg.tar.zst", true, false, false)]
    [InlineData("app.pkg.tar.zst", false, true, false)]
    [InlineData("app.tar.zst", true, true, false)]
    [InlineData("app.pkg.tar.zst.sig", true, true, false)]
    [InlineData("app.pacman", true, true, true)]
    [InlineData("app.PACMAN", true, true, true)]
    [InlineData("app.pacman", true, false, false)]
    [InlineData("app.pacman", false, true, false)]
    [InlineData("app.pacman.sig", true, true, false)]
    public void ArchInstallersRequirePacmanAndTheFullPackageSuffix(string name, bool linux, bool pacman, bool expected)
    {
        Assert.Equal(expected, UpdateManager.IsInstallerAsset(name, linux, false, pacman));
    }

    [Theory]
    [InlineData(Platform.Avalonia, 0)]
    [InlineData(Platform.Terminal, 0)]
    [InlineData(Platform.Terminal, 1)]
    [InlineData(Platform.Avalonia, 127)]
    public async Task PacmanUsesAnElevatedUpgradeCommandAndPropagatesFailure(Platform platform, int exitCode)
    {
        PackageInstaller packages = new(new InstallationContext(platform, "test-password"));
        string path = Path.GetFullPath("package with 'quotes'.pkg.tar.zst");
        bool called = false;
        bool result = await packages.InstallArchPackagesAsync([path], _ => { }, (start, _) =>
        {
            called = true;
            Assert.Equal(platform == Platform.Avalonia ? "/usr/bin/pkexec" : "/usr/bin/sudo", start.FileName);
            Assert.Equal(platform == Platform.Terminal, start.RedirectStandardInput);
            string[] arguments = start.ArgumentList.ToArray();
            Assert.Equal(new[] { "/usr/bin/pacman", "-U", "--noconfirm", "--", path }, arguments.TakeLast(5));
            Assert.DoesNotContain("test-password", arguments);
            Assert.False(start.UseShellExecute);
            return Task.FromResult(exitCode);
        });
        Assert.True(called);
        Assert.Equal(exitCode == 0, result);
    }

    private static RepositoryAsset NewPackage(string name) =>
        new(new Repo { Url = "", Name = "owner/" + name }, Path.GetFullPath(name + ".pkg.tar.zst"), "v2");

    private static InstallationManager Metadata() => new("/unused", "/unused", (start, _) =>
    {
        string file = Path.GetFileName(start.ArgumentList.Last());
        return Task.FromResult(file.StartsWith("damaged") ? new InstallationManager.CommandResult(1, "")
            : new InstallationManager.CommandResult(0, file.Split('.', '~')[0] + "\n"));
    });

    [Theory]
    [InlineData(Platform.Avalonia)]
    [InlineData(Platform.Terminal)]
    public async Task SeveralArchPackagesNeedOnePacmanCommand(Platform platform)
    {
        RepositoryAsset[] assets = [NewPackage("first"), NewPackage("damaged"), NewPackage("second"), NewPackage("third")];
        List<string[]> commands = [];
        IReadOnlyDictionary<Repo, string> failures = await new PackageInstaller(new InstallationContext(platform, "test-password"))
            .InstallTogetherAsync(assets, _ => { }, Metadata(), (start, _) =>
            {
                commands.Add(start.ArgumentList.ToArray());
                return Task.FromResult(0);
            });
        Assert.Equal(new[] { "/usr/bin/pacman", "-U", "--noconfirm", "--", assets[0].TempAssetPath, assets[2].TempAssetPath, assets[3].TempAssetPath },
            Assert.Single(commands).TakeLast(7));
        // One damaged file does not stop the others.
        Assert.Same(assets[1].Repo, Assert.Single(failures).Key);
        Assert.Equal(new[] { "first", "", "second", "third" }, assets.Select(asset => asset.Repo.InstalledArchPackage));
    }

    [Fact]
    public async Task ARefusedCommandInstallsNoneAndIsNotRepeated()
    {
        RepositoryAsset[] assets = [NewPackage("first"), NewPackage("second")];
        int commands = 0;
        IReadOnlyDictionary<Repo, string> failures = await new PackageInstaller(InstallationContext.Terminal)
            .InstallTogetherAsync(assets, _ => { }, Metadata(), (_, _) =>
            {
                commands++;
                return Task.FromResult(1);
            });
        Assert.Equal(1, commands);
        Assert.Equal(2, failures.Count);
        Assert.All(failures.Values, message => Assert.Contains("exit code 1. The packages were installed together", message));
        Assert.All(assets, asset => Assert.Empty(asset.Repo.InstalledArchPackage));
    }

    [Fact]
    public async Task TwoFilesOfTheSamePackageAreInstalledAfterEachOther()
    {
        RepositoryAsset[] assets = [NewPackage("app"), NewPackage("app~2"), NewPackage("other")];
        List<string[]> commands = [];
        Assert.Empty(await new PackageInstaller(InstallationContext.Terminal).InstallTogetherAsync(assets, _ => { }, Metadata(), (start, _) =>
        {
            commands.Add(start.ArgumentList.SkipWhile(argument => argument != "--").Skip(1).ToArray());
            return Task.FromResult(0);
        }));
        Assert.Equal(2, commands.Count);
        Assert.Equal(new[] { assets[0].TempAssetPath, assets[2].TempAssetPath }, commands[0]);
        Assert.Equal(new[] { assets[1].TempAssetPath }, commands[1]);
    }

    [Theory]
    [InlineData(false, ".pkg.tar.zst")]
    [InlineData(true, ".pkg.tar.zst")]
    [InlineData(false, ".pacman")]
    [InlineData(true, ".pacman")]
    public async Task NativeArchPackagesInstallInsteadOfExtractingAndKeepLocalCopies(bool success, string extension)
    {
        if (!InstallationManager.CanInstallArchPackages) return;
        string root = Path.Combine(Path.GetTempPath(), "ghd-arch-package-" + Guid.NewGuid().ToString("N"));
        HistoryStore previous = OperationHistory.Store;
        LocalAppStore previousApps = LocalApps.Store;
        Directory.CreateDirectory(root);
        try
        {
            OperationHistory.Store = new(Path.Combine(root, "history.json"));
            LocalApps.Store = new(Path.Combine(root, "apps.json"));
            string path = Path.Combine(root, "app" + extension);
            Assert.Contains(extension, LocalFileInstaller.SupportedExtensions);
            await File.WriteAllTextAsync(path, "package content");
            Assert.True(UpdateManager.IsInstallerAsset(path));
            Assert.False(ArchiveExtractor.IsSupportedArchive(path));
            Assert.False(ArchiveExtractor.IsSupportedArchive("app.PKG.TAR.ZST"));
            Assert.True(ArchiveExtractor.IsSupportedArchive("ordinary.tar.zst"));
            bool installed = false;
            bool result = await LocalFileInstaller.InstallAsync(path, _ => { }, _ => { }, null, asset =>
            {
                installed = true;
                Assert.Equal("package content", File.ReadAllText(asset.TempAssetPath));
                return Task.FromResult(success);
            }, Path.Combine(root, "cache"));
            Assert.True(installed);
            Assert.Equal(success, result);
            Assert.Equal("package content", File.ReadAllText(path));
            if (success)
            {
                LocalApp app = Assert.Single(LocalApps.Store.Read());
                Assert.Equal(LocalAppKind.Arch, app.Kind);
                Assert.Equal("Arch package", app.Type);
                Assert.True(app.CanReinstall);
            }
            else Assert.Empty(LocalApps.Store.Read());

            Repo repo = new() { Url = "", Name = "owner/arch", AutoExtract = true, Tag = "v2" };
            repo.ReplaceAssets(["app" + extension], ["https://example.invalid/app" + extension]);
            repo.DownloadAssetIndex = 0;
            Assert.False(repo.IsDownloadOnly);
            bool applied = await UpdateManager.ApplyAssetAsync(new(repo, path, "v2"), _ => { }, _ => { }, false,
                _ => Task.FromResult(success));
            Assert.Equal(success, applied);
            Assert.Equal(success ? "v2" : "", repo.CurrentInstallTag);
            Assert.DoesNotContain(OperationHistory.Store.Query().Entries, entry => entry.Action == HistoryAction.Extract);
        }
        finally
        {
            OperationHistory.Store = previous;
            LocalApps.Store = previousApps;
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("package.deb", true, true, true)]
    [InlineData("package.DEB", true, false, false)]
    [InlineData("package.deb", false, true, false)]
    [InlineData("package.AppImage", true, false, true)]
    [InlineData("package.exe", true, false, true)]
    [InlineData("package.msi", false, false, true)]
    [InlineData("package.zip", true, true, false)]
    public void DebianInstallersRequireApt(string name, bool linux, bool apt, bool expected)
    {
        Assert.Equal(expected, UpdateManager.IsInstallerAsset(name, linux, apt));
    }

    [Fact]
    public void LocalInstallerPickerMatchesDebianInstallationSupport()
    {
        Assert.Equal(InstallationManager.CanInstallDebianPackages,
            LocalFileInstaller.SupportedExtensions.Contains(".deb"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAptDebianUpdatesSaveFilesWithoutCallingInstallers(bool batch)
    {
        if (!OperatingSystem.IsLinux() || InstallationManager.CanInstallDebianPackages) return;
        string root = Path.Combine(Path.GetTempPath(), "ghd-package-manager-" + Guid.NewGuid().ToString("N"));
        HistoryStore previous = OperationHistory.Store;
        Directory.CreateDirectory(root);
        try
        {
            OperationHistory.Store = new(Path.Combine(root, "history.json"));
            string destination = Path.Combine(root, "downloads");
            Directory.CreateDirectory(destination);
            Repo repo = new()
            {
                Url = "https://github.com/owner/repo", Name = "owner/repo", Tag = "v2",
                CurrentInstallTag = "v1", DownloadPath = destination
            };
            repo.ReplaceAssets(["release.deb"], ["https://example.invalid/release.deb"]);
            repo.DownloadAssetIndex = 0;
            Assert.True(repo.IsDownloadOnly);
            Assert.False(repo.CanUninstall);
            Assert.False(repo.NeedsDebianPackageName);
            bool installerCalled = false;
            Task Download(string url, string path, IProgress<double> progress) => File.WriteAllTextAsync(path, "package content");
            Task<bool> Install(RepositoryAsset asset)
            {
                installerCalled = true;
                return Task.FromResult(false);
            }
            bool success;
            if (batch)
                success = await UpdateManager.RunBatchAsync([repo], _ => { }, _ => { }, false, false,
                    downloadFile: Download, cachePath: root, installPackages: _ =>
                    {
                        installerCalled = true;
                        return Task.FromResult(false);
                    });
            else
                success = await UpdateManager.RunRepositoryAsync(repo, _ => { }, _ => { }, false,
                    downloadFile: Download, installAsset: Install, cachePath: root) == HistoryStatus.Succeeded;
            Assert.True(success);
            Assert.False(installerCalled);
            Assert.Equal("package content", await File.ReadAllTextAsync(Path.Combine(destination, "release.deb")));
            Assert.Equal("v2", repo.LastDownloadTag);
            Assert.Equal("v1", repo.CurrentInstallTag);
            Assert.True(repo.IsUpToDate);
            Assert.Contains(OperationHistory.Store.Query().Entries, entry => entry.Outcome == HistoryOutcome.Saved);
            Assert.DoesNotContain(OperationHistory.Store.Query().Entries, entry => entry.Action == HistoryAction.Install);
            Assert.Empty(Directory.GetDirectories(root, "archive-*"));
        }
        finally
        {
            OperationHistory.Store = previous;
            Directory.Delete(root, recursive: true);
        }
    }
}
