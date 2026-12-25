using GithubDownloader.Cli.Args;
using GithubDownloader.Client;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Repositories;
using LoggerLib;
using RepoResponse = GithubDownloader.Core.Contracts.RepoResponse;

namespace GithubDownloader.Cli;

public static class Program
{
    private const int KeptLogs = 20;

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

        if (!SudoRerun.Run(args)) return CliArgs.Failure;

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

        Logger.LogDir = Path.Join(FileManager.AppdataPath, "logs", "cli");
        Logger.LogToTerminal = false;
        Logger.LogFirstChance = true;
        Logger.LogDebug = false;
        Logger.LogLevel = LogLevel.Info;
        Logger.KeepLogs = KeptLogs;
        AppInfo.ConfigureLogHeader("cli");
        await Logger.CreateFileAsync();
        CrashReporting.Initialize("cli");

        using DaemonClient client = new("cli", DaemonClient.DefaultSocketPath);
        try
        {
            return await RunCommandAsync(args, client);
        }
        catch (DaemonUnavailableException exception)
        {
            _ = Logger.LogE($"The daemon is not available: {exception}");
            Console.Error.WriteLine(exception.Message);
            return CliArgs.Failure;
        }
        catch (DaemonRequestException exception)
        {
            _ = Logger.LogE($"Refused ({(int)exception.Status}): {exception.Message}");
            Console.Error.WriteLine(exception.Message);
            return CliArgs.Failure;
        }
    }

    private static async Task<int> RunCommandAsync(string[] args, DaemonClient client)
    {
        if (args[0] == "crash-reports")
        {
            int result = ArgCrashReports.Execute(args, Console.Out, Console.Error);
            if (args.Length > 1 && result == CliArgs.Success) await ShareCrashReportChoiceAsync(client);
            return result;
        }

        async Task<DaemonClient> ConnectAsync()
        {
            await DaemonLauncher.EnsureRunningAsync(client);
            return client;
        }

        // Must work while the daemon does not, and must not start it only to say whether it runs.
        if (args[0] == "daemon")
        {
            return await ArgDaemon.ExecuteAsync(args, client, ConnectAsync, Console.Out, Console.Error);
        }

        if (ArgCrashReports.AskForConsentIfNeeded(Console.IsInputRedirected || Console.IsOutputRedirected, Console.In, Console.Out))
            await ShareCrashReportChoiceAsync(client);

        switch (args[0])
        {
            case "install-local":
                _ = Logger.LogI("CLI action: install-local");
                return await ArgInstallLocal.ExecuteAsync(args, Console.Out, Console.Error, ConnectAsync);

            case "list":
                _ = Logger.LogI("CLI action: list");
                return ArgList.Execute(args, await GetReposAsync(await ConnectAsync()), Console.Out, Console.Error);

            case "add":
            {
                _ = Logger.LogI("CLI action: add");
                if (args.Length is not (2 or 3))
                {
                    return CliArgs.MissingArgument("add (repo link) | add (publisher name) (repo name)", Console.Error);
                }

                await ConnectAsync();
                RepoResponse added = args.Length == 2 ? await client.AddRepositoryAsync(args[1]) : await client.AddRepositoryAsync(args[1], args[2]);
                Console.WriteLine($"Added repo {added.Name}");
                if (added.ReleaseStatus.Length > 0) Console.WriteLine(added.ReleaseStatus);
                return CliArgs.Success;
            }

            case "check":
            {
                _ = Logger.LogI("CLI action: check");
                if (args.Length > 2)
                {
                    return CliArgs.MissingArgument("check [repo id]", Console.Error);
                }

                List<string>? urls = null;
                if (args.Length == 2)
                {
                    List<Repo> repos = await GetReposAsync(await ConnectAsync());
                    if (!CliArgs.TryParseRepoId(args[1], repos, Console.Error, out int repoId))
                    {
                        return CliArgs.Usage;
                    }

                    urls = [repos[repoId].Url];
                }

                JobResponse search = await JobRunner.RunAsync(await ConnectAsync(), new StartJobRequest(JobKinds.Search, urls), Console.Out, Console.Error);
                if (search.State == JobStates.Cancelled) return CliArgs.Failure;
                int count = (await GetReposAsync(client)).Count(repo => (urls is null || urls.Contains(repo.Url)) && !repo.IsUpToDate);
                Console.WriteLine($"{count} updates available execute {AppInfo.CliName} list repos to view details");
                return search.State == JobStates.Succeeded ? CliArgs.Success : CliArgs.Failure;
            }

            case "update":
                _ = Logger.LogI("CLI action: update");
                return await UpdateAsync(args, ConnectAsync, reinstall: false);

            case "reinstall":
                _ = Logger.LogI("CLI action: reinstall");
                return await UpdateAsync(args, ConnectAsync, reinstall: true);

            case "repo":
                _ = Logger.LogI("CLI action: repo");
                return await ArgRepo.ExecuteAsync(args, await GetReposAsync(await ConnectAsync()),
                    async (repo, request) => RepoContracts.ToRepo(await client.UpdateRepositoryAsync(repo.Url, request)), Console.Out, Console.Error);

            case "remove":
            {
                _ = Logger.LogI("CLI action: remove");
                if (args.Length != 2)
                {
                    return CliArgs.MissingArgument("remove (repo id)", Console.Error);
                }

                List<Repo> repos = await GetReposAsync(await ConnectAsync());
                if (!CliArgs.TryParseRepoId(args[1], repos, Console.Error, out int repoId))
                {
                    return CliArgs.Usage;
                }

                await client.RemoveRepositoryAsync(repos[repoId].Url);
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
                        await (await ConnectAsync()).SetTokenAsync(token);
                        Console.WriteLine("Personal access token saved.");
                        return CliArgs.Success;
                    }

                    case "remove":
                        _ = Logger.LogI("Removing personal access token");
                        await (await ConnectAsync()).RemoveTokenAsync();
                        return CliArgs.Success;

                    default:
                        return CliArgs.UnknownCommand($"pat {args[1]}", Console.Error);
                }

            default:
                return CliArgs.UnknownCommand(args[0], Console.Error);
        }
    }

    private static async Task<List<Repo>> GetReposAsync(DaemonClient client) =>
        (await client.GetRepositoriesAsync()).Select(RepoContracts.ToRepo).ToList();

    /// <summary>A running daemon applies the choice at once; otherwise it reads it when it starts.</summary>
    private static async Task ShareCrashReportChoiceAsync(DaemonClient client)
    {
        DiagnosticsSettings settings = DiagnosticsSettings.Load();
        string level = CrashReporting.LevelName(settings.Level) ?? "off";
        try { await client.SetCrashReportsAsync(new SetCrashReportsRequest(level, settings.CustomServer)); }
        catch (DaemonUnavailableException) { }
    }

    private static async Task<int> UpdateAsync(string[] args, Func<Task<DaemonClient>> connect, bool reinstall)
    {
        string command = reinstall ? "reinstall" : "update";
        if (args.Length != 2)
        {
            return CliArgs.MissingArgument($"{command} --all | {command} (repo id)", Console.Error);
        }

        DaemonClient client = await connect();
        List<string>? urls = null;
        string title = reinstall ? "Reinstalling repositories" : "Updating repositories";
        if (args[1] != "--all")
        {
            List<Repo> repos = await GetReposAsync(client);
            if (!CliArgs.TryParseRepoId(args[1], repos, Console.Error, out int repoId))
            {
                return CliArgs.Usage;
            }

            urls = [repos[repoId].Url];
            title = $"{(reinstall ? "Reinstalling" : "Updating")} {repos[repoId].Name}";
        }

        // Not one job: known releases can still be installed if a check fails.
        JobResponse check = await JobRunner.RunAsync(client, new StartJobRequest(JobKinds.Search, urls), Console.Out, Console.Error);
        if (check.State == JobStates.Cancelled) return CliArgs.Failure;

        bool asksForPassword = (await GetReposAsync(client)).Any(repo => (urls is null ? !repo.ExcludedFromDownloadAll : urls.Contains(repo.Url))
            && SudoPassword.InstallsPackage(repo, reinstall));
        string? password = asksForPassword ? await SudoPassword.AskIfNeededAsync(client) : null;
        JobResponse job = await JobRunner.RunAsync(client, new StartJobRequest(reinstall ? JobKinds.Reinstall : JobKinds.Update, urls,
            SkipExcluded: urls is null, Password: password), Console.Out, Console.Error, title);
        // After a failed check it is not known whether everything is up to date. Reinstalling did what was asked.
        if (job.State == JobStates.Succeeded) return reinstall || check.State == JobStates.Succeeded ? CliArgs.Success : CliArgs.Failure;

        if (job.State == JobStates.Failed)
            Console.Error.WriteLine($"{(reinstall ? "Reinstall" : "Update")} failed. For details run: {AppInfo.CliName} daemon logs --job {job.Id}");
        return CliArgs.Failure;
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
                            daemon status - Show whether the background service runs, its web address and its jobs
                            daemon web on|off - Turn the web UI on or off
                            daemon port (port) - Change the port of the web UI
                            daemon access local|network - Allow the web UI from this computer only, or from the network
                            daemon mode [user|server] - Show the mode, or run one service for the whole computer (needs sudo)
                            daemon logs [--follow] [--job id] [--level info|warning|error] [--lines count] - Show the service's log
                            daemon stop - Stop the background service

                           """);
    }
}
