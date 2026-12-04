using System.Text;

namespace GithubDownloader.Core.Configuration;

/// <summary>
/// Replaces a file so that a crash or power loss leaves either the old or the new content, never an
/// empty or partial file. File.WriteAllText truncates first and the data may still be in the page
/// cache when the machine goes down, which leaves a zero-byte file behind.
/// </summary>
public static class AtomicFile
{
    public static void WriteAllText(string path, string content)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream file = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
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
