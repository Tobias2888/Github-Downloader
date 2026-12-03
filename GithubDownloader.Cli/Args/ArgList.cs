using GithubDownloader.Core;
using GithubDownloader.Core.Models;

namespace GithubDownloader.Cli.Args;

public static class ArgList
{
    internal static int Execute(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length <= 1)
        {
            return CliArgs.MissingArgument("list repos|assets|versions", error);
        }

        switch (args[1])
        {
            case "repos":
                for (int i = 0; i < UpdateManager.Repos.Count; i++)
                {
                    output.WriteLine($"{i} - {UpdateManager.Repos[i]}");
                }

                return CliArgs.Success;

            case "assets":
            {
                if (args.Length <= 2)
                {
                    return CliArgs.MissingArgument("list assets (repo id)", error);
                }

                if (!CliArgs.TryParseRepoId(args[2], error, out int repoId))
                {
                    return CliArgs.Usage;
                }

                Repo repo = UpdateManager.Repos[repoId];
                for (int i = 0; i < repo.AssetNames.Count; i++)
                {
                    bool selected = i == repo.DownloadAssetIndex;
                    output.WriteLine((selected ? "\x1b[32m" : "") + i + " - " + repo.AssetNames[i] + (selected ? "\x1b[0m" : ""));
                }

                return CliArgs.Success;
            }

            case "versions":
            {
                if (args.Length <= 2)
                {
                    return CliArgs.MissingArgument("list versions (repo id)", error);
                }

                if (!CliArgs.TryParseRepoId(args[2], error, out int repoId))
                {
                    return CliArgs.Usage;
                }

                Repo repo = UpdateManager.Repos[repoId];
                for (int i = repo.Tags.Count - 1; i >= 0; i--)
                {
                    string curTag = repo.Tags[i];
                    bool selected = curTag == repo.TargetTag;
                    output.WriteLine((selected ? "\x1b[32m" : "") + curTag + (selected ? "\x1b[0m" : ""));
                }

                return CliArgs.Success;
            }

            default:
                return CliArgs.UnknownCommand($"list {args[1]}", error);
        }
    }
}
