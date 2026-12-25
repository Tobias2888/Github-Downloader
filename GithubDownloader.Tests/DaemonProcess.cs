using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using GithubDownloader.Core.Daemon;
using GithubDownloader.Core.Models;
using Xunit;

namespace GithubDownloader.Tests;

/// <summary>The real daemon program with a data and home folder of its own.</summary>
internal sealed class DaemonProcess : IAsyncDisposable
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private readonly List<string> _output = [];
    private Process? _process;

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "ghd-d-" + Guid.NewGuid().ToString("N")[..8]);
    public string Data => Path.Combine(Root, "data");
    public string Socket => Path.Combine(Data, "run", "daemon.sock");
    public Process Process => _process!;

    /// <summary>Makes every request to GitHub fail at once: nothing listens on this proxy's port.</summary>
    public bool Offline { get; init; }

    public DaemonProcess(params Repo[] repos)
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Path.Combine(Root, "home"));
        File.WriteAllText(Path.Combine(Data, "repos.json"), JsonSerializer.Serialize(repos));
        // Never report a test's errors to Crashdesk.
        File.WriteAllText(Path.Combine(Data, "crash-reporting.json"), "{\"Level\":\"Off\"}");
    }

    /// <summary>Runs the command line program, which starts a daemon itself if none is running.</summary>
    public async Task<(int ExitCode, string Output, string Error)> RunCliAsync(params string[] args)
    {
        using Process process = StartProgram("ghd.dll", args);
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(Limit);
        // Fails if the daemon it started keeps the output open.
        return (process.ExitCode, await output.WaitAsync(Limit), await error.WaitAsync(Limit));
    }

    public Process Launch(params string[] args)
    {
        Process process = StartProgram("ghd-daemon.dll", args);
        process.OutputDataReceived += Record;
        process.ErrorDataReceived += Record;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    public Process StartProgram(string name, params string[] args) =>
        StartProgram(new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, name), .. args]));

    /// <summary>Starts a program with this data folder.</summary>
    public Process StartProgram(ProcessStartInfo start)
    {
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.Environment["GITHUB_DOWNLOADER_DATA_DIR"] = Data;
        start.Environment["HOME"] = Path.Combine(Root, "home");
        // A login service that exists everywhere; no test ever checks a password with it.
        start.Environment["Authentication__PamService"] = "other";
        // Keeps the user's keyring out of reach.
        start.Environment["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=/nonexistent";
        if (Offline) start.Environment["HTTPS_PROXY"] = start.Environment["https_proxy"] = "http://127.0.0.1:1";
        foreach (string variable in new[] { "INVOCATION_ID", "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME" }) start.Environment.Remove(variable);
        return Process.Start(start)!;
    }

    private void Record(object sender, DataReceivedEventArgs line)
    {
        if (line.Data is not null) lock (_output) _output.Add(line.Data);
    }

    public string Output
    {
        get { lock (_output) return string.Join('\n', _output); }
    }

    public async Task<DaemonProcess> StartAsync(params string[] args)
    {
        _process = Launch(args);
        using HttpClient client = Client();
        Stopwatch time = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await client.GetStringAsync("health");
                return this;
            }
            catch (HttpRequestException) when (time.Elapsed < Limit && !_process.HasExited) { await Task.Delay(50); }
            catch (HttpRequestException) { throw new InvalidOperationException("The daemon did not start: " + Output + LogText()); }
        }
    }

    public HttpClient Client(string? clientId = null, string name = "cli")
    {
        SocketsHttpHandler handler = new()
        {
            ConnectCallback = async (_, cancellation) =>
            {
                Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(Socket), cancellation);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };
        HttpClient client = new(handler) { BaseAddress = new Uri("http://localhost/"), Timeout = Limit };
        client.DefaultRequestHeaders.Add(DaemonEndpoint.ClientHeader, name);
        if (clientId is not null) client.DefaultRequestHeaders.Add(DaemonEndpoint.ClientIdHeader, clientId);
        return client;
    }

    /// <summary>What the daemon saved.</summary>
    public SharedSettings ReadSettings() => JsonSerializer.Deserialize<SharedSettings>(File.ReadAllText(Path.Combine(Data, "settings.json")))!;

    public Repo[] ReadRepositories() => JsonSerializer.Deserialize<Repo[]>(File.ReadAllText(Path.Combine(Data, "repos.json")))!;

    public string LogText() => string.Join('\n', Directory.Exists(Path.Combine(Data, "logs", "daemon"))
        ? Directory.GetFiles(Path.Combine(Data, "logs", "daemon")).Select(File.ReadAllText) : []);

    /// <summary>A zip file with two programs, so that installing it asks which one starts the app.</summary>
    public string CreateArchive(string name)
    {
        string path = Path.Combine(Root, name);
        using System.IO.Compression.ZipArchive archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (string program in new[] { "alpha", "beta" })
        {
            System.IO.Compression.ZipArchiveEntry entry = archive.CreateEntry(program);
            entry.ExternalAttributes = Convert.ToInt32("100755", 8) << 16;
            using StreamWriter writer = new(entry.Open());
            writer.Write("#!/bin/sh\necho " + program + "\n");
        }
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        if (_process is null && File.Exists(Socket))
        {
            // Started by the command line program.
            using HttpClient client = Client();
            using (HttpResponseMessage _ = await client.PostAsync("api/daemon/stop", null)) { }
            Stopwatch time = Stopwatch.StartNew();
            while (File.Exists(Socket) && time.Elapsed < Limit) await Task.Delay(50);
        }
        if (_process is { HasExited: false }) _process.Kill();
        if (_process is not null) await _process.WaitForExitAsync().WaitAsync(Limit);
        _process?.Dispose();
        Directory.Delete(Root, recursive: true);
    }
}

/// <summary>One event connection.</summary>
internal sealed class EventStream : IDisposable
{
    private readonly HttpClient _client;
    private readonly StreamReader _reader;

    private EventStream(HttpClient client, StreamReader reader)
    {
        _client = client;
        _reader = reader;
    }

    public static async Task<EventStream> OpenAsync(HttpClient client, string path = "api/events")
    {
        Stream stream = await client.GetStreamAsync(path);
        return new EventStream(client, new StreamReader(stream));
    }

    /// <summary>Reads until an event matches.</summary>
    public async Task<T> NextAsync<T>(string name, Func<T, bool>? matches = null)
    {
        using CancellationTokenSource timeout = new(DaemonProcess.Limit);
        string current = "";
        while (await _reader.ReadLineAsync(timeout.Token) is string line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal)) current = line[7..];
            else if (current == name && line.StartsWith("data: ", StringComparison.Ordinal))
            {
                T data = JsonSerializer.Deserialize<T>(line[6..], ContractJson.Options)!;
                if (matches is null || matches(data)) return data;
            }
        }
        throw new EndOfStreamException("The daemon closed the event connection.");
    }

    public void Dispose()
    {
        _reader.Dispose();
        _client.Dispose();
    }
}
