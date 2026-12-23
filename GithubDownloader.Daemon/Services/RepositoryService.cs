using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.LocalApplications;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Repositories;
using LoggerLib;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Daemon.Services;

/// <summary>Reads and changes the repository list. Repositories are named by their address, never by their position.</summary>
public sealed class RepositoryService(SharedSettingsService settings, JobQueue queue)
{
    public Repo? Find(string url)
    {
        lock (UpdateManager.RepositoriesLock) return UpdateManager.Repos.FirstOrDefault(repo => repo.Url == url);
    }

    /// <summary>Those of the given repositories that are still tracked, in list order; null or empty means all.</summary>
    public Repo[] Select(IReadOnlyCollection<string>? urls)
    {
        lock (UpdateManager.RepositoriesLock)
            return UpdateManager.Repos.Where(repo => urls is null || urls.Count == 0 || urls.Contains(repo.Url)).ToArray();
    }

    public RepoResponse? Get(string url)
    {
        lock (UpdateManager.RepositoriesLock) return Find(url) is Repo repo ? RepoContracts.ToResponse(repo) : null;
    }

    public Task<RepoResponse> AddAsync(string url) => AddAsync(() => UpdateManager.AddRepo(url), url);

    public Task<RepoResponse> AddAsync(string publisher, string name) =>
        AddAsync(() => UpdateManager.AddRepo(publisher, name), $"{publisher}/{name}");

    private async Task<RepoResponse> AddAsync(Func<Task<Repo?>> find, string requested)
    {
        Repo repo = await find() ?? throw new KeyNotFoundException($"{requested} was not found on GitHub.");
        ThrowIfTracked(repo);

        SharedSettingsResponse defaults = settings.ToResponse();
        repo.AssetRule = defaults.DefaultAssetRule;
        repo.DownloadPath = defaults.GlobalDownloadPath;
        await UpdateManager.SearchForUpdates(repo, _ => { });
        await UpdateManager.UpdateRepoDetails([repo]);

        lock (UpdateManager.RepositoriesLock)
        {
            // Another client may have added it while GitHub was asked.
            ThrowIfTracked(repo);
            UpdateManager.Repos.Add(repo);
            return RepoContracts.ToResponse(repo);
        }
    }

    private static void ThrowIfTracked(Repo added)
    {
        lock (UpdateManager.RepositoriesLock)
            if (UpdateManager.Repos.Any(repo => repo.Url == added.Url || repo.Name.Equals(added.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"{added.Name} is already tracked.");
    }

    /// <summary>Changes only the given values. Returns null if the repository is not tracked.</summary>
    public async Task<RepoResponse?> UpdateAsync(string url, UpdateRepoRequest request)
    {
        Repo? repo = Find(url);
        if (repo is null) return null;

        if (request.DesktopEntryArguments is string arguments)
        {
            if (!queue.IsIdle) throw new BusyException();
            await new LocalAppManager(new InstallationContext(Core.Enums.Platform.Terminal)).SetDesktopEntryArgumentsAsync(repo, arguments, _ => { });
        }

        lock (UpdateManager.RepositoriesLock)
        {
            if (request.DownloadAssetIndex is int index && (index < -1 || index >= repo.AssetNames.Count))
                throw new ArgumentException("Asset index is out of range.");

            if (request.DownloadPath is not null) repo.DownloadPath = request.DownloadPath;
            if (request.SaveFileAnyway is bool save) repo.SaveFileAnyway = save;
            if (request.AutoExtract is bool extract) repo.AutoExtract = extract;
            if (request.CreateArchiveLauncher is bool launcher) repo.CreateArchiveLauncher = launcher;
            if (request.NewFileName is not null) repo.NewFileName = request.NewFileName;
            if (request.ExcludedFromDownloadAll is bool excluded) repo.ExcludedFromDownloadAll = excluded;
            if (request.IncludePrereleases is bool prereleases) repo.IncludePrereleases = prereleases;
            if (request.TargetTag is not null) repo.TargetTag = request.TargetTag;
            if (request.DownloadAssetIndex is >= 0 && string.IsNullOrEmpty(request.AssetRule))
            {
                repo.AssetRule = "";
                repo.DownloadAssetIndex = request.DownloadAssetIndex.Value;
            }
            if (request.AssetRule is not null) repo.AssetRule = request.AssetRule;
            FileManager.SaveRepos();
            _ = Logger.LogI("Repository settings changed");
            return RepoContracts.ToResponse(repo);
        }
    }

    public bool Remove(string url)
    {
        lock (UpdateManager.RepositoriesLock)
        {
            if (Find(url) is not Repo repo) return false;
            _ = Logger.LogI("Removing repository from tracking");
            return UpdateManager.Repos.Remove(repo);
        }
    }

    /// <summary>Repositories the request does not name, such as one added a moment ago, stay behind the named ones.</summary>
    public void Reorder(IReadOnlyList<string> urls)
    {
        lock (UpdateManager.RepositoriesLock)
        {
            int target = 0;
            foreach (string url in urls.Distinct())
            {
                if (Find(url) is not Repo repo) continue;
                int current = UpdateManager.Repos.IndexOf(repo);
                if (current != target) UpdateManager.Repos.Move(current, target);
                target++;
            }
        }
    }

    public void Clear()
    {
        if (!queue.IsIdle) throw new BusyException();
        lock (UpdateManager.RepositoriesLock) UpdateManager.Repos.Clear();
    }
}
