using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
using GithubDownloader.Core.Providers;
using GithubDownloader.Daemon.Services;
using LoggerLib;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/settings")]
[Produces("application/json")]
public sealed class SettingsController(SharedSettingsService settings, RepositoryService repositories, DaemonState state) : ControllerBase
{
    [HttpGet]
    public SharedSettingsResponse Get() => settings.ToResponse();

    [HttpPatch]
    public SharedSettingsResponse Update(UpdateSharedSettingsRequest request) => settings.Update(request);

    [HttpGet("pat")]
    public PatStatusResponse GetPatStatus()
    {
        // Looking all of them up also notices if the keyring was unlocked.
        IReadOnlyList<ProviderInstance> servers = AccessToken.Servers;
        foreach (ProviderInstance server in servers) _ = AccessToken.Lookup(server);
        bool exists = !string.IsNullOrEmpty(AccessToken.Lookup(ProviderInstance.GitHub));
        return new PatStatusResponse(exists, BackgroundKeyringAccessTokenStore.IsLocked,
            servers.Select(server => new TokenServerResponse(server.Kind, server.BaseUrl)).ToList());
    }

    [HttpPost("pat")]
    public async Task<IActionResult> SetPat(SetPatRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Pat)) throw new ArgumentException("The personal access token cannot be empty.");
        // Otherwise the token would be saved for GitHub and sent there.
        if (string.IsNullOrWhiteSpace(request.Server) && request.Provider is not null and not ProviderKind.GitHub)
            throw new ArgumentException($"Enter the address of the {request.Provider} server, such as https://gitlab.com.");
        ProviderInstance server = string.IsNullOrWhiteSpace(request.Server) ? ProviderInstance.GitHub
            : await UpdateManager.FindServerAsync(request.Server, request.Provider);
        return ChangePat(() => AccessToken.Save(server, request.Pat.Trim()), "saved");
    }

    [HttpDelete("pat")]
    public IActionResult RemovePat(string? server = null)
    {
        if (string.IsNullOrWhiteSpace(server)) return ChangePat(() => AccessToken.Remove(ProviderInstance.GitHub), "removed");
        ProviderInstance saved = ProviderInstance.TryNormalize(server, out string address)
            && AccessToken.Servers.Prepend(ProviderInstance.GitHub).FirstOrDefault(known => known.BaseUrl == address) is ProviderInstance found
            ? found : throw new KeyNotFoundException($"No access token is saved for {server}.");
        return ChangePat(() => AccessToken.Remove(saved), "removed");
    }

    private IActionResult ChangePat(Action change, string done)
    {
        try
        {
            change();
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or ArgumentException))
        {
            // The keyring library throws plain exceptions; their text can be shown but never holds the token.
            _ = Logger.LogE($"Personal access token could not be {done} ({exception.GetType().Name})");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse($"The token could not be {done}", "Unlock or set up the system keyring and try again."));
        }
        _ = Logger.LogI($"Personal access token {done}");
        return NoContent();
    }

    /// <summary>What is sent to Crashdesk (off, crashes or crashesAndLogs; null if not chosen yet) and where.</summary>
    [HttpGet("crash-reports")]
    public CrashReportsResponse GetCrashReports()
    {
        DiagnosticsSettings diagnostics = DiagnosticsSettings.Load();
        return new CrashReportsResponse(CrashReporting.LevelName(diagnostics.Level), diagnostics.CustomServer, diagnostics.Server,
            DiagnosticsSettings.DefaultServer, CrashReporting.ConsentQuestion, CrashReporting.ConsentDetails,
            CrashReporting.PrivacyNotice, CrashReporting.SavedInstallId);
    }

    [HttpPut("crash-reports")]
    public IActionResult SetCrashReports(SetCrashReportsRequest request)
    {
        DiagnosticsLevel level = request.Level switch
        {
            "off" => DiagnosticsLevel.Off,
            "crashes" => DiagnosticsLevel.Crashes,
            "crashesAndLogs" => DiagnosticsLevel.CrashesAndLogs,
            _ => throw new ArgumentException("Choose off, crashes or crashesAndLogs.")
        };
        CrashReporting.Save(level, request.CustomServer);
        state.NotifyChanged();
        return NoContent();
    }

    [HttpPost("clear-data")]
    public ClearDataResponse ClearData()
    {
        repositories.Clear();
        _ = Logger.LogI("Application data cleared");
        return new ClearDataResponse(true, "All data cleared successfully");
    }
}
