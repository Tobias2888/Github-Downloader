using System.Runtime.CompilerServices;
using System.Text.Json;
using GithubDownloader.Core.Contracts;

namespace GithubDownloader.Client;

/// <param name="Name">One of <see cref="EventNames"/>.</param>
public sealed record ServerEvent(string Name, string Json)
{
    public T Read<T>() => JsonSerializer.Deserialize<T>(Json, ContractJson.Options)
        ?? throw new JsonException($"The {Name} event is empty.");

    /// <summary>Ends when the daemon closes the connection.</summary>
    internal static async IAsyncEnumerable<ServerEvent> ReadAllAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellation)
    {
        using StreamReader reader = new(stream);
        string name = "";
        while (await reader.ReadLineAsync(cancellation) is string line)
        {
            // Lines starting with a colon only keep the connection alive.
            if (line.StartsWith("event: ", StringComparison.Ordinal)) name = line[7..];
            else if (line.StartsWith("data: ", StringComparison.Ordinal)) yield return new ServerEvent(name, line[6..]);
        }
    }
}
