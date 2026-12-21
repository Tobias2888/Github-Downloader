using System.Text;

namespace GithubDownloader.Core.Configuration;

/// <summary>
/// Replaces a file so that a crash or power loss leaves either the old or the new content, never an
/// empty or partial file. File.WriteAllText truncates first and the data may still be in the page
/// cache when the machine goes down, which leaves a zero-byte file behind.
/// </summary>
public static class AtomicFile
{
    /// <param name="unixMode">Permissions of the new file, set before any content is written. Not used on Windows.</param>
    public static void WriteAllText(string path, string content, UnixFileMode? unixMode = null)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (unixMode is not null && !OperatingSystem.IsWindows()) options.UnixCreateMode = unixMode;
            using (FileStream file = new(temporary, options))
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(content);
                file.Write(bytes, 0, bytes.Length);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
