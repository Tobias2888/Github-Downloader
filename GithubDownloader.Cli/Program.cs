using System.Net;
using GithubDownloader.Cli.Args;
using GithubDownloader.Client;
using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Providers;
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
        WindowsConsole.Prepare();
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

        if (args[0] == WindowsPath.Command) return WindowsPath.Execute(args, Console.Error);

        // A script that asked for JSON also gets it if its options are wrong.
        CliOutput rejected = new(Console.Out, Console.Error, args.Contains("--json"));
        if (CliOptions.Parse(args, rejected.Error) is not CliOptions options) return rejected.Finish(CliArgs.Usage);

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
        CliOutput output = new(Console.Out, Console.Error, options.Json);
        int exitCode;
        try
        {
            exitCode = await RunCommandAsync(options, client, output);
        }
        catch (DaemonUnavailableException exception)
        {
            _ = Logger.LogE($"The daemon is not available: {exception}");
            output.Error.WriteLine(exception.Message);
            exitCode = CliArgs.Failure;
        }
        catch (DaemonRequestException exception)
        {
            _ = Logger.LogE($"Refused ({(int)exception.Status}): {exception.Message}");
            output.Error.WriteLine(exception.Message);
            exitCode = exception.Status switch
            {
                HttpStatusCode.BadRequest => CliArgs.Usage,
                HttpStatusCode.NotFound => CliArgs.NotFound,
                HttpStatusCode.BadGateway => CliArgs.ProviderFailure,
                _ => CliArgs.Failure
            };
        }
        return output.Finish(exitCode);
    }

    private static async Task<int> RunCommandAsync(CliOptions options, DaemonClient client, CliOutput output)
    {
        string[] args = options.Arguments;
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

        if (ArgCrashReports.AskForConsentIfNeeded(options.Json || Console.IsInputRedirected || Console.IsOutputRedirected, Console.In, Console.Out))
            await ShareCrashReportChoiceAsync(client);

        switch (args[0])
        {
            case "install-local":
                _ = Logger.LogI("CLI action: install-local");
                return await ArgInstallLocal.ExecuteAsync(args, output, ConnectAsync);

            case "list":
                _ = Logger.LogI("CLI action: list");
                return ArgList.Execute(args, await GetReposAsync(await ConnectAsync()), output);

            case "add":
            {
                _ = Logger.LogI("CLI action: add");
                if (args.Length is not (2 or 3))
                {
                    return CliArgs.MissingArgument("add (repo link) [--provider github|gitlab|gitea|forgejo] | add (publisher name) (repo name) [--provider …] [--server (address)]", output.Error);
                }
                if (args.Length == 2 && options.Server is not null)
                {
                    output.Error.WriteLine("The link already contains the server. Use --server with a publisher name and repository name.");
                    return CliArgs.Usage;
                }

                await ConnectAsync();
                RepoResponse added = args.Length == 2 ? await client.AddRepositoryAsync(args[1], options.Provider)
                    : await client.AddRepositoryAsync(args[1], args[2], options.Provider, options.Server);
                output.Text.WriteLine($"Added repo {added.Name} (ID {added.Id})");
                if (added.ReleaseStatus.Length > 0) output.Text.WriteLine(added.ReleaseStatus);
                if (added.AssetNote.Length > 0) output.Text.WriteLine(added.AssetNote);
                List<Repo> repos = await GetReposAsync(client);
                output.Set("action", "add");
                output.Set("repository", CliRepository.From(RepoContracts.ToRepo(added), repos.FindIndex(repo => repo.Id == added.Id)));
                return CliArgs.Success;
            }

            case "check":
            {
                _ = Logger.LogI("CLI action: check");
                if (args.Length > 2)
                {
                    return CliArgs.MissingArgument("check [repo id]", output.Error);
                }

                List<string>? ids = null;
                if (args.Length == 2)
                {
                    if (!CliArgs.TryFindRepo(args[1], await GetReposAsync(await ConnectAsync()), output.Error, out Repo? repo, out int exitCode)) return exitCode;
                    ids = [repo.Id];
                }

                JobResponse search = await JobRunner.RunAsync(await ConnectAsync(), new StartJobRequest(JobKinds.Search, ids), output.Text, output.Error);
                List<Repo> repos = await GetReposAsync(client);
                output.Set("action", "check");
                output.Set("repositories", CliItemResult.From(search, repos));
                if (search.State == JobStates.Cancelled) return CliArgs.Failure;
                int count = repos.Count(repo => (ids is null || ids.Contains(repo.Id)) && repo.HasUpdate);
                output.Text.WriteLine($"{count} updates available execute {AppInfo.CliName} list repos to view details");
                return search.State == JobStates.Succeeded ? CliArgs.Success : CliArgs.ProviderFailure;
            }

            case "update":
                _ = Logger.LogI("CLI action: update");
                return await UpdateAsync(options, ConnectAsync, output, reinstall: false);

            case "reinstall":
                _ = Logger.LogI("CLI action: reinstall");
                return await UpdateAsync(options, ConnectAsync, output, reinstall: true);

            case "repo":
                _ = Logger.LogI("CLI action: repo");
                return await ArgRepo.ExecuteAsync(args, await GetReposAsync(await ConnectAsync()),
                    async (repo, request) => RepoContracts.ToRepo(await client.UpdateRepositoryAsync(repo.Id, request)), output);

            case "remove":
            {
                _ = Logger.LogI("CLI action: remove");
                if (args.Length != 2)
                {
                    return CliArgs.MissingArgument("remove (repo id)", output.Error);
                }

                List<Repo> repos = await GetReposAsync(await ConnectAsync());
                if (!CliArgs.TryFindRepo(args[1], repos, output.Error, out Repo? repo, out int exitCode)) return exitCode;
                await client.RemoveRepositoryAsync(repo.Id);
                output.Set("action", "remove");
                output.Set("repository", CliRepository.From(repo, repos.IndexOf(repo)));
                return CliArgs.Success;
            }

            case "pat":
                if (args.Length <= 1)
                {
                    return CliArgs.MissingArgument("pat list | pat set [personal access token] [--server address] | pat remove [--server address]", Console.Error);
                }

                switch (args[1])
                {
                    case "set":
                    {
                        if (args.Length > 3)
                        {
                            return CliArgs.MissingArgument("pat set [personal access token] [--server address] [--provider gitlab|gitea|forgejo]", Console.Error);
                        }

                        string? token = ArgPat.ReadToken(args, Console.IsInputRedirected, Console.In, ArgPat.ReadHidden);
                        if (token == null)
                        {
                            Console.Error.WriteLine("No personal access token entered; nothing was saved.");
                            return CliArgs.Usage;
                        }

                        _ = Logger.LogI("Saving personal access token");
                        await (await ConnectAsync()).SetTokenAsync(token, options.Server, options.Provider);
                        Console.WriteLine($"Personal access token saved for {options.Server ?? "GitHub"}.");
                        return CliArgs.Success;
                    }

                    case "remove":
                        if (args.Length != 2) return CliArgs.MissingArgument("pat remove [--server address]", Console.Error);
                        _ = Logger.LogI("Removing personal access token");
                        await (await ConnectAsync()).RemoveTokenAsync(options.Server);
                        return CliArgs.Success;

                    case "list":
                    {
                        if (args.Length != 2) return CliArgs.MissingArgument("pat list", Console.Error);
                        PatStatusResponse tokens = await (await ConnectAsync()).GetTokenStatusAsync();
                        if (tokens.HasPat) Console.WriteLine("GitHub");
                        foreach (TokenServerResponse server in tokens.Servers ?? []) Console.WriteLine($"{server.Address} ({server.Provider})");
                        if (tokens.Locked) Console.Error.WriteLine("The keyring is locked, so the access tokens are not used until it is unlocked.");
                        else if (!tokens.HasPat && tokens.Servers is not { Count: > 0 }) Console.Error.WriteLine("No access token is saved.");
                        return CliArgs.Success;
                    }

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

    private static async Task<int> UpdateAsync(CliOptions options, Func<Task<DaemonClient>> connect, CliOutput output, bool reinstall)
    {
        string command = reinstall ? "reinstall" : "update";
        string[] args = options.Arguments;
        bool all = args.Length == 2 && args[1] == "--all";
        if (args.Length != 2 || all && options.AllowSkipped)
        {
            return CliArgs.MissingArgument($"{command} --all [--dry-run] | {command} (repo id) [--dry-run] [--allow-skipped]", output.Error);
        }

        DaemonClient client = await connect();
        List<string>? ids = null;
        string title = reinstall ? "Reinstalling repositories" : "Updating repositories";
        if (!all)
        {
            if (!CliArgs.TryFindRepo(args[1], await GetReposAsync(client), output.Error, out Repo? repo, out int exitCode)) return exitCode;
            ids = [repo.Id];
            title = $"{(reinstall ? "Reinstalling" : "Updating")} {repo.Name}";
        }
        output.Set("action", command);
        output.Set("dryRun", options.DryRun);
        if (options.DryRun) return Describe(await client.PreviewUpdatesAsync(new PreviewUpdatesRequest(ids, reinstall, options.AllowSkipped)), all, reinstall, output);

        // Not one job: known releases can still be installed if a check fails.
        JobResponse check = await JobRunner.RunAsync(client, new StartJobRequest(JobKinds.Search, ids), output.Text, output.Error);
        List<Repo> repos = await GetReposAsync(client);
        output.Set("repositories", CliItemResult.From(check, repos));
        if (check.State == JobStates.Cancelled) return CliArgs.Failure;

        if (!all && repos.FirstOrDefault(repo => repo.Id == ids![0]) is { IsOfferedVersionSkipped: true } skipped)
        {
            if (!options.AllowSkipped)
            {
                output.Error.WriteLine($"{skipped.Tag} of {skipped.Name} is marked as skipped, so it was not installed. Add --allow-skipped to install it anyway.");
                return CliArgs.Failure;
            }
            output.Text.WriteLine($"Installing {skipped.Tag} of {skipped.Name}, although it is marked as skipped.");
        }

        bool asksForPassword = repos.Any(repo => (ids is null ? !repo.ExcludedFromDownloadAll : ids.Contains(repo.Id))
            && SudoPassword.InstallsPackage(repo, reinstall, options.AllowSkipped));
        string? password = asksForPassword ? await SudoPassword.AskIfNeededAsync(client) : null;
        JobResponse job = await JobRunner.RunAsync(client, new StartJobRequest(reinstall ? JobKinds.Reinstall : JobKinds.Update, ids,
            SkipExcluded: all, Password: password, AllowSkipped: options.AllowSkipped), output.Text, output.Error, title);
        output.Set("repositories", CliItemResult.From(job, await GetReposAsync(client), check));
        // After a failed check it is not known whether everything is up to date. Reinstalling did what was asked.
        if (job.State == JobStates.Succeeded) return reinstall || check.State == JobStates.Succeeded ? CliArgs.Success : CliArgs.ProviderFailure;

        if (job.State == JobStates.Failed)
            output.Error.WriteLine($"{(reinstall ? "Reinstall" : "Update")} failed. For details run: {AppInfo.CliName} daemon logs --job {job.Id}");
        return CliArgs.Failure;
    }

    /// <summary>Shows the result of a dry run. The exit code is the one the command would probably have.</summary>
    private static int Describe(List<UpdatePreview> previews, bool all, bool reinstall, CliOutput output)
    {
        output.Set("repositories", previews.Select(preview => new
        {
            id = preview.RepoId, preview.Name, preview.Status, preview.InstalledVersion, preview.OfferedVersion,
            preview.FileName, preview.Action, preview.Message, preview.CheckError
        }));
        output.Text.WriteLine("Dry run: nothing is downloaded, installed or changed.");
        foreach (UpdatePreview preview in previews)
        {
            string versions = preview.Action is null ? "" : $"{(preview.InstalledVersion.Length == 0 ? "not installed" : preview.InstalledVersion)} -> {preview.OfferedVersion}: ";
            output.Text.WriteLine($"{preview.Name} - {versions}{preview.Message}");
            if (preview.CheckError is not null) output.Error.WriteLine(preview.CheckError);
        }
        if (previews.Any(preview => preview.Status == "noFile" || !all && preview.Status == "skippedVersion"))
        {
            output.Error.WriteLine("At least one repository could not be updated.");
            return CliArgs.Failure;
        }
        return !reinstall && previews.Any(preview => preview.CheckError is not null) ? CliArgs.ProviderFailure : CliArgs.Success;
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
                            
                           A (repo id) is the permanent ID of a repository, such as r1f3a9c2e, or its position in the list.
                           Only the ID stays the same when repositories are sorted or removed. Both are shown by: {{AppInfo.CliName}} list repos

                            list repos - List all tracked repositories
                            list assets (repo id) - List all available assets of a specific repo
                            list versions (repo id) - List all available versions of a specific repo
                            repo (repo id) - Show repository-details about specific repository
                            repo (repo id) set-asset (asset id) - Select specific asset to download from repository by id
                            repo (repo id) set-asset-rule (pattern) - Save a case-sensitive glob (*, ?, and {x64,amd64} alternatives); quote the pattern
                            repo (repo id) clear-asset-rule - Return to the saved manual asset index
                            repo (repo id) set-channel stable|prerelease - Select the release channel
                            repo (repo id) set-version (version) - Select specific version to download from repository
                            repo (repo id) skip [version] - Do not offer the offered (or given) version any more; the next suitable one is offered instead
                            repo (repo id) unskip (version) - Offer a skipped version again
                            repo (repo id) set-downloadpath (path) - Select specific download path
                            add (repo link) [--provider github|gitlab|gitea|forgejo] - Add a repository from GitHub, GitLab, Gitea or Forgejo by its link;
                                      the platform is recognized from the address
                            add (publisher name) (repo name) [--provider …] [--server (address)] - Add a repository by its names: on GitHub,
                                      on the public server of another platform, or on your own server
                            remove (repo id) - Remove repository by id
                            check - Check for available updates
                            check (repo id) - Check for available updates of specific repository
                            update --all - Update all repositories if updates available
                            update (repo id) - Update specific repository by id
                            reinstall --all - Reinstall all repositories
                            reinstall (repo id) - Reinstall specific repository by id
                              --dry-run - Only show which version and file would be used and what would be done; reads releases, changes nothing
                              --allow-skipped - Install the offered version even if it is marked as skipped; only with a (repo id)
                            pat set - Set a personal access token to access private repositories and increase rate-limit;
                                      prompts without echo, or reads it from stdin (e.g. pass show github | {{AppInfo.CliName}} pat set)
                            pat set --server (address) [--provider gitlab|gitea|forgejo] - Set the token for another server; it is only sent there
                            pat list - Show for which servers a token is saved
                            pat remove [--server (address)] - Remove personal access token
                            crash-reports off|crashes|logs - Send nothing, only crash reports, or crash reports and logs
                            crash-reports server (address)|default - Send to your own Crashdesk server (its crash report address), or the built-in one
                            crash-reports - Show what is sent and where
                            daemon status - Show whether the background service runs, its web address and its jobs
                            daemon web on|off - Turn the web UI on or off (only with the Linux packages, like the next three)
                            daemon port (port) - Change the port of the web UI
                            daemon access local|network - Allow the web UI from this computer only, or from the network
                            daemon mode [user|server] - Show the mode, or run one service for the whole computer (needs sudo)
                            daemon logs [--follow] [--job id] [--level info|warning|error] [--lines count] - Show the service's log
                            daemon stop - Stop the background service

                           Scripts:
                            --json - Write one JSON object to standard output; messages and progress go to standard error.
                                      For list, repo, add, remove, check, update, reinstall and install-local; the format is described in docs/cli.md
                            {{AppInfo.CliName}} check --json | jq -r '.repositories[] | select(.updateAvailable) | .id'
                            {{AppInfo.CliName}} update r1f3a9c2e --dry-run

                           Exit codes:
                            0 - Success
                            1 - The action failed or was cancelled
                            2 - Invalid arguments
                            3 - There is no such repository
                            4 - A platform (such as GitHub) could not be reached or refused the request

                           """);
    }
}
