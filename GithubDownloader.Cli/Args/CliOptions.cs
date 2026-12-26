using GithubDownloader.Core;
using GithubDownloader.Core.Providers;

namespace GithubDownloader.Cli.Args;

/// <summary>The options that can stand anywhere after a command.</summary>
/// <param name="Arguments">The command and what is left without them.</param>
internal sealed record CliOptions(string[] Arguments, bool Json = false, bool DryRun = false, bool AllowSkipped = false,
    ProviderKind? Provider = null, string? Server = null)
{
    private static readonly Dictionary<string, string[]> Supported = new()
    {
        ["list"] = ["--json"],
        ["repo"] = ["--json"],
        ["remove"] = ["--json"],
        ["check"] = ["--json"],
        ["install-local"] = ["--json"],
        ["add"] = ["--json", "--provider", "--server"],
        ["update"] = ["--json", "--dry-run", "--allow-skipped"],
        ["reinstall"] = ["--json", "--dry-run", "--allow-skipped"],
        ["pat"] = ["--server", "--provider"]
    };

    /// <summary>Returns null and writes an error if an option cannot be used. Other commands read their arguments themselves.</summary>
    internal static CliOptions? Parse(string[] args, TextWriter error)
    {
        if (args.Length == 0 || !Supported.TryGetValue(args[0], out string[]? supported)) return new CliOptions(args);
        CliOptions options = new(args);
        List<string> rest = [];
        for (int index = 0; index < args.Length; index++)
        {
            string option = args[index];
            if (option is not ("--json" or "--dry-run" or "--allow-skipped" or "--provider" or "--server"))
            {
                rest.Add(option);
                continue;
            }
            if (!supported.Contains(option))
            {
                error.WriteLine($"{option} cannot be used with '{args[0]}'. Run {AppInfo.CliName} --help for usage.");
                return null;
            }
            switch (option)
            {
                case "--json": options = options with { Json = true }; continue;
                case "--dry-run": options = options with { DryRun = true }; continue;
                case "--allow-skipped": options = options with { AllowSkipped = true }; continue;
            }
            string value = ++index < args.Length ? args[index] : "";
            if (option == "--server" && value.Length > 0) options = options with { Server = value };
            else if (option == "--provider" && Enum.GetNames<ProviderKind>().Contains(value, StringComparer.OrdinalIgnoreCase))
                options = options with { Provider = Enum.Parse<ProviderKind>(value, ignoreCase: true) };
            else
            {
                error.WriteLine(option == "--server" ? "--server needs the address of a server." : "--provider must be github, gitlab, gitea or forgejo.");
                return null;
            }
        }
        return options with { Arguments = rest.ToArray() };
    }
}
