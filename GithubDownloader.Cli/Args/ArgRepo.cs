using GithubDownloader.Core;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Cli.Args;

public static class ArgRepo
{
    /// <param name="change">Changes settings of a repository and returns its new state.</param>
    internal static async Task<int> ExecuteAsync(string[] args, IReadOnlyList<Repo> repos, Func<Repo, UpdateRepoRequest, Task<Repo>> change,
        CliOutput result)
    {
        TextWriter output = result.Text;
        TextWriter error = result.Error;
        if (args.Length <= 1)
        {
            return CliArgs.MissingArgument("repo (repo id)", error);
        }

        if (!CliArgs.TryFindRepo(args[1], repos, error, out Repo? repo, out int exitCode)) return exitCode;
        int position = repos.ToList().IndexOf(repo);
        string repoId = args[1];
        void SetResult() => result.Set("repository", CliRepository.From(repo, position));

        if (args.Length <= 2)
        {
            output.WriteLine($"Name: {repo.Name}\n" +
                             $"ID: {repo.Id}\n" +
                             $"Platform: {repo.Provider}\n" +
                             $"Web Page: {repo.GitHubLink}\n" +
                             "Version: " + (!repo.HasUpdate
                                 ? repo.CurrentVersion
                                 : "\x1b[38;2;255;165;0m" + repo.CurrentVersion + " -> " + repo.Tag + "\x1b[0m") + "\n" +
                             $"Release Channel: {repo.ReleaseChannel}\n" +
                             (repo.HasRelease ? "" : $"{repo.ReleaseStatus}\n") +
                             (repo.IsOfferedVersionSkipped ? $"Offered Version: {repo.Tag} (skipped)\n" : "") +
                             (repo.SkippedTags.Count == 0 ? "" : $"Skipped Versions: {string.Join(", ", repo.SkippedTags)}\n") +
                             $"Release Date: {repo.ReleaseDate}\n" +
                             $"Download Path: {repo.DownloadPath}\n" +
                             $"Selected Asset: {repo.SelectedAssetName}\n" +
                             $"Asset Rule: {repo.AssetRule}\n" +
                             $"Asset Selection: {repo.AssetSelectionStatus}");
            SetResult();
            return CliArgs.Success;
        }

        switch (args[2])
        {
            case "set-asset":
            {
                if (args.Length <= 3)
                {
                    return CliArgs.MissingArgument($"repo {repoId} set-asset (asset id)", error);
                }

                if (!CliArgs.TryParseIndex(args[3], repo.AssetNames.Count, "asset id",
                        $"{AppInfo.CliName} list assets {repoId}", error, out int assetId))
                {
                    return CliArgs.Usage;
                }

                repo = await change(repo, new UpdateRepoRequest(DownloadAssetIndex: assetId, AssetRule: ""));
                SetResult();
                return CliArgs.Success;
            }

            case "set-asset-rule":
                if (args.Length <= 3)
                {
                    return CliArgs.MissingArgument($"repo {repoId} set-asset-rule \"*linux*x64*.AppImage\"", error);
                }

                repo = await change(repo, new UpdateRepoRequest(AssetRule: args[3]));
                SetResult();
                output.WriteLine(repo.AssetSelectionStatus);
                foreach (string match in repo.AssetRuleMatches) output.WriteLine($"  {match}");
                return CliArgs.Success;

            case "clear-asset-rule":
                repo = await change(repo, new UpdateRepoRequest(AssetRule: ""));
                SetResult();
                output.WriteLine(repo.AssetSelectionStatus);
                return CliArgs.Success;

            case "set-channel":
                if (args.Length != 4 || args[3] is not ("stable" or "prerelease"))
                {
                    return CliArgs.MissingArgument($"repo {repoId} set-channel stable|prerelease", error);
                }

                repo = await change(repo, new UpdateRepoRequest(IncludePrereleases: args[3] == "prerelease"));
                SetResult();
                output.WriteLine($"Channel: {repo.ReleaseChannel}. Run check to refresh releases; use update to install.");
                return CliArgs.Success;

            case "set-version":
            {
                if (args.Length <= 3)
                {
                    return CliArgs.MissingArgument($"repo {repoId} set-version (version)", error);
                }

                string version = args[3];
                if (!repo.Tags.Contains(version))
                {
                    error.WriteLine($"Version '{version}' not found. Run {AppInfo.CliName} check {repoId} to refresh, " +
                                    $"then {AppInfo.CliName} list versions {repoId} to see available versions.");
                    return CliArgs.Usage;
                }

                repo = await change(repo, new UpdateRepoRequest(TargetTag: version));
                SetResult();
                return CliArgs.Success;
            }

            case "skip":
            {
                if (args.Length > 4) return CliArgs.MissingArgument($"repo {repoId} skip [version]", error);
                string version = args.Length == 4 ? args[3] : repo.Tag;
                if (version.Length == 0 || !repo.Tags.Contains(version) && version != repo.Tag || version == "latest")
                {
                    error.WriteLine(version.Length == 0 ? $"{repo.Name} offers no version that could be skipped."
                        : $"Version '{version}' not found. Run {AppInfo.CliName} list versions {repoId} to see available versions.");
                    return CliArgs.Usage;
                }

                repo = await change(repo, new UpdateRepoRequest(SkipTag: version));
                SetResult();
                output.WriteLine($"{version} is skipped. Skipped versions: {string.Join(", ", repo.SkippedTags)}"
                    + (version == repo.CurrentVersion ? "\nIt is installed, so it stays until there is a newer version." : ""));
                return CliArgs.Success;
            }

            case "unskip":
            {
                if (args.Length != 4) return CliArgs.MissingArgument($"repo {repoId} unskip (version)", error);
                if (!repo.SkippedTags.Contains(args[3]))
                {
                    error.WriteLine($"Version '{args[3]}' is not skipped. Skipped versions: {(repo.SkippedTags.Count == 0 ? "none" : string.Join(", ", repo.SkippedTags))}");
                    return CliArgs.Usage;
                }

                repo = await change(repo, new UpdateRepoRequest(UnskipTag: args[3]));
                SetResult();
                output.WriteLine($"{args[3]} is offered again if it is the newest version.");
                return CliArgs.Success;
            }

            case "set-downloadpath":
            {
                if (args.Length <= 3)
                {
                    return CliArgs.MissingArgument($"repo {repoId} set-downloadpath (path)", error);
                }

                // Store an absolute path: a relative one would resolve against wherever ghd runs next.
                if (!CliArgs.TryGetFullPath(args[3], error, out string downloadPath)) return CliArgs.Usage;
                if (!Directory.Exists(downloadPath))
                {
                    error.WriteLine($"Download path {downloadPath} does not exist");
                    return CliArgs.Failure;
                }

                repo = await change(repo, new UpdateRepoRequest(DownloadPath: downloadPath));
                SetResult();
                return CliArgs.Success;
            }

            default:
                return CliArgs.UnknownCommand($"repo {repoId} {args[2]}", error);
        }
    }
}
