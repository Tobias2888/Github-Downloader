namespace GithubDownloader.Core.Operations;

/// <summary>Counts running downloads and installations, whose cached files and repositories must not be replaced.</summary>
public static class RunningOperations
{
    private static int _count;

    public static bool Any => Volatile.Read(ref _count) > 0;

    internal static IDisposable Begin()
    {
        Interlocked.Increment(ref _count);
        return new Operation();
    }

    /// <exception cref="InvalidOperationException">An operation is running.</exception>
    internal static void ThrowIfAny()
    {
        if (Any) throw new InvalidOperationException("Wait for the current operation to finish.");
    }

    private sealed class Operation : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0) Interlocked.Decrement(ref _count);
        }
    }
}
