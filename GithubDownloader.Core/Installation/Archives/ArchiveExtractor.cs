using GithubDownloader.Core.Operations;
using GithubDownloader.Core.Installation;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using GithubDownloader.Core.Models;
using LoggerLib;

namespace GithubDownloader.Core.Installation.Archives;

public static class ArchiveExtractor
{
    private static readonly string[] Extensions =
    [
        ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2",
        ".xz", ".txz", ".zst", ".tzst", ".lz"
    ];

    public static IReadOnlyList<string> SupportedExtensions { get; } = Array.AsReadOnly(Extensions);

    public static bool IsSupportedArchive(string fileName) =>
        // Native packages must reach the installer even when Auto-extract is enabled.
        !(InstallationManager.CanInstallArchPackages && InstallationManager.IsArchPackageFile(fileName))
        && Extensions.Any(extension => fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    public static async Task ExtractAsync(string archivePath, string destination, Action<string>? progress = null,
        string? protectedFile = null, Action<string, bool>? fileWritten = null, Action<OperationProgress>? operationProgress = null)
    {
        _ = Logger.LogI("Archive extraction started");
        try
        {
            await Task.Run(() => Extract(archivePath, destination, progress, protectedFile, fileWritten, operationProgress));
            _ = Logger.LogI("Archive extraction completed");
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Archive extraction failed ({exception.GetType().Name})");
            throw;
        }
    }

    internal static async Task ExtractDownloadAsync(Repo repo, string archivePath, string tag, Action<string> progress,
        string? destination = null, string? protectedFile = null, Action<string, bool>? fileWritten = null, Action<OperationProgress>? operationProgress = null)
    {
        try
        {
            await ExtractAsync(archivePath, destination ?? repo.ExtractionDirectory, progress, protectedFile, fileWritten, operationProgress);
        }
        finally
        {
            File.Delete(archivePath);
        }
        repo.CurrentInstallTag = tag;
    }

    private static void Extract(string archivePath, string destination, Action<string>? progress, string? protectedFile,
        Action<string, bool>? fileWritten, Action<OperationProgress>? operationProgress)
    {
        destination = Path.GetFullPath(destination);
        EnsureNoLinks(destination);
        string parent = Path.GetDirectoryName(destination)
            ?? throw new IOException("Choose an extraction folder below the filesystem root.");
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, $".github-downloader-extract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);

        try
        {
            int lastPercent = -1;
            void ReportPercent(double value)
            {
                int percent = (int)Math.Clamp(value, 0, 100);
                if (percent <= lastPercent) return;
                lastPercent = percent;
                if (operationProgress is not null) operationProgress(new OperationProgress(OperationPhase.Extraction, percent));
                else progress?.Invoke($"Extracting: {percent}%");
            }
            ReportPercent(0);
            using FileStream source = File.OpenRead(archivePath);
            long totalUncompressed = 0;
            long completedBytes = 0;
            ReaderOptions readerOptions = new()
            {
                LeaveStreamOpen = true,
                Progress = new InlineExtractionProgress(report => ReportPercent(totalUncompressed > 0
                    ? 90.0 * (completedBytes + report.BytesTransferred) / totalUncompressed
                    : source.Length > 0 ? 90.0 * source.Position / source.Length : 0))
            };
            // 7z needs the seekable archive API; the reader API unwraps compressed TARs.
            using IArchive? archive = archivePath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
                ? ArchiveFactory.OpenArchive(source, readerOptions)
                : null;
            totalUncompressed = archive?.TotalUncompressedSize ?? 0;
            using IReader reader = archive?.ExtractAllEntries() ?? ReaderFactory.OpenReader(source, readerOptions);
            ExtractionOptions options = new()
            {
                Overwrite = true,
                PreserveFileTime = true
            };

            while (reader.MoveToNextEntry())
            {
                IEntry entry = reader.Entry;
                if (entry.IsEncrypted)
                    throw new IOException("Auto-extract does not support password-protected archives.");
                if (!string.IsNullOrEmpty(entry.LinkTarget))
                    throw new IOException($"Archive links are not supported: {entry.Key}");

                string key = string.IsNullOrEmpty(entry.Key)
                    ? Path.GetFileNameWithoutExtension(archivePath)
                    : entry.Key;
                string output = GetEntryPath(staging, key);
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(output);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                reader.WriteEntryToFile(output, options);
                if (totalUncompressed > 0) completedBytes += entry.Size;
                if (!OperatingSystem.IsWindows() && entry is SharpCompress.Common.Tar.TarEntry tarEntry)
                    File.SetUnixFileMode(output, (UnixFileMode)(tarEntry.Mode & 0x1FF));
            }
            ReportPercent(90);

            // Validate all destinations before merging. Keep unrelated files, such as user settings.
            string[] directories = Directory.GetDirectories(staging, "*", SearchOption.AllDirectories);
            string[] files = Directory.GetFiles(staging, "*", SearchOption.AllDirectories);
            foreach (string directory in directories)
            {
                string target = GetEntryPath(destination, Path.GetRelativePath(staging, directory));
                EnsureNoLinks(target);
                if (File.Exists(target)) throw new IOException($"A file blocks the extraction folder: {target}");
            }
            foreach (string file in files)
            {
                string target = GetEntryPath(destination, Path.GetRelativePath(staging, file));
                if (protectedFile is not null && target.Equals(Path.GetFullPath(protectedFile),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    throw new IOException("Archive extraction would overwrite the original local file.");
                EnsureNoLinks(target);
                if (Directory.Exists(target)) throw new IOException($"A folder blocks the extracted file: {target}");
            }

            Directory.CreateDirectory(destination);
            foreach (string directory in directories)
                Directory.CreateDirectory(GetEntryPath(destination, Path.GetRelativePath(staging, directory)));
            int movedFiles = 0;
            foreach (string file in files)
            {
                string target = GetEntryPath(destination, Path.GetRelativePath(staging, file));
                bool existed = File.Exists(target);
                File.Move(file, target, overwrite: true);
                fileWritten?.Invoke(target, existed);
                ReportPercent(90.0 + 9.0 * ++movedFiles / files.Length);
            }
            ReportPercent(100);
        }
        finally
        {
            foreach (string file in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(staging, recursive: true);
        }
    }

    private sealed class InlineExtractionProgress(Action<ProgressReport> report) : IProgress<ProgressReport>
    {
        public void Report(ProgressReport value) => report(value);
    }

    internal static string GetEntryPath(string root, string key)
    {
        string relative = key.Replace('\\', '/');
        if (relative.StartsWith('/') || relative.Contains(':') || relative.Split('/').Contains(".."))
            throw new IOException($"Archive entry points outside the extraction folder: {key}");

        string result = Path.GetFullPath(Path.Combine(root, relative));
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!result.StartsWith(prefix, comparison) && !result.Equals(root, comparison))
            throw new IOException($"Archive entry points outside the extraction folder: {key}");
        return result;
    }

    internal static void EnsureNoLinks(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            // Skip missing paths without throwing; File.Exists is also true for dangling symlinks.
            if (!File.Exists(current) && !Directory.Exists(current))
                continue;

            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"Extraction paths cannot contain symbolic links: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
