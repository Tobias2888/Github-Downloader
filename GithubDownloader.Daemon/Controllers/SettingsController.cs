using GithubDownloader.Core.Diagnostics;
using LoggerLib;
using Microsoft.AspNetCore.Mvc;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Services;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
public class SettingsController : ControllerBase
{
    private readonly IGithubDownloaderService _service;

    public SettingsController(IGithubDownloaderService service)
    {
        _service = service;
    }

    [HttpGet("info")]
    [ProducesResponseType(typeof(SettingsInfoResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<SettingsInfoResponse>> GetInfo()
    {
        SettingsInfoResponse info = await _service.GetSettingsInfoAsync();
        return Ok(info);
    }

    [HttpGet("pat")]
    [ProducesResponseType(typeof(PatStatusResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<PatStatusResponse>> GetPatStatus()
    {
        PatStatusResponse status = await _service.GetPatStatusAsync();
        return Ok(status);
    }

    [HttpPost("pat")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> SetPat([FromBody] SetPatRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Pat))
                return BadRequest(new ErrorResponse("Invalid request", "Personal access token cannot be empty"));

            await _service.StorePatAsync(request.Pat);
            return NoContent();
        }
        catch (Exception ex)
        {
            _ = Logger.LogE($"Failed to store personal access token ({ex.GetType().Name})");
            return BadRequest(new ErrorResponse("Failed to store personal access token", ex.Message));
        }
    }

    [HttpDelete("pat")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemovePat()
    {
        await _service.ClearPatAsync();
        return NoContent();
    }

    /// <summary>What is sent to Crashdesk (off, crashes or crashesAndLogs; null if not chosen yet) and where.</summary>
    [HttpGet("crash-reports")]
    [ProducesResponseType(typeof(CrashReportsResponse), StatusCodes.Status200OK)]
    public ActionResult<CrashReportsResponse> GetCrashReports()
    {
        DiagnosticsSettings settings = DiagnosticsSettings.Load();
        return Ok(new CrashReportsResponse(LevelName(settings.Level), settings.CustomServer, settings.Server,
            DiagnosticsSettings.DefaultServer, CrashReporting.ConsentQuestion, CrashReporting.ConsentDetails));
    }

    [HttpPut("crash-reports")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status500InternalServerError)]
    public IActionResult SetCrashReports([FromBody] SetCrashReportsRequest request)
    {
        DiagnosticsLevel? level = request.Level switch
        {
            "off" => DiagnosticsLevel.Off,
            "crashes" => DiagnosticsLevel.Crashes,
            "crashesAndLogs" => DiagnosticsLevel.CrashesAndLogs,
            _ => null
        };
        if (level is null)
        {
            return BadRequest(new ErrorResponse("Unknown choice", "Choose off, crashes or crashesAndLogs."));
        }

        try
        {
            CrashReporting.Save(level.Value, request.CustomServer);
            return NoContent();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ErrorResponse("Invalid server address", ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = Logger.LogE($"Failed to save crash reporting setting ({ex.GetType().Name})");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse("Failed to save crash report setting", ex.Message));
        }
    }

    private static string? LevelName(DiagnosticsLevel? level) => level switch
    {
        DiagnosticsLevel.Off => "off",
        DiagnosticsLevel.Crashes => "crashes",
        DiagnosticsLevel.CrashesAndLogs => "crashesAndLogs",
        _ => null
    };

    [HttpPost("clear-data")]
    [ProducesResponseType(typeof(ClearDataResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ClearDataResponse>> ClearData()
    {
        ClearDataResponse result = await _service.ClearAllDataAsync();
        return Ok(result);
    }
}