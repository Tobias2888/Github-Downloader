using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core;

namespace GithubDownloader.Cli.Args;

internal static class ArgInstallLocal
{
    /// <param name="connect">Called once the arguments are known to be valid.</param>
    internal static async Task<int> ExecuteAsync(string[] args, TextWriter output, TextWriter error, Func<Task<DaemonClient>> connect)
    {
        if (args.Length != 2 && (args.Length != 4 || args[2] != "--extract-to"))
        {
            error.WriteLine("Usage: ghd install-local <file> [--extract-to <folder>]");
            return CliArgs.Usage;
        }

        // The daemon runs in another folder, so it needs full paths.
        string path = Path.GetFullPath(args[1]);
        if (!File.Exists(path))
        {
            error.WriteLine($"File {path} does not exist");
            return CliArgs.Failure;
        }
        if (!ArchiveExtractor.IsSupportedArchive(path) && !UpdateManager.IsInstallerAsset(path))
        {
            error.WriteLine("Choose a supported installer or archive for this operating system.");
            return CliArgs.Usage;
        }

        DaemonClient client = await connect();
        bool isPackage = InstallationManager.IsArchPackageFile(path) || Path.GetExtension(path).Equals(".deb", StringComparison.OrdinalIgnoreCase);
        string? password = isPackage ? await SudoPassword.AskIfNeededAsync(client) : null;
        JobResponse job = await JobRunner.RunAsync(client, new StartJobRequest(JobKinds.InstallLocal, Path: path,
            ExtractionDirectory: args.Length == 4 ? Path.GetFullPath(args[3]) : null, Password: password), output, error, "Installing local application");
        bool success = job.State == JobStates.Succeeded;
        output.WriteLine(success ? "Local file installed." : "Local file installation failed.");
        return success ? CliArgs.Success : CliArgs.Failure;
    }
}
