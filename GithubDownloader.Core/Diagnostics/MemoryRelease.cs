using System.Diagnostics;
using System.Runtime.InteropServices;
using LoggerLib;

namespace GithubDownloader.Core.Diagnostics;

/// <summary>
/// Gives memory back to the system. Without it, a process that runs in the background keeps what its last work needed:
/// .NET only cleans up when it needs more memory, which may never happen again.
/// </summary>
public static class MemoryRelease
{
    [DllImport("libc", EntryPoint = "malloc_trim")]
    private static extern int TrimNativeHeap(nuint keep);

    /// <summary>Call when nothing is going on: all threads stop for a moment, usually well below 100 ms.</summary>
    public static Task RunAsync() => Task.Run(() =>
    {
        Stopwatch time = Stopwatch.StartNew();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        // Native resources, such as those of a closed window, are only freed by finalizers.
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (OperatingSystem.IsLinux())
        {
            try { _ = TrimNativeHeap(0); }
            catch (EntryPointNotFoundException) { /* Only glibc has it. */ }
        }
        _ = Logger.LogD($"Released unused memory in {time.ElapsedMilliseconds} ms");
    });
}
