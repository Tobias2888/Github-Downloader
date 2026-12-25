namespace GithubDownloader.Daemon.Hosting;

/// <summary>Makes sure that only one daemon works with a data folder. The system releases it even after a crash.</summary>
public sealed class SingleInstanceLock : IDisposable
{
    private readonly FileStream _file;

    private SingleInstanceLock(FileStream file) => _file = file;

    /// <summary>Returns null if another daemon holds the lock.</summary>
    public static SingleInstanceLock? TryAcquire(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        string path = Path.Join(dataDirectory, "daemon.lock");
        try
        {
            return new SingleInstanceLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException) when (File.Exists(path))
        {
            return null;
        }
    }

    public void Dispose() => _file.Dispose();
}
