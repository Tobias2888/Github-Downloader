using GithubDownloader.Core.Repositories;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Installation.Launchers;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core.History;
using GithubDownloader.Core.Configuration;
using System.Diagnostics;
using System.Text.RegularExpressions;
using FileLib;
using LoggerLib;
using GithubDownloader.Core.Enums;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Core.Installation;

public sealed class InstallationManager
{
    internal const string DebianInstallerPath = "/usr/bin/apt-get";
    internal const string ArchInstallerPath = "/usr/bin/pacman";

    public static bool CanInstallDebianPackages => OperatingSystem.IsLinux() && File.Exists(DebianInstallerPath);

    public static bool CanInstallArchPackages => OperatingSystem.IsLinux() && File.Exists(ArchInstallerPath);

    public static bool IsArchPackageFile(string name) => name.EndsWith(".pkg.tar.zst", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".pacman", StringComparison.OrdinalIgnoreCase);

    private readonly string _appImagesDirectory;
    private readonly string _desktopDirectory;
    private readonly Func<ProcessStartInfo, Action<string>, Task<CommandResult>> _run;

    private readonly InstallationContext _context;

    public InstallationManager(InstallationContext context) : this(FileManager.AppImagesPath,
        Path.Combine(DirectoryHelper.GetUserDirPath(), ".local", "share", "applications"),
        (start, progress) => RunCommandAsync(start, progress, context.RootPassword), context) { }

    internal InstallationManager(string appImagesDirectory, string desktopDirectory,
        Func<ProcessStartInfo, Action<string>, Task<CommandResult>> run, InstallationContext? context = null)
    {
        _context = context ?? InstallationContext.Terminal;
        _appImagesDirectory = appImagesDirectory;
        _desktopDirectory = desktopDirectory;
        _run = run;
    }

    internal readonly record struct CommandResult(int ExitCode, string Output);

    public static bool IsValidDebianPackageName(string? name) => name is not null
        && Regex.IsMatch(name, @"\A[a-z0-9][a-z0-9+.-]+(?::[a-z0-9][a-z0-9-]*)?\z");

    public static bool IsValidArchPackageName(string? name) => name is not null
        && Regex.IsMatch(name, @"\A[a-z0-9@_+][a-z0-9@_+.-]*\z");

    public async Task<string> ReadArchPackageNameAsync(string path)
    {
        _ = Logger.LogI("Arch package metadata read started");
        ProcessStartInfo start = CreateStartInfo(ArchInstallerPath);
        foreach (string argument in new[] { "-Qp", "--quiet", "--", Path.GetFullPath(path) })
            start.ArgumentList.Add(argument);
        CommandResult result = await _run(start, _ => { });
        if (result.ExitCode != 0) throw new InvalidOperationException("Could not read the Arch package metadata.");
        string package = result.Output.Trim();
        if (!IsValidArchPackageName(package)) throw new InvalidOperationException("The Arch package name is invalid.");
        _ = Logger.LogI("Arch package metadata read completed");
        return package;
    }

    public static string GetAppImageId(Repo repo)
    {
        string id = RepositoryNames.ToFileName(repo.Name);
        ValidateAppImageId(id);
        return id;
    }

    private static void ValidateAppImageId(string id)
    {
        if (id is "." or ".." || !Regex.IsMatch(id, @"\A[A-Za-z0-9_.-]+\z"))
            throw new InvalidOperationException("The AppImage installation name is invalid.");
    }

    public async Task<string> ReadDebianPackageNameAsync(string debPath)
    {
        _ = Logger.LogI("Debian package metadata read started");
        try
        {
            ProcessStartInfo start = CreateStartInfo("/usr/bin/dpkg-deb");
            start.ArgumentList.Add("--field");
            start.ArgumentList.Add(Path.GetFullPath(debPath));
            start.ArgumentList.Add("Package");
            start.ArgumentList.Add("Architecture");
            CommandResult result = await _run(start, _ => { });
            if (result.ExitCode != 0) throw new InvalidOperationException("Could not read the Debian package metadata.");

            string package = string.Empty;
            string architecture = string.Empty;
            foreach (string line in result.Output.Split('\n', StringSplitOptions.TrimEntries))
            {
                if (line.StartsWith("Package: ", StringComparison.Ordinal)) package = line[9..].Trim();
                if (line.StartsWith("Architecture: ", StringComparison.Ordinal)) architecture = line[14..].Trim();
            }
            if (!Regex.IsMatch(architecture, @"\A[a-z0-9][a-z0-9-]*\z"))
                throw new InvalidOperationException("The Debian package architecture is invalid.");
            string name = architecture == "all" ? package : $"{package}:{architecture}";
            if (!IsValidDebianPackageName(name)) throw new InvalidOperationException("The Debian package name is invalid.");
            _ = Logger.LogI("Debian package metadata read completed");
            return name;
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Debian package metadata read failed ({exception.GetType().Name})");
            throw;
        }
    }

    internal async Task<bool> RemoveSupersededInstallationsAsync(Repo repo, InstallationKind newKind,
        Action<string> status, Action<string> progress)
    {
        bool removedAll = true;
        if (newKind != InstallationKind.Archive && repo.ArchiveInstallation is { IsInstalled: true } archive)
            removedAll &= await TryRemoveAsync("archive installation", progress,
                () => RemoveArchiveInstallationAsync(archive, repo, status, progress));
        if (newKind != InstallationKind.Debian && repo.InstalledDebianPackage.Length > 0)
            removedAll &= await TryRemoveAsync("Debian package", progress,
                () => RemoveDebianInstallationAsync(repo, repo.InstalledDebianPackage, status, progress));
        if (newKind != InstallationKind.Arch && repo.InstalledArchPackage.Length > 0)
            removedAll &= await TryRemoveAsync("Arch package", progress,
                () => RemoveArchInstallationAsync(repo, repo.InstalledArchPackage, status, progress));
        if (newKind != InstallationKind.AppImage && repo.InstalledAppImageId.Length > 0)
            removedAll &= await TryRemoveAsync("AppImage installation", progress,
                () => RemoveAppImageInstallationAsync(repo, repo.InstalledAppImageId, status, progress));
        return removedAll;
    }

    private static async Task<bool> TryRemoveAsync(string label, Action<string> progress, Func<Task<bool>> remove)
    {
        try
        {
            return await remove();
        }
        catch (Exception exception)
        {
            _ = Logger.LogW($"Previous {label} could not be removed ({exception.GetType().Name})");
            progress($"Previous {label} could not be removed. Remove it manually.");
            return false;
        }
    }

    private async Task<bool> RemoveArchiveInstallationAsync(LocalApp archive, Repo repo,
        Action<string> status, Action<string> progress)
    {
        _ = Logger.LogI("Removing archive installation");
        LocalAppManager archives = new(LocalApps.Store, this, new ArchiveAppLauncher(_desktopDirectory));
        return await archives.UninstallArchiveAsync(archive, status, progress,
            updated => repo.ArchiveInstallation = updated, removeEntireDirectory: false);
    }

    private async Task<bool> RemoveDebianInstallationAsync(Repo repo, string package,
        Action<string> status, Action<string> progress)
    {
        using HistoryScope history = OperationHistory.Store.Begin(HistoryAction.Uninstall, repo);
        try
        {
            if (!await RemoveDebianPackageAsync(repo, package, status, progress))
            {
                history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
                return false;
            }
            repo.InstalledDebianPackage = string.Empty;
            history.Complete(HistoryOutcome.Uninstalled);
            return true;
        }
        catch
        {
            history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
            throw;
        }
    }

    private async Task<bool> RemoveArchInstallationAsync(Repo repo, string package,
        Action<string> status, Action<string> progress)
    {
        using HistoryScope history = OperationHistory.Store.Begin(HistoryAction.Uninstall, repo);
        try
        {
            if (!await RemoveArchPackageAsync(repo, package, status, progress))
            {
                history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
                return false;
            }
            repo.InstalledArchPackage = string.Empty;
            history.Complete(HistoryOutcome.Uninstalled);
            return true;
        }
        catch
        {
            history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
            throw;
        }
    }

    private Task<bool> RemoveAppImageInstallationAsync(Repo repo, string id,
        Action<string> status, Action<string> progress)
    {
        using HistoryScope history = OperationHistory.Store.Begin(HistoryAction.Uninstall, repo);
        try
        {
            ValidateAppImageInstallation(id, repo.DesktopEntryArguments);
            RemoveAppImage(repo, id, status, progress);
            repo.InstalledAppImageId = string.Empty;
            history.Complete(HistoryOutcome.Uninstalled);
            return Task.FromResult(true);
        }
        catch
        {
            history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
            throw;
        }
    }

    public async Task<bool> UninstallAsync(Repo repo, Action<string> status, Action<string> progress,
        string? legacyDebianPackage = null, string? localFileName = null)
    {
        _ = Logger.LogI("Repository uninstall started");
        using HistoryScope history = OperationHistory.Store.Begin(HistoryAction.Uninstall, repo, localFileName: localFileName);
        try
        {
            if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Uninstall is supported on Linux.");
            if (!repo.CanUninstall) throw new InvalidOperationException("This repository has no supported installation to uninstall.");

            if (repo.ArchiveInstallation is { IsInstalled: true } archive)
            {
                if (await RemoveArchiveInstallationAsync(archive, repo, status, progress))
                {
                    repo.CurrentInstallTag = string.Empty;
                    repo.ExcludedFromDownloadAll = true;
                    history.Complete(HistoryOutcome.Uninstalled);
                    return true;
                }
                return false;
            }

            string package = repo.InstalledDebianPackage;
            if (repo.NeedsDebianPackageName) package = legacyDebianPackage?.Trim() ?? string.Empty;
            if ((repo.NeedsDebianPackageName || package.Length > 0) && !IsValidDebianPackageName(package))
                throw new InvalidOperationException("Enter the installed Debian package name.");

            string archPackage = repo.InstalledArchPackage;
            if (repo.NeedsArchPackageName) archPackage = legacyDebianPackage?.Trim() ?? string.Empty;
            if ((repo.NeedsArchPackageName || archPackage.Length > 0) && !IsValidArchPackageName(archPackage))
                throw new InvalidOperationException("Enter the installed Arch package name.");

            string appImageId = repo.InstalledAppImageId;
            if (appImageId.Length == 0 && repo.InstalledDebianPackage.Length == 0 && archPackage.Length == 0
                && Path.GetExtension(repo.SelectedAssetName).Equals(".appimage", StringComparison.OrdinalIgnoreCase))
                appImageId = GetAppImageId(repo);
            if (appImageId.Length > 0) ValidateAppImageInstallation(appImageId, repo.DesktopEntryArguments);

            status($"Uninstalling {repo.Name}...");
            if (package.Length > 0 && !await RemoveDebianPackageAsync(repo, package, status, progress))
            {
                history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
                return false;
            }

            if (archPackage.Length > 0 && !await RemoveArchPackageAsync(repo, archPackage, status, progress))
            {
                history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
                return false;
            }

            if (appImageId.Length > 0)
                RemoveAppImage(repo, appImageId, status, progress);

            repo.CurrentInstallTag = string.Empty;
            repo.ExcludedFromDownloadAll = true;
            status($"Uninstalled {repo.Name}");
            _ = Logger.LogI("Repository uninstall completed");
            history.Complete(HistoryOutcome.Uninstalled);
            return true;
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Repository uninstall failed ({exception.GetType().Name})");
            history.Finish(HistoryStatus.Failed, HistoryOutcome.UninstallFailed);
            throw;
        }
    }

    public static string GetUninstallDescription(Repo repo, string? legacyDebianPackage = null)
    {
        if (!repo.CanUninstall)
            return "This installation must be removed manually.";

        if (repo.ArchiveInstallation is { IsInstalled: true })
            return "Removes extracted app files and its application-menu entry. Changed files and unrelated files are kept.";

        List<string> actions = [];
        if (repo.InstalledDebianPackage.Length > 0 || repo.NeedsDebianPackageName)
        {
            string package = repo.NeedsDebianPackageName
                ? legacyDebianPackage?.Trim() ?? string.Empty : repo.InstalledDebianPackage;
            string target = package.Length > 0 ? $"'{package}'" : "named below";
            actions.Add($"Removes the Debian package {target}.");
        }

        if (repo.InstalledArchPackage.Length > 0 || repo.NeedsArchPackageName)
        {
            string package = repo.NeedsArchPackageName
                ? legacyDebianPackage?.Trim() ?? string.Empty : repo.InstalledArchPackage;
            string target = package.Length > 0 ? $"'{package}'" : "named below";
            actions.Add($"Removes the Arch package {target}.");
        }

        bool hasAppImage = repo.InstalledAppImageId.Length > 0
            || repo.InstalledDebianPackage.Length == 0 && repo.InstalledArchPackage.Length == 0
            && Path.GetExtension(repo.SelectedAssetName).Equals(".appimage", StringComparison.OrdinalIgnoreCase);
        if (hasAppImage)
            actions.Add("Removes the AppImage and its application-menu entry.");

        actions.Add("Your settings and saved downloads are kept.");
        return string.Join(" ", actions);
    }

    internal static ProcessStartInfo CreateArchRemovalStartInfo(string package, InstallationContext context)
    {
        if (!IsValidArchPackageName(package)) throw new ArgumentException("Invalid Arch package name.", nameof(package));
        ProcessStartInfo start = new PackageInstaller(context).CreatePackageInstallStartInfo(ArchInstallerPath);
        foreach (string argument in new[] { "-R", "--noconfirm", "--", package })
            start.ArgumentList.Add(argument);
        return start;
    }

    internal static ProcessStartInfo CreateDebianRemovalStartInfo(string package, InstallationContext context)
    {
        if (!IsValidDebianPackageName(package)) throw new ArgumentException("Invalid Debian package name.", nameof(package));
        bool desktop = context.Platform == Platform.Avalonia;
        ProcessStartInfo start = CreateStartInfo(desktop ? "/usr/bin/pkexec" : "/usr/bin/sudo");
        if (!desktop && !string.IsNullOrEmpty(context.RootPassword))
        {
            start.ArgumentList.Add("-S");
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add(string.Empty);
            start.RedirectStandardInput = true;
        }
        // dpkg removes this exact package and refuses to break dependency checks.
        // Unlike apt-get, it does not interpret package names as patterns or actions.
        start.ArgumentList.Add("/usr/bin/dpkg");
        start.ArgumentList.Add("--remove");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(package);
        return start;
    }

    private async Task<bool> RemoveDebianPackageAsync(Repo repo, string package,
        Action<string> status, Action<string> progress)
    {
        if (!IsValidDebianPackageName(package)) throw new InvalidOperationException("The Debian package name is invalid.");
        _ = Logger.LogI("Removing Debian package");
        status($"Uninstalling {repo.Name}...");
        progress("Removing Debian package");
        // Command output can contain user paths; do not put it in activity logs.
        CommandResult result = await _run(CreateDebianRemovalStartInfo(package, _context), _ => { });
        if (result.ExitCode != 0)
        {
            _ = Logger.LogE($"Debian package removal failed (exit code {result.ExitCode})");
            progress($"Uninstall failed (exit code {result.ExitCode}). Check authorization and package dependencies.");
            return false;
        }
        repo.InstalledDebianPackage = string.Empty;
        _ = Logger.LogI("Debian package removed");
        return true;
    }

    private async Task<bool> RemoveArchPackageAsync(Repo repo, string package,
        Action<string> status, Action<string> progress)
    {
        if (!IsValidArchPackageName(package)) throw new InvalidOperationException("The Arch package name is invalid.");
        _ = Logger.LogI("Removing Arch package");
        status($"Uninstalling {repo.Name}...");
        progress("Removing Arch package");
        CommandResult result = await _run(CreateArchRemovalStartInfo(package, _context), _ => { });
        if (result.ExitCode != 0)
        {
            _ = Logger.LogE($"Arch package removal failed (exit code {result.ExitCode})");
            progress($"Uninstall failed (exit code {result.ExitCode}). Check authorization and package dependencies.");
            return false;
        }
        repo.InstalledArchPackage = string.Empty;
        _ = Logger.LogI("Arch package removed");
        return true;
    }

    private void ValidateAppImageInstallation(string id, string arguments)
    {
        ValidateAppImageId(id);
        string directory = Path.Combine(_appImagesDirectory, id);
        if (new DirectoryInfo(directory).LinkTarget is not null)
            throw new InvalidOperationException("The AppImage directory is a symbolic link and cannot be uninstalled automatically.");
        string desktopFile = Path.Combine(_desktopDirectory, id + ".desktop");
        if (File.Exists(desktopFile))
        {
            string expected = "Exec=" + Path.Combine(directory, id + ".AppImage");
            string command = DesktopEntryCommand.Create(Path.Combine(directory, id + ".AppImage"), arguments);
            if (!File.ReadLines(desktopFile).Contains("Exec=" + command)
                && !(arguments.Length == 0 && File.ReadLines(desktopFile).Contains(expected)))
                throw new InvalidOperationException("The application-menu entry belongs to another application.");
        }
    }

    internal void SetAppImageArguments(Repo repo, string arguments)
    {
        string id = repo.InstalledAppImageId.Length > 0 ? repo.InstalledAppImageId : GetAppImageId(repo);
        string command = DesktopEntryCommand.Create(Path.Combine(_appImagesDirectory, id, id + ".AppImage"), arguments);
        ValidateAppImageInstallation(id, repo.DesktopEntryArguments);
        string entry = Path.Combine(_desktopDirectory, id + ".desktop");
        ArchiveExtractor.EnsureNoLinks(entry);
        string[] lines = File.ReadAllLines(entry);
        File.WriteAllLines(entry, lines.Select(line => line.StartsWith("Exec=", StringComparison.Ordinal) ? "Exec=" + command : line));
    }

    private void RemoveAppImage(Repo repo, string id, Action<string> status, Action<string> progress)
    {
        _ = Logger.LogI("Removing AppImage installation");
        status($"Uninstalling {repo.Name}...");
        progress("Removing the AppImage and its application-menu entry");
        string directory = Path.Combine(_appImagesDirectory, id);
        File.Delete(Path.Combine(_desktopDirectory, id + ".desktop"));
        if (Directory.Exists(directory))
        {
            File.Delete(Path.Combine(directory, id + ".AppImage"));
            File.Delete(Path.Combine(directory, "icon.png"));
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        repo.InstalledAppImageId = string.Empty;
        _ = Logger.LogI("AppImage installation removed");
    }

    private static ProcessStartInfo CreateStartInfo(string fileName) => new(fileName)
    {
        UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true
    };

    private static async Task<CommandResult> RunCommandAsync(ProcessStartInfo start, Action<string> progress, string? rootPassword)
    {
        // Only removals need administrator rights; the other commands just read package files.
        if (SystemUnits.Enabled && Path.GetFileName(start.FileName) is "pkexec" or "sudo") start = SystemUnits.Wrap(start, SystemUnits.NewName());
        using Process process = new() { StartInfo = start };
        process.Start();
        Task<string> output = ReadOutputAsync(process.StandardOutput, progress);
        Task<string> errors = ReadOutputAsync(process.StandardError, progress);
        if (start.RedirectStandardInput)
        {
            await process.StandardInput.WriteLineAsync(rootPassword);
            process.StandardInput.Close();
        }
        await process.WaitForExitAsync();
        string response = await output;
        await errors;
        return new(process.ExitCode, response);
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, Action<string> progress)
    {
        System.Text.StringBuilder output = new();
        while (await reader.ReadLineAsync() is string line)
        {
            output.AppendLine(line);
            progress(line);
        }
        return output.ToString();
    }
}
