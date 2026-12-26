using GithubDownloader.Core.Models;

namespace GithubDownloader.Cli.Args;

public static class ArgList
{
    internal static int Execute(string[] args, IReadOnlyList<Repo> repos, CliOutput output)
    {
        switch (args.Length > 1 ? args[1] : "")
        {
            case "repos" when args.Length == 2:
                for (int i = 0; i < repos.Count; i++) output.Text.WriteLine($"{i} - {repos[i]} (ID {repos[i].Id})");
                output.Set("repositories", repos.Select(CliRepository.From));
                return CliArgs.Success;

            case "assets" when args.Length == 3:
            {
                if (!CliArgs.TryFindRepo(args[2], repos, output.Error, out Repo? repo, out int exitCode)) return exitCode;
                CliAsset[] assets = repo.AssetNames.Select((name, index) => new CliAsset(index, name, index == repo.DownloadAssetIndex)).ToArray();
                foreach (CliAsset asset in assets) output.Text.WriteLine(Mark($"{asset.Index} - {asset.Name}", asset.Selected));
                output.Set("id", repo.Id);
                output.Set("assets", assets);
                return CliArgs.Success;
            }

            case "versions" when args.Length == 3:
            {
                if (!CliArgs.TryFindRepo(args[2], repos, output.Error, out Repo? repo, out int exitCode)) return exitCode;
                CliVersion[] versions = repo.Tags.Select(tag =>
                    new CliVersion(tag, tag == repo.TargetTag, tag == repo.CurrentVersion, repo.SkippedTags.Contains(tag))).ToArray();
                // The newest one stands last, where it is seen first in a terminal.
                foreach (CliVersion version in versions.Reverse())
                    output.Text.WriteLine(Mark(version.Version, version.Selected) + (version.Skipped ? " (skipped)" : ""));
                output.Set("id", repo.Id);
                output.Set("versions", versions);
                return CliArgs.Success;
            }

            case "assets" or "versions":
                return CliArgs.MissingArgument($"list {args[1]} (repo id)", output.Error);

            case "" or "repos":
                return CliArgs.MissingArgument("list repos|assets|versions", output.Error);

            default:
                return CliArgs.UnknownCommand($"list {args[1]}", output.Error);
        }
    }

    private static string Mark(string text, bool selected) => selected ? $"\x1b[32m{text}\x1b[0m" : text;
}
