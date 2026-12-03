using System.Text;

namespace GithubDownloader.Cli.Args;

internal static class ArgPat
{
    internal const string Prompt = "Personal access token: ";

    /// <summary>
    /// Gets the token for "pat set": from the argument if given (kept for existing scripts), otherwise from
    /// piped stdin, otherwise from a hidden prompt, so the token stays out of shell history and process lists.
    /// </summary>
    internal static string? ReadToken(string[] args, bool inputRedirected, TextReader input, Func<string, string?> readHidden)
    {
        string? token = args.Length > 2 ? args[2]
            : inputRedirected ? input.ReadLine()
            : readHidden(Prompt);
        token = token?.Trim();
        return string.IsNullOrEmpty(token) ? null : token;
    }

    /// <summary>Reads a line from the terminal without echoing it.</summary>
    internal static string? ReadHidden(string prompt)
    {
        Console.Error.Write(prompt);
        StringBuilder value = new();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (value.Length > 0) value.Length--;
                continue;
            }
            // Ctrl+C is handled by the runtime; Ctrl+D or Escape cancels the prompt.
            if (key.Key == ConsoleKey.Escape || (key.Key == ConsoleKey.D && key.Modifiers.HasFlag(ConsoleModifiers.Control)))
            {
                Console.Error.WriteLine();
                return null;
            }
            if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
        }

        Console.Error.WriteLine();
        return value.ToString();
    }
}
