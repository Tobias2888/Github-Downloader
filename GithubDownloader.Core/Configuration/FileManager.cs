using System.Collections.ObjectModel;
using System.Text.Json;
using FileLib;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Operations;
using GithubDownloader.Core.Providers;
using GithubDownloader.Core.Repositories;
using LoggerLib;

namespace GithubDownloader.Core.Configuration;

public static class FileManager
{
    private static readonly string? DataDirectoryOverride = Environment.GetEnvironmentVariable("GITHUB_DOWNLOADER_DATA_DIR");
    // Not the folder of the user who runs sudo: root's files there would lock the user out. Clients that should use that
    // user's data start again as the user before they get here.
    public static readonly string AppdataPath = string.IsNullOrWhiteSpace(DataDirectoryOverride)
        ? Path.Join(DirectoryHelper.GetAppDataDirPath(excludeSudo: false), "github-downloader")
        : Path.GetFullPath(DataDirectoryOverride);
    /// <summary>True if the data folder was moved with GITHUB_DOWNLOADER_DATA_DIR.</summary>
    public static readonly bool HasCustomDataPath = !string.IsNullOrWhiteSpace(DataDirectoryOverride);
    public static readonly string ReposConfigFilePath = Path.Join(AppdataPath, "repos.json");
    public static readonly string CachePath = string.IsNullOrWhiteSpace(DataDirectoryOverride)
        ? Path.Join(DirectoryHelper.GetCacheDirPath(excludeSudo: false), "github-downloader")
        : Path.Join(AppdataPath, "cache");
    public static readonly string AppImagesPath = Path.Join(AppdataPath, "app-images");

    public static void SaveRepos()
    {
        _ = Logger.LogD("Repository configuration save started");
        try
        {
            // Also covers writing the file, so an older state never replaces a newer one.
            lock (UpdateManager.RepositoriesLock)
            {
                string jsonString = JsonSerializer.Serialize(UpdateManager.Repos, new JsonSerializerOptions
                {
                    WriteIndented = true
                });

                AtomicFile.WriteAllText(ReposConfigFilePath, jsonString);
            }
            _ = Logger.LogD("Repository configuration save completed");
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Repository configuration save failed ({exception.GetType().Name})");
            throw;
        }
    }

    /// <param name="clearCache">
    /// Clears the shared download cache. Pass false for read-only callers, which must not delete
    /// files another running instance may still be downloading.
    /// </param>
    public static async Task LoadRepos(bool refreshDetails = false, bool clearCache = true)
    {
        _ = Logger.LogI("Repository configuration load started");
        try
        {
            DirectoryHelper.CreateDir(AppdataPath);
            DirectoryHelper.CreateDir(CachePath);
            DirectoryHelper.CreateDir(AppImagesPath);

            if (clearCache)
            {
                ClearCache();
            }

            if (File.Exists(ReposConfigFilePath))
            {
                string jsonString = await File.ReadAllTextAsync(ReposConfigFilePath);
                ObservableCollection<Repo> repos = JsonSerializer.Deserialize<ObservableCollection<Repo>>(jsonString) ?? [];
                foreach (Repo repo in repos)
                    if (RepositoryAddress.TryParse(repo.Url, repo.Provider, out RepositoryAddress? address)) repo.Provider = address.Instance.Kind;
                bool changed = RepositoryIds.Ensure(repos, UpdateManager.Repos);
                UpdateManager.Repos = repos;
                // IDs must be the same after the next start.
                if (changed) SaveRepos();
            }

            UpdateManager.Repos ??= [];
            UpdateManager.WatchRepos();

            if (!refreshDetails)
            {
                _ = Logger.LogI("Repository configuration loaded");
                return;
            }

            await UpdateManager.UpdateRepoDetails(UpdateManager.Repos);
            SaveRepos();
            _ = Logger.LogI("Repository configuration loaded");
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Repository configuration load failed ({exception.GetType().Name})");
            throw;
        }
    }

    private static void ClearCache()
    {
        RunningOperations.ThrowIfAny();
        _ = Logger.LogD("Clearing cache");

        foreach (string file in Directory.GetFiles(CachePath))
        {
            File.Delete(file);
        }

        foreach (string dir in Directory.GetDirectories(CachePath))
        {
            Directory.Delete(dir, true);
        }
        _ = Logger.LogD("Cache cleared");
    }

    public static void ExportRepoConfig(string destFile)
    {
        _ = Logger.LogI("Configuration export started");
        try
        {
            if (!File.Exists(ReposConfigFilePath))
            {
                _ = Logger.LogW("Configuration export skipped: configuration does not exist");
                return;
            }

            File.Copy(ReposConfigFilePath, destFile, true);
            _ = Logger.LogI("Configuration export completed");
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Configuration export failed ({exception.GetType().Name})");
            throw;
        }
    }

    public static async Task ImportRepoConfig(string sourceFile, bool refreshDetails = false)
    {
        _ = Logger.LogI("Configuration import started");
        try
        {
            if (!File.Exists(sourceFile))
            {
                _ = Logger.LogW("Configuration import skipped: source does not exist");
                return;
            }

            RunningOperations.ThrowIfAny();
            // Checked first, so that a file that cannot be used does not replace the current configuration.
            _ = ConfigurationArchive.ParseRepositories(await File.ReadAllTextAsync(sourceFile));
            File.Copy(sourceFile, Path.Join(AppdataPath, "repos.json"), true);
            await LoadRepos(refreshDetails);

            foreach (Repo repo in UpdateManager.Repos)
            {
                repo.CurrentInstallTag = "";
                repo.LastDownloadTag = "";
                repo.InstalledDebianPackage = "";
                repo.InstalledArchPackage = "";
                repo.InstalledAppImageId = "";
                repo.ArchiveInstallation = null;
            }
            _ = Logger.LogI("Configuration import completed");
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Configuration import failed ({exception.GetType().Name})");
            throw;
        }
    }
}
