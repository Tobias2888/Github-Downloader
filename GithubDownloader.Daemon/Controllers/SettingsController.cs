using GithubDownloader.Core;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Diagnostics;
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

    [HttpGet("info")]
    public SettingsInfoResponse GetInfo() => new(AppInfo.Version, repositories.Select(null).Length);

    [HttpGet("pat")]
    public PatStatusResponse GetPatStatus()
    {
        bool exists = !string.IsNullOrEmpty(AccessToken.Lookup());
        return new PatStatusResponse(exists, BackgroundKeyringAccessTokenStore.IsLocked);
    }

    [HttpPost("pat")]
    public IActionResult SetPat(SetPatRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Pat)) throw new ArgumentException("The personal access token cannot be empty.");
        return ChangePat(() => AccessToken.Store.Store(request.Pat.Trim()), "saved");
    }

    [HttpDelete("pat")]
    public IActionResult RemovePat() => ChangePat(AccessToken.Store.Clear, "removed");

    private IActionResult ChangePat(Action change, string done)
    {
        try
        {
            change();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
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
            DiagnosticsSettings.DefaultServer, CrashReporting.ConsentQuestion, CrashReporting.ConsentDetails);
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
