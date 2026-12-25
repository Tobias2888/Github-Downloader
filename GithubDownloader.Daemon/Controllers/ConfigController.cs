using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Daemon.Hosting;
using GithubDownloader.Daemon.Services;
using LoggerLib;
using Microsoft.AspNetCore.Mvc;

namespace GithubDownloader.Daemon.Controllers;

[ApiController]
[Route("api/config")]
[Produces("application/json")]
public sealed class ConfigController(JobService jobs) : ControllerBase
{
    private const string DownloadName = "github-downloader-config.zip";
    private const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;

    [LocalOnly]
    [HttpPost("export")]
    public async Task<ConfigOperationResponse> Export(ExportConfigRequest request)
    {
        if (!Path.IsPathFullyQualified(request.DestinationPath)) throw new ArgumentException("Choose a file by its full path.");
        if (!Enum.TryParse(request.Installers, ignoreCase: true, out InstallerExportMode mode) || !Enum.IsDefined(mode))
            throw new ArgumentException("Choose none, newest or all installers.");
        await ExportAsync(request.DestinationPath, mode);
        return new ConfigOperationResponse(true, "Configuration exported.");
    }

    [LocalOnly]
    [HttpPost("import")]
    public async Task<ConfigOperationResponse> Import(ImportConfigRequest request)
    {
        await jobs.ImportAsync(request.SourcePath, HttpContext.Origin());
        return new ConfigOperationResponse(true, "Configuration imported.");
    }

    /// <summary>Export for the web UI, which gets the file itself instead of naming a place on the server.</summary>
    [HttpGet("download")]
    public async Task<IActionResult> Download()
    {
        string file = TemporaryFile(".zip");
        try
        {
            await ExportAsync(file, InstallerExportMode.None);
            // Deleted by the system when the response has been sent.
            return File(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.DeleteOnClose), "application/zip", DownloadName);
        }
        catch
        {
            System.IO.File.Delete(file);
            throw;
        }
    }

    /// <summary>Import for the web UI: the request body is the file.</summary>
    [HttpPost("upload")]
    [RequestSizeLimit(MaxUploadBytes)]
    public async Task<ConfigOperationResponse> Upload(string name)
    {
        string extension = ConfigurationArchive.IsTarGzip(name) ? ".tar.gz"
            : Path.GetExtension(name).ToLowerInvariant() is ".zip" or ".json" ? Path.GetExtension(name).ToLowerInvariant()
            : throw new ArgumentException("Choose a .zip, .tar.gz or .json file.");
        string file = TemporaryFile(extension);
        try
        {
            await using (FileStream stream = new(file, FileMode.CreateNew, FileAccess.Write)) await Request.Body.CopyToAsync(stream, HttpContext.RequestAborted);
            await jobs.ImportAsync(file, HttpContext.Origin());
            return new ConfigOperationResponse(true, "Configuration imported.");
        }
        finally { System.IO.File.Delete(file); }
    }

    private static async Task ExportAsync(string path, InstallerExportMode mode)
    {
        FileManager.SaveRepos();
        await Task.Run(() => ConfigurationArchive.Export(path, mode, FileManager.AppdataPath));
        _ = Logger.LogI("Configuration exported");
    }

    // In the data folder, because the system's temporary folder is open to other users.
    private static string TemporaryFile(string extension)
    {
        string directory = Path.Join(FileManager.AppdataPath, "transfer");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return Path.Join(directory, Guid.NewGuid().ToString("N") + extension);
    }
}
