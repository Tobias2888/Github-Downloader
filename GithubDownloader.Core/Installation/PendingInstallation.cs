using System.Text.Json;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.History;
using GithubDownloader.Core.Models;
using GithubDownloader.Core.Operations;
using LoggerLib;

namespace GithubDownloader.Core.Installation;

/// <summary>One package of an installation that runs in its own system unit.</summary>
/// <param name="RepoId">The entry it belongs to; several can have the same repository.</param>
internal sealed record PendingPackage(string RepoId, string Tag, string DebianPackage, string ArchPackage);

/// <summary>
/// Remembers an installation while it runs, so that its result is recorded even if the daemon was stopped before the
/// package manager finished.
/// </summary>
public static class PendingInstallation
{
    private sealed record Record(string Unit, string BootId, string JobId, List<PendingPackage> Packages);

    private static string FilePath => Path.Join(FileManager.AppdataPath, "pending-install.json");

    public static bool Exists => File.Exists(FilePath);

    internal static void Save(string unit, IReadOnlyList<PendingPackage> packages) =>
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(new Record(unit, BootId(), JobScope.Id ?? "", packages.ToList())));

    internal static void Clear() => File.Delete(FilePath);

    private static string BootId()
    {
        const string path = "/proc/sys/kernel/random/boot_id";
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    /// <summary>Waits for the installation an earlier run left behind and records its result.</summary>
    /// <returns>Whether it succeeded, or null if that cannot be known, for example after a restart of the computer.</returns>
    public static async Task<bool?> RecoverAsync(Action<string> status, CancellationToken cancellation)
    {
        Record? record;
        try
        {
            record = JsonSerializer.Deserialize<Record>(await File.ReadAllTextAsync(FilePath, cancellation));
        }
        catch (JsonException)
        {
            record = null;
        }
        if (record?.Unit is null || record.Packages is null)
        {
            _ = Logger.LogW("The record of an interrupted installation could not be read");
            Clear();
            return null;
        }

        status("Waiting for an installation that was still running...");
        // Results are kept in a folder that is emptied when the computer starts.
        bool? succeeded = record.BootId == BootId() ? await SystemUnits.WaitForResultAsync(record.Unit, cancellation) : null;
        if (succeeded == true)
        {
            lock (UpdateManager.RepositoriesLock)
            {
                foreach (PendingPackage package in record.Packages)
                {
                    if (UpdateManager.Repos.FirstOrDefault(repo => repo.Id == package.RepoId) is not Repo repo) continue;
                    if (package.DebianPackage.Length > 0) repo.InstalledDebianPackage = package.DebianPackage;
                    if (package.ArchPackage.Length > 0) repo.InstalledArchPackage = package.ArchPackage;
                    repo.CurrentInstallTag = package.Tag;
                }
                FileManager.SaveRepos();
            }
        }
        if (succeeded is bool known && record.JobId.Length > 0) OperationHistory.Store.ResolveInterrupted(record.JobId, known);
        Clear();
        string result = succeeded switch { true => "succeeded", false => "failed", null => "has an unknown result" };
        _ = Logger.LogI($"The interrupted installation of job {record.JobId} {result}");
        status($"The installation {result}.");
        return succeeded;
    }
}
