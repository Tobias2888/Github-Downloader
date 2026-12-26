using GithubDownloader.Client;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Installation;
using GithubDownloader.Core.Installation.Archives;
using GithubDownloader.Core;

namespace GithubDownloader.Cli.Args;

internal static class ArgInstallLocal
{
    /// <param name="connect">Called once the arguments are known to be valid.</param>
    internal static async Task<int> ExecuteAsync(string[] args, CliOutput result, Func<Task<DaemonClient>> connect)
    {
        TextWriter output = result.Text;
        TextWriter error = result.Error;
        if (args.Length != 2 && (args.Length != 4 || args[2] != "--extract-to"))
        {
            error.WriteLine("Usage: ghd install-local <file> [--extract-to <folder>]");
            return CliArgs.Usage;
        }

        string? destination = null;
        if (!CliArgs.TryGetFullPath(args[1], error, out string path)
            || args.Length == 4 && !CliArgs.TryGetFullPath(args[3], error, out destination)) return CliArgs.Usage;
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

        result.Set("action", "installLocal");
        result.Set("file", path);
        DaemonClient client = await connect();
        bool isPackage = InstallationManager.IsArchPackageFile(path) || Path.GetExtension(path).Equals(".deb", StringComparison.OrdinalIgnoreCase);
        string? password = isPackage ? await SudoPassword.AskIfNeededAsync(client) : null;
        JobResponse job = await JobRunner.RunAsync(client, new StartJobRequest(JobKinds.InstallLocal, Path: path,
            ExtractionDirectory: destination, Password: password), output, error, "Installing local application");
        bool success = job.State == JobStates.Succeeded;
        output.WriteLine(success ? "Local file installed." : "Local file installation failed.");
        return success ? CliArgs.Success : CliArgs.Failure;
    }
}
