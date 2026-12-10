using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using LoggerLib;

namespace GithubDownloader.Cli.Args;

internal static class ArgCrashReports
{
    internal static int Execute(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1)
        {
            bool? consent = CrashReporting.LoadConsent();
            output.WriteLine(consent switch
            {
                true => "Anonymous crash reports are sent.",
                false => "Anonymous crash reports are not sent.",
                null => "Anonymous crash reports are not sent (not chosen yet)."
            });
            return CliArgs.Success;
        }

        if (args.Length != 2 || args[1] is not ("on" or "off"))
        {
            return CliArgs.MissingArgument("crash-reports on|off", error);
        }

        bool enabled = args[1] == "on";
        _ = Logger.LogI("CLI action: crash-reports");
        CrashReporting.SetConsent(enabled);
        output.WriteLine(enabled ? "Anonymous crash reports will be sent." : "Anonymous crash reports will not be sent.");
        return CliArgs.Success;
    }

    /// <summary>
    /// Asks once whether anonymous crash reports may be sent. Never asks when input or output is redirected,
    /// so scripts are not blocked; the question then stays open for the next interactive run.
    /// </summary>
    internal static void AskForConsentIfNeeded(bool redirected, TextReader input, TextWriter output)
    {
        if (redirected || CrashReporting.LoadConsent() is not null) return;

        output.WriteLine(CrashReporting.ConsentDetails.Replace("in the settings", $"with {AppInfo.CliName} crash-reports on|off"));
        output.Write($"{CrashReporting.ConsentQuestion} [y/N] ");
        string? answer = input.ReadLine();
        if (answer is null) return;

        bool enabled = answer.Trim().ToLowerInvariant() is "y" or "yes";
        try
        {
            CrashReporting.SetConsent(enabled);
            output.WriteLine(enabled ? "Thank you. Crash reports will be sent." : "Crash reports will not be sent.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogE($"Saving crash reporting consent failed ({exception.GetType().Name})");
        }
        output.WriteLine();
    }
}
