using System.Runtime.InteropServices;
using System.Text;

namespace GithubDownloader.Cli;

internal static class WindowsConsole
{
    private const int StandardOutput = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    private static extern bool GetConsoleMode(IntPtr console, out uint mode);

    [DllImport("kernel32.dll")]
    private static extern bool SetConsoleMode(IntPtr console, uint mode);

    /// <summary>
    /// Without this, Windows consoles cannot show every character, and some print the codes for colors as text. Redirected
    /// output stays in the console's own encoding, in which other programs expect it.
    /// </summary>
    internal static void Prepare()
    {
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected) return;
        Encoding previous = Console.OutputEncoding;
        Console.OutputEncoding = Encoding.UTF8;
        // The terminal would keep it for the programs that run next.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.OutputEncoding = previous;
        IntPtr console = GetStdHandle(StandardOutput);
        if (GetConsoleMode(console, out uint mode)) SetConsoleMode(console, mode | EnableVirtualTerminalProcessing);
    }
}
