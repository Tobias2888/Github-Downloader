using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Configuration;
using FileLib;
using GithubDownloader.Cli.Args;
using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Enums;
using LoggerLib;
using GithubDownloader.Core.Notifications;
using SecretsLib;

namespace GithubDownloader.Cli;

public static class Program
{
    private static async Task Main(string[] args)
    {
        Environment.ExitCode = await RunAsync(args);
    }

    private static async Task<int> RunAsync(string[] args)
    {
        // Help and version need no state; answering them early also keeps them from touching the shared cache.
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            ShowHelpPage();
            return CliArgs.Success;
        }

        if (args[0] is "-v" or "--version")
        {
            Console.WriteLine(AppInfo.Version);
            return CliArgs.Success;
        }

        // Reading history must not initialize repositories, contact GitHub, or clear a shared cache.
        if (args[0] == "history")
        {
            return ArgHistory.Execute(args, Console.Out, Console.Error);
        }
        // Hand off before loading CLI state.
        if (args[0] == "--gui")
        {
            if (args.Length != 1)
            {
                // Exit code 1 is the established contract for this entry point.
                Console.Error.WriteLine("Usage: ghd --gui");
                return CliArgs.Failure;
            }

            return DesktopLauncher.Launch();
        }

        Logger.LogDir = Path.Join(DirectoryHelper.GetAppDataDirPath(), "github-downloader", "logs");
        Logger.LogToTerminal = false;
        Logger.LogFirstChance = true;
        Logger.LogDebug = false;
        Logger.LogLevel = LogLevel.Info;
        AppInfo.ConfigureLogHeader("cli");
        await Logger.CreateFileAsync();
        CrashReporting.Initialize("cli");

        if (args[0] == "crash-reports")
        {
            return ArgCrashReports.Execute(args, Console.Out, Console.Error);
        }

        ArgCrashReports.AskForConsentIfNeeded(Console.IsInputRedirected || Console.IsOutputRedirected, Console.In, Console.Out);
        
        // Local installs need neither repository refresh nor shared-cache clearing.
        if (args[0] == "install-local")
        {
            return await ArgInstallLocal.ExecuteAsync(args, Console.Out, Console.Error);
        }

        if (!SecretsManager.Initialized)
        {
            SecretsManager.Initialize("hofinga.gh-downloader.secret");
        }
        

        // Only commands that download use the cache; the others must not delete files that a
        // running desktop or web instance may still be downloading.
        await FileManager.LoadRepos(clearCache: UsesDownloadCache(args[0]));

        switch (args[0])
        {
            case "list":
                _ = Logger.LogI("CLI action: list");
                return ArgList.Execute(args, Console.Out, Console.Error);

            case "add":
            {
                _ = Logger.LogI("CLI action: add");
                Repo? repo;
                switch (args.Length)
                {
                    case 2:
                        repo = await UpdateManager.AddRepo(args[1]);
                        break;

                    case 3:
                        repo = await UpdateManager.AddRepo(args[1], args[2]);
                        break;

                    default:
                        return CliArgs.MissingArgument("add (repo link) | add (publisher name) (repo name)", Console.Error);
                }

                if (repo == null)
                {
                    Console.Error.WriteLine("Failed to find repo");
                    return CliArgs.Failure;
                }

                Console.WriteLine("Added repo");

                await UpdateManager.SearchForUpdates(repo, Console.WriteLine);

                UpdateManager.Repos.Add(repo);
                FileManager.SaveRepos();
                return CliArgs.Success;
            }

            case "check":
            {
                _ = Logger.LogI("CLI action: check");
                if (args.Length > 2)
                {
                    return CliArgs.MissingArgument("check [repo id]", Console.Error);
                }

                List<Repo> checkedRepos;
                if (args.Length == 2)
                {
                    if (!CliArgs.TryParseRepoId(args[1], Console.Error, out int repoId))
                    {
                        return CliArgs.Usage;
                    }

                    checkedRepos = [UpdateManager.Repos[repoId]];
                    await UpdateManager.SearchForUpdates(checkedRepos[0], Console.WriteLine);
                }
                else
                {
                    checkedRepos = UpdateManager.Repos.ToList();
                    await UpdateManager.SearchForUpdates(UpdateManager.Repos, Console.WriteLine);
                }
                FileManager.SaveRepos();

                int count = checkedRepos.Count(repo => !repo.IsUpToDate);
                Console.WriteLine($"{count} updates available execute {AppInfo.CliName} list repos to view details");
                return CliArgs.Success;
            }

            case "update":
                _ = Logger.LogI("CLI action: update");
                return await UpdateAsync(args, reinstall: false);

            case "reinstall":
                _ = Logger.LogI("CLI action: reinstall");
                return await UpdateAsync(args, reinstall: true);

            case "repo":
                _ = Logger.LogI("CLI action: repo");
                return ArgRepo.Execute(args, Console.Out, Console.Error);

            case "remove":
            {
                _ = Logger.LogI("CLI action: remove");
                if (args.Length != 2)
                {
                    return CliArgs.MissingArgument("remove (repo id)", Console.Error);
                }

                if (!CliArgs.TryParseRepoId(args[1], Console.Error, out int repoId))
                {
                    return CliArgs.Usage;
                }
                
                UpdateManager.Repos.RemoveAt(repoId);
                FileManager.SaveRepos();
                return CliArgs.Success;
            }
            
            case "pat":
                if (args.Length <= 1)
                {
                    return CliArgs.MissingArgument("pat set [personal access token] | pat remove", Console.Error);
                }

                switch (args[1])
                {
                    case "set":
                    {
                        if (args.Length > 3)
                        {
                            return CliArgs.MissingArgument("pat set [personal access token]", Console.Error);
                        }

                        string? token = ArgPat.ReadToken(args, Console.IsInputRedirected, Console.In, ArgPat.ReadHidden);
                        if (token == null)
                        {
                            Console.Error.WriteLine("No personal access token entered; nothing was saved.");
                            return CliArgs.Usage;
                        }
                        
                        _ = Logger.LogI("Saving personal access token");
                        SecretsManager.StoreSecret("pat", token);
                        Console.WriteLine("Personal access token saved.");
                        return CliArgs.Success;
                    }
                    
                    case "remove":
                        _ = Logger.LogI("Removing personal access token");
                        SecretsManager.ClearSecret("pat");
                        return CliArgs.Success;

                    default:
                        return CliArgs.UnknownCommand($"pat {args[1]}", Console.Error);
                }
            
            default:
                return CliArgs.UnknownCommand(args[0], Console.Error);
        }
    }

    internal static bool UsesDownloadCache(string command) => command is "update" or "reinstall";

    private static async Task<int> UpdateAsync(string[] args, bool reinstall)
    {
        string command = reinstall ? "reinstall" : "update";
        if (args.Length != 2)
        {
            return CliArgs.MissingArgument($"{command} --all | {command} (repo id)", Console.Error);
        }

        bool success;
        if (args[1] == "--all")
        {
            await UpdateManager.SearchForUpdates(UpdateManager.Repos, Console.WriteLine);
            success = await KdeOperationNotification.RunAsync(reinstall ? "Reinstalling repositories" : "Updating repositories",
                (status, transfer, token) => UpdateManager.UpdateReposAsync(UpdateManager.Repos,
                    status, status, new InstallationContext(Platform.Terminal), reinstall, operationProgress: transfer, cancellationToken: token), Console.WriteLine);
        }
        else
        {
            if (!CliArgs.TryParseRepoId(args[1], Console.Error, out int repoId))
            {
                return CliArgs.Usage;
            }

            Repo repo = UpdateManager.Repos[repoId];
            await UpdateManager.SearchForUpdates(repo, Console.WriteLine);
            success = await KdeOperationNotification.RunAsync($"{(reinstall ? "Reinstalling" : "Updating")} {repo.Name}",
                (status, transfer, token) => UpdateManager.UpdateRepo(repo,
                    status, status, new InstallationContext(Platform.Terminal), reinstall, operationProgress: transfer, cancellationToken: token), Console.WriteLine);
        }

        FileManager.SaveRepos();
        if (!success)
        {
            Console.Error.WriteLine($"{(reinstall ? "Reinstall" : "Update")} failed. See the log for details.");
        }

        return success ? CliArgs.Success : CliArgs.Failure;
    }

    private static void ShowHelpPage()
    {
        Console.WriteLine($$"""

                           Command:
                            {{AppInfo.CliName}} [list of arguments]
                            
                           Arguments:
                            -h / --help - Show this menu
                            -v / --version - Show installed version
                            --gui - Open the desktop application
                            history [--repo name] [--from date] [--to date] [--status result] [--action action] [--include-skipped] [--json] - Read history
                            install-local <file> [--extract-to <folder>] - Install a local installer or extract an archive
                            history clear --yes - Clear completed history (keeps running entries)
                            
                            list repos - List all tracked repositories
                            list assets (repo id) - List all available assets of a specific repo
                            list versions (repo id) - List all available versions of a specific repo
                            repo (repo id) - Show repository-details about specific repository
                            repo (repo id) set-asset (asset id) - Select specific asset to download from repository by id
                            repo (repo id) set-asset-rule (pattern) - Save a case-sensitive glob (*, ?, and {x64,amd64} alternatives); quote the pattern
                            repo (repo id) clear-asset-rule - Return to the saved manual asset index
                            repo (repo id) set-channel stable|prerelease - Select the release channel
                            repo (repo id) set-version (version) - Select specific version to download from repository
                            repo (repo id) set-downloadpath (path) - Select specific download path
                            add (repo link) - Add a repository with github-link of repository
                            add (publisher name) (repo name) - Add a repository with publisher-name and repository-name
                            remove (repo id) - Remove repository by id
                            check - Check for available updates
                            check (repo id) - Check for available updates of specific repository
                            update --all - Update all repositories if updates available
                            update (repo id) - Update specific repository by id
                            reinstall --all - Reinstall all repositories
                            reinstall (repo id) - Reinstall specific repository by id
                            pat set - Set a personal access token to access private repositories and increase rate-limit;
                                      prompts without echo, or reads it from stdin (e.g. pass show github | {{AppInfo.CliName}} pat set)
                            pat remove - Remove personal access token
                            crash-reports off|crashes|logs - Send nothing, only crash reports, or crash reports and logs
                            crash-reports server (address)|default - Send to your own Crashdesk server (its crash report address), or the built-in one
                            crash-reports - Show what is sent and where

                           """);
    }
}
