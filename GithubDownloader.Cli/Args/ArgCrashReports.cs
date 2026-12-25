using GithubDownloader.Core;
using GithubDownloader.Core.Diagnostics;
using LoggerLib;

namespace GithubDownloader.Cli.Args;

internal static class ArgCrashReports
{
    internal const string Usage = "crash-reports off|crashes|logs, or crash-reports server <address>|default";

    internal static int Execute(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1)
        {
            output.WriteLine(Describe(DiagnosticsSettings.Load()));
            if (CrashReporting.SavedInstallId is string id) output.WriteLine($"Installation ID (logs carry it): {id}");
            output.WriteLine($"Privacy notice: {CrashReporting.PrivacyNotice}");
            return CliArgs.Success;
        }

        try
        {
            if (args.Length == 3 && args[1] == "server")
            {
                _ = Logger.LogI("CLI action: crash-reports server");
                DiagnosticsSettings current = DiagnosticsSettings.Load();
                CrashReporting.Save(current.Level ?? DiagnosticsLevel.Off, args[2] == "default" ? null : args[2]);
                output.WriteLine(Describe(DiagnosticsSettings.Load()));
                return CliArgs.Success;
            }

            DiagnosticsLevel? level = args.Length == 2 ? ParseLevel(args[1]) : null;
            if (level is null)
            {
                return CliArgs.MissingArgument(Usage, error);
            }

            _ = Logger.LogI("CLI action: crash-reports");
            CrashReporting.SetLevel(level.Value);
            output.WriteLine(Describe(DiagnosticsSettings.Load()));
            return CliArgs.Success;
        }
        catch (ArgumentException exception)
        {
            error.WriteLine(exception.Message);
            return CliArgs.Usage;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogE($"Saving crash reporting choice failed ({exception.GetType().Name})");
            error.WriteLine($"The choice could not be saved: {exception.Message}");
            return CliArgs.Failure;
        }
    }

    /// <summary>"on" is the choice of versions before Crashdesk, kept so scripts keep working.</summary>
    private static DiagnosticsLevel? ParseLevel(string value) => value switch
    {
        "off" => DiagnosticsLevel.Off,
        "crashes" or "on" => DiagnosticsLevel.Crashes,
        "logs" => DiagnosticsLevel.CrashesAndLogs,
        _ => null
    };

    internal static string Describe(DiagnosticsSettings settings)
    {
        string where = settings.CustomServer is null ? "the built-in Crashdesk server" : $"your Crashdesk server ({settings.CustomServer})";
        if (settings.Level is DiagnosticsLevel.Crashes or DiagnosticsLevel.CrashesAndLogs && settings.Server is null)
            return "Nothing is sent: set a server with crash-reports server <address>.";
        return settings.Level switch
        {
            DiagnosticsLevel.Crashes => $"Crash reports are sent to {where}.",
            DiagnosticsLevel.CrashesAndLogs => $"Crash reports and logs are sent to {where}.",
            DiagnosticsLevel.Off => "Nothing is sent.",
            _ => "Nothing is sent (not chosen yet)."
        };
    }

    /// <summary>
    /// Asks once what may be sent. Never asks when input or output is redirected, so scripts are not blocked;
    /// the question then stays open for the next interactive run.
    /// </summary>
    /// <returns>Whether a choice was saved.</returns>
    internal static bool AskForConsentIfNeeded(bool redirected, TextReader input, TextWriter output)
    {
        if (redirected || CrashReporting.LoadLevel() is not null) return false;

        output.WriteLine(CrashReporting.ConsentDetails.Replace("in the settings", $"with {AppInfo.CliName} crash-reports"));
        output.WriteLine($"Privacy notice: {CrashReporting.PrivacyNotice}");
        output.Write($"{CrashReporting.ConsentQuestion} [n]othing, [c]rash reports, crash reports and [l]ogs [N/c/l] ");
        string? answer = input.ReadLine();
        if (answer is null) return false;

        DiagnosticsLevel level = answer.Trim().ToLowerInvariant() switch
        {
            "c" or "crash" or "crashes" or "y" or "yes" => DiagnosticsLevel.Crashes,
            "l" or "logs" => DiagnosticsLevel.CrashesAndLogs,
            _ => DiagnosticsLevel.Off
        };
        try
        {
            CrashReporting.SetLevel(level);
            output.WriteLine(level == DiagnosticsLevel.Off ? "Nothing will be sent." : $"Thank you. {Describe(DiagnosticsSettings.Load())}");
            output.WriteLine();
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogE($"Saving crash reporting choice failed ({exception.GetType().Name})");
            return false;
        }
    }
}
