using GithubDownloader.Core.Operations;
using GithubDownloader.Core.Installation.Launchers;
using GithubDownloader.Core.Configuration;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FileLib;
using GithubDownloader.Core.Enums;
using GithubDownloader.Core.Models;
using LoggerLib;

namespace GithubDownloader.Core.Installation;

using Asset = GithubDownloader.Core.Operations.RepositoryAsset;

/// <summary>Runs native installers using authorization captured at the start of an operation.</summary>
internal sealed class PackageInstaller(InstallationContext context)
{
    internal static bool IsInstallerAsset(string name) =>
        IsInstallerAsset(name, OperatingSystem.IsLinux(), InstallationManager.CanInstallDebianPackages, InstallationManager.CanInstallArchPackages);

    internal static bool IsInstallerAsset(string name, bool isLinux, bool canInstallDebianPackages, bool canInstallArchPackages = false)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        return isLinux && (extension == ".appimage" || extension == ".deb" && canInstallDebianPackages
                || InstallationManager.IsArchPackageFile(name) && canInstallArchPackages)
            || extension is ".exe" or ".msi";
    }

    private readonly InstallationContext _context = context;
    private readonly Platform _platform = context.Platform;
    private readonly string? _rootPassword = context.RootPassword;
    internal async Task<bool> InstallAssetAsync(Asset asset, Action<string> progressText)
    {
        if (InstallationManager.CanInstallArchPackages && InstallationManager.IsArchPackageFile(asset.TempAssetPath))
            return await InstallArchAssetAsync(asset, progressText);
        if (OperatingSystem.IsLinux() && asset.TempAssetPath.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
        {
            InstallationManager installations = new(_context);
            string package = await installations.ReadDebianPackageNameAsync(asset.TempAssetPath);
            if (!await InstallDebsAsync([asset.TempAssetPath], progressText, [new(asset.Repo.Id, asset.Tag, package, "")])) return false;
            asset.Repo.InstalledDebianPackage = package;
            return true;
        }
        if (OperatingSystem.IsLinux() && asset.TempAssetPath.EndsWith(".appimage", StringComparison.OrdinalIgnoreCase))
        {
            await HandleAppImagesAsync([asset]);
            asset.Repo.InstalledAppImageId = InstallationManager.GetAppImageId(asset.Repo);
            return true;
        }
        return await InstallExeAsync([asset.TempAssetPath], progressText);
    }

    private async Task HandleAppImagesAsync(List<Asset> assets)
    {
        foreach (Asset asset in assets)
        {
            _ = Logger.LogI("Installing AppImage");

            string appImageId = InstallationManager.GetAppImageId(asset.Repo);
            string assetPath = Path.Join(FileManager.AppImagesPath, appImageId);
            DirectoryHelper.CreateDir(assetPath);
            string destPath = Path.Join(assetPath, appImageId + ".AppImage");
            string iconPath = Path.Join(assetPath, "icon.png");
            File.Move(asset.TempAssetPath, destPath, overwrite: true);

            await RunAppImageCommandAsync(new ProcessStartInfo
            {
                FileName = "chmod", ArgumentList = { "+x", destPath },
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            }, "AppImage permission update");
            await ExtractAppImageIconAsync(destPath, iconPath);

            CreateStartMenuEntry(asset with { TempAssetPath = destPath },
                File.Exists(iconPath) ? iconPath : "application-x-executable");
            _ = Logger.LogI("AppImage installed");
        }
    }

    internal static async Task ExtractAppImageIconAsync(string appImagePath, string iconPath)
    {
        // Extraction merges into an existing squashfs-root, so every AppImage needs its own directory.
        string directory = Path.Combine(FileManager.CachePath, "appimage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await RunAppImageCommandAsync(new ProcessStartInfo
            {
                FileName = appImagePath, ArgumentList = { "--appimage-extract" },
                WorkingDirectory = directory,
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
            }, "AppImage resource extraction");

            string? icon = FindAppImageIcon(directory);
            if (icon is null) _ = Logger.LogW("AppImage does not contain a usable icon");
            else File.Copy(icon, iconPath, overwrite: true);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { _ = Logger.LogW("Temporary AppImage cleanup failed"); }
            catch (UnauthorizedAccessException) { _ = Logger.LogW("Temporary AppImage cleanup failed"); }
        }
    }

    private static string? FindAppImageIcon(string extractionDirectory)
    {
        // Some AppImages extract to another folder and only link squashfs-root to it.
        string? root = ResolveInside(extractionDirectory, extractionDirectory, "squashfs-root");
        if (root is null || !Directory.Exists(root)) return null;
        List<string> candidates = [".DirIcon"];
        foreach (string desktopFile in Directory.GetFiles(root, "*.desktop"))
        {
            string? path = ResolveFile(Path.GetFileName(desktopFile));
            if (path is null) continue;
            string? iconLine = File.ReadLines(path).FirstOrDefault(line => line.StartsWith("Icon=", StringComparison.Ordinal));
            if (iconLine is null) continue;
            string name = iconLine["Icon=".Length..].Trim();
            if (name.Length > 0) candidates.AddRange([name + ".png", name + ".svg", name]);
        }
        return candidates.Select(ResolveFile).FirstOrDefault(path => path is not null);

        string? ResolveFile(string relativePath) =>
            ResolveInside(extractionDirectory, root, relativePath) is string path && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Follows links one path part at a time, because a linked folder can lead outside just as a linked file can.
    /// Returns a path without links, or null if it leaves the boundary. The path need not exist.
    /// </summary>
    private static string? ResolveInside(string boundary, string start, string relativePath)
    {
        boundary = Path.GetFullPath(boundary);
        string current = Path.GetFullPath(start);
        Stack<string> remaining = [];
        // Bound the walk so that circular links cannot hang the installation.
        int linksLeft = 40;
        if (!Follow(relativePath)) return null;
        while (remaining.TryPop(out string? part))
        {
            if (part is "" or ".") continue;
            if (part == "..")
            {
                if (current == boundary) return null;
                current = Path.GetDirectoryName(current)!;
                continue;
            }
            string next = Path.Combine(current, part);
            string? target = new FileInfo(next).LinkTarget;
            if (target is null) current = next;
            else if (linksLeft-- == 0 || !Follow(target)) return null;
        }
        return current;

        bool Follow(string path)
        {
            if (Path.IsPathRooted(path)) return false;
            foreach (string part in path.Split('/').Reverse()) remaining.Push(part);
            return true;
        }
    }

    private static async Task RunAppImageCommandAsync(ProcessStartInfo start, string action)
    {
        _ = Logger.LogI($"{action} started");
        using Process process = new() { StartInfo = start };
        process.Start();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> errors = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        // Drain both streams without logging paths or file names printed by AppImage tools.
        await Task.WhenAll(output, errors);
        if (process.ExitCode != 0)
        {
            _ = Logger.LogE($"{action} failed (exit code {process.ExitCode})");
            throw new InvalidOperationException($"{action} failed (exit code {process.ExitCode}).");
        }
        _ = Logger.LogI($"{action} completed");
    }

    private void CreateStartMenuEntry(Asset asset, string iconPath)
    {
        string displayName = asset.LocalSourcePath is null ? asset.Repo.Name
            : Path.GetFileNameWithoutExtension(asset.LocalSourcePath);
        displayName = displayName.Replace('\r', ' ').Replace('\n', ' ').Replace("\\", "\\\\");
        string desktopFile = $"""
                             [Desktop Entry]
                             Name={displayName}
                             Comment={ArchiveAppLauncher.EscapeValue(asset.Repo.Description)}
                             GenericName={displayName}
                             Exec={DesktopEntryCommand.Create(asset.TempAssetPath, asset.Repo.DesktopEntryArguments)}
                             Icon={iconPath}
                             Type=Application
                             StartupNotify=false
                             Categories=Utility;
                             """;

        string desktopDirectoryPath = Path.Join(DirectoryHelper.GetUserDirPath(), ".local", "share", "applications");
        string desktopFilePath = Path.Join(desktopDirectoryPath, InstallationManager.GetAppImageId(asset.Repo) + ".desktop");
        DirectoryHelper.CreateDir(desktopDirectoryPath);
        FileHelper.Create(desktopFilePath);
        File.WriteAllText(desktopFilePath, desktopFile);
    }

    internal async Task<bool> InstallDebsAsync(List<string> debPaths, Action<string> progressText,
        IReadOnlyList<PendingPackage>? packagesToRecord = null)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return true;
        }

        string[] packages = debPaths.Where(path => Path.GetExtension(path).Equals(".deb", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath).ToArray();
        if (packages.Length == 0) return true;

        bool usePkexec = _platform == Platform.Avalonia;
        bool providePassword = !usePkexec && !string.IsNullOrEmpty(_rootPassword);

        _ = Logger.LogI($"Installing Debian packages (count {debPaths.Count})");
        progressText("Installing Debian packages...");

        ProcessStartInfo start = CreatePackageInstallStartInfo(InstallationManager.DebianInstallerPath);
        foreach (string argument in new[] { "install", "-y", "--allow-downgrades", "--reinstall", "--" })
            start.ArgumentList.Add(argument);
        foreach (string package in packages) start.ArgumentList.Add(package);
        int exitCode = await RunPackageInstallCommandAsync(start, progressText, packagesToRecord);

        if (exitCode == 0)
        {
            _ = Logger.LogI("Installation complete");
            return true;
        }

        string hint = providePassword && exitCode == 1
            ? " (the supplied root password may be incorrect)"
            : "";
        _ = Logger.LogE($"Installation failed with exit code {exitCode}");
        progressText($"Installation failed with exit code {exitCode}{hint}");
        return false;
    }

    internal ProcessStartInfo CreatePackageInstallStartInfo(string packageManager)
    {
        bool usePkexec = _platform == Platform.Avalonia;
        bool providePassword = !usePkexec && !string.IsNullOrEmpty(_rootPassword);
        ProcessStartInfo start = new()
        {
            FileName = "/usr/bin/" + (usePkexec ? "pkexec" : "sudo"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = providePassword,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (providePassword)
        {
            start.ArgumentList.Add("-S");
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add("");
        }
        start.ArgumentList.Add(packageManager);
        return start;
    }

    /// <summary>Installs packages of one package manager with one command, and so with one request for a password.</summary>
    /// <returns>Why packages were not installed; all others were.</returns>
    internal async Task<IReadOnlyDictionary<Repo, string>> InstallTogetherAsync(IReadOnlyList<Asset> assets, Action<string> progressText,
        InstallationManager? installations = null, Func<ProcessStartInfo, Action<string>, Task<int>>? run = null)
    {
        installations ??= new(_context);
        bool isArch = InstallationManager.IsArchPackageFile(assets[0].TempAssetPath);
        Dictionary<Repo, string> failures = [];
        List<(Asset Asset, string Package)> waiting = [];
        foreach (Asset asset in assets)
        {
            try
            {
                waiting.Add((asset, isArch ? await installations.ReadArchPackageNameAsync(asset.TempAssetPath)
                    : await installations.ReadDebianPackageNameAsync(asset.TempAssetPath)));
            }
            catch (Exception exception)
            {
                // A damaged file must not keep the others from being installed.
                _ = Logger.LogE($"Package could not be read ({exception.GetType().Name})");
                failures[asset.Repo] = "Installation failed: the downloaded file is not a valid package.";
            }
        }

        string reason = "";
        void Report(string message) => progressText(reason = message);
        while (waiting.Count > 0)
        {
            // Package managers refuse two files of the same package in one command.
            List<(Asset Asset, string Package)> together = waiting.DistinctBy(item => item.Package).ToList();
            waiting = waiting.Except(together).ToList();
            List<string> paths = together.Select(item => item.Asset.TempAssetPath).ToList();
            List<PendingPackage> record = together.Select(item => new PendingPackage(item.Asset.Repo.Id, item.Asset.Tag,
                isArch ? "" : item.Package, isArch ? item.Package : "")).ToList();
            bool installed = isArch ? await InstallArchPackagesAsync(paths, Report, run, record) : await InstallDebsAsync(paths, Report, record);
            foreach ((Asset asset, string package) in together)
            {
                if (!installed)
                    failures[asset.Repo] = together.Count == 1 ? reason
                        : $"{reason}. The packages were installed together, so one that fails stops all. Update them one by one to find it.";
                else if (isArch) asset.Repo.InstalledArchPackage = package;
                else asset.Repo.InstalledDebianPackage = package;
            }
        }
        return failures;
    }

    internal async Task<bool> InstallArchAssetAsync(Asset asset, Action<string> progressText,
        InstallationManager? installations = null, Func<ProcessStartInfo, Action<string>, Task<int>>? run = null)
    {
        installations ??= new(_context);
        string package = await installations.ReadArchPackageNameAsync(asset.TempAssetPath);
        if (!await InstallArchPackagesAsync([asset.TempAssetPath], progressText, run, [new(asset.Repo.Id, asset.Tag, "", package)])) return false;
        asset.Repo.InstalledArchPackage = package;
        return true;
    }

    internal async Task<bool> InstallArchPackagesAsync(IReadOnlyList<string> paths, Action<string> progressText,
        Func<ProcessStartInfo, Action<string>, Task<int>>? run = null, IReadOnlyList<PendingPackage>? packagesToRecord = null)
    {
        _ = Logger.LogI($"Installing Arch packages (count {paths.Count})");
        progressText(paths.Count == 1 ? "Installing Arch package..." : "Installing Arch packages...");
        ProcessStartInfo start = CreatePackageInstallStartInfo(InstallationManager.ArchInstallerPath);
        foreach (string argument in new[] { "-U", "--noconfirm", "--" }.Concat(paths.Select(Path.GetFullPath)))
            start.ArgumentList.Add(argument);
        int exitCode = run is null ? await RunPackageInstallCommandAsync(start, progressText, packagesToRecord) : await run(start, progressText);
        if (exitCode == 0)
        {
            _ = Logger.LogI("Installation complete");
            return true;
        }
        _ = Logger.LogE($"Installation failed with exit code {exitCode}");
        progressText($"Installation failed with exit code {exitCode}");
        return false;
    }

    /// <param name="packagesToRecord">What to record as installed if the daemon ends before the package manager does.</param>
    internal async Task<int> RunPackageInstallCommandAsync(ProcessStartInfo start, Action<string> progressText,
        IReadOnlyList<PendingPackage>? packagesToRecord = null)
    {
        if (!SystemUnits.Enabled) return await RunPackageCommandAsync(start, progressText);

        string unit = SystemUnits.NewName();
        if (packagesToRecord is not null) PendingInstallation.Save(unit, packagesToRecord);
        try
        {
            Task<int> command = RunPackageCommandAsync(SystemUnits.Wrap(start, unit), progressText);
            await SystemUnits.FollowOutputAsync(unit, command, line => ReportOutput(line, progressText, isStandardError: false));
            return await command;
        }
        finally
        {
            if (packagesToRecord is not null) PendingInstallation.Clear();
        }
    }

    private async Task<int> RunPackageCommandAsync(ProcessStartInfo start, Action<string> progressText)
    {
        using Process process = new() { StartInfo = start };
        process.Start();
        Task output = ForwardInstallationOutputAsync(process.StandardOutput, progressText, isStandardError: false);
        Task errors = ForwardInstallationOutputAsync(process.StandardError, progressText, isStandardError: true);
        if (start.RedirectStandardInput)
        {
            await process.StandardInput.WriteLineAsync(_rootPassword);
            process.StandardInput.Close();
        }
        await process.WaitForExitAsync();
        await Task.WhenAll(output, errors);
        if (process.ExitCode != 0)
            await Logger.LogE($"Package manager exited with code {process.ExitCode}");
        return process.ExitCode;
    }

    // stderr is also used for warnings and status messages; the exit code determines failure.
    internal static LogLevel ClassifyOutput(string line, bool isStandardError)
    {
        string message = line.TrimStart();
        foreach (string prefix in new[] { "error:", "fehler:", "fatal:", "E:" })
            if (message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return LogLevel.Error;
        foreach (string prefix in new[] { "warning:", "warnung:", "W:" })
            if (message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return LogLevel.Warning;
        return isStandardError ? LogLevel.Warning : LogLevel.Info;
    }

    private static async Task ForwardInstallationOutputAsync(StreamReader reader, Action<string> progressText, bool isStandardError)
    {
        while (await reader.ReadLineAsync() is string line)
        {
            ReportOutput(line, progressText, isStandardError);
        }
    }

    private static void ReportOutput(string line, Action<string> progressText, bool isStandardError)
    {
        LogLevel level = ClassifyOutput(line, isStandardError);
        string message = $"Package manager: {line}";
        if (level == LogLevel.Error) _ = Logger.LogE(message);
        else if (level == LogLevel.Warning) _ = Logger.LogW(message);
        else _ = Logger.LogI(message);
        progressText(line);
    }

    private async Task<bool> InstallExeAsync(List<string> exePaths, Action<string> progressText)
    {
        bool allOk = true;
        foreach (string exePath in exePaths)
        {
            _ = Logger.LogI("Starting executable installer");

            using Process process = new()
            {
                StartInfo = new()
                    {
                    FileName = exePath,
                    UseShellExecute = true // Important to open GUI installer
                }
            };

            process.Start();

            await process.WaitForExitAsync();

            if (process.ExitCode == 0)
            {
                _ = Logger.LogI("Installation complete");
            }
            else
            {
                _ = Logger.LogE($"Installation failed with exit code {process.ExitCode}");
                allOk = false;
            }
        }

        return allOk;
    }
}
