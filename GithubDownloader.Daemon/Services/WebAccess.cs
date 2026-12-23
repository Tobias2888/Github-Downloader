using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using GithubDownloader.Core.Configuration;
using GithubDownloader.Core.Contracts;
using LoggerLib;

namespace GithubDownloader.Daemon.Services;

/// <summary>Whether and where the web UI is served, stored in daemon.json. Changes apply at once, without a restart.</summary>
public sealed class WebAccess
{
    public const int DefaultPort = 2008;
    private const string EndpointKey = "Endpoints:Web:Url";
    private static readonly JsonSerializerOptions FileFormat = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal sealed record StoredSettings(bool WebEnabled = false, int Port = DefaultPort, string Access = "local");

    /// <summary>Kestrel watches this and opens or closes the port when it changes.</summary>
    private sealed class EndpointProvider : ConfigurationProvider, IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public void SetUrl(string? url)
        {
            Data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (url is not null) Data[EndpointKey] = url;
            OnReload();
        }
    }

    private readonly object _lock = new();
    private readonly string _path;
    private readonly string? _unavailable;
    private readonly EndpointProvider _endpoint = new();
    private StoredSettings _settings;
    private (IPAddress Address, int Port)? _open;
    private string? _error;

    /// <param name="unavailable">Why this installation cannot offer the web UI, or null if it can.</param>
    public WebAccess(string path, string? unavailable)
    {
        _path = path;
        _unavailable = unavailable;
        _settings = Load(path);
        Configuration = new ConfigurationBuilder().Add(_endpoint).Build();
        Open();
    }

    public IConfiguration Configuration { get; }

    public event Action? Changed;

    public bool IsOpen
    {
        get { lock (_lock) return _open is not null; }
    }

    /// <summary>The web UI logs in with Linux accounts, which needs the PAM file that only the Linux packages install.</summary>
    public static string? ReasonUnavailable(string pamService)
    {
        if (!OperatingSystem.IsLinux()) return "The web UI logs in with Linux accounts, so it is only available on Linux.";
        return File.Exists(Path.Join("/etc/pam.d", pamService)) ? null
            : "The web UI needs the github-downloader or github-downloader-headless package; an AppImage cannot set up its login.";
    }

    public WebAccessResponse ToResponse()
    {
        lock (_lock)
            return new WebAccessResponse(_unavailable is null, _unavailable, _settings.WebEnabled, _settings.Port, _settings.Access,
                _open is null ? [] : Addresses(), _error);
    }

    /// <exception cref="ArgumentException">A value is not valid or the port is taken; nothing was changed.</exception>
    public WebAccessResponse Update(UpdateWebAccessRequest request)
    {
        lock (_lock)
        {
            StoredSettings settings = new(request.Enabled ?? _settings.WebEnabled, request.Port ?? _settings.Port, request.Access ?? _settings.Access);
            if (settings.Port is < 1 or > 65535) throw new ArgumentException("Choose a port from 1 to 65535.");
            if (settings.Access is not ("local" or "network")) throw new ArgumentException("Choose local or network access.");
            if (request.Enabled == true && _unavailable is not null) throw new ArgumentException(_unavailable);
            if (settings.WebEnabled && _open?.Port != settings.Port && ReasonPortUnusable(Address(settings), settings.Port) is string reason)
                throw new ArgumentException(reason);

            if (settings == _settings && _error is null) return ToResponse();
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(settings, FileFormat));
            _settings = settings;
            _ = Logger.LogI($"Web access changed: {(settings.WebEnabled ? "on" : "off")}, port {settings.Port}, {settings.Access}");
            Open();
        }
        Changed?.Invoke();
        return ToResponse();
    }

    /// <summary>Tries again if the port was taken before.</summary>
    public void RetryIfFailed()
    {
        lock (_lock)
        {
            if (_error is null || !_settings.WebEnabled) return;
            Open();
            if (_error is not null) return;
        }
        Changed?.Invoke();
    }

    private void Open()
    {
        IPAddress address = Address(_settings);
        bool wanted = _settings.WebEnabled && _unavailable is null;
        string? previousError = _error;
        _error = wanted && _open?.Port != _settings.Port ? ReasonPortUnusable(address, _settings.Port) : null;
        if (_error is not null && _error != previousError) _ = Logger.LogE($"The web UI is not reachable: {_error}");

        (IPAddress Address, int Port)? target = wanted && _error is null ? (address, _settings.Port) : null;
        if (target == _open) return;
        _open = target;
        _endpoint.SetUrl(target is null ? null : $"http://{address}:{_settings.Port}");
        if (target is not null) _ = Logger.LogI($"Web UI: {string.Join(", ", Addresses())}");
    }

    private static IPAddress Address(StoredSettings settings) => settings.Access == "network" ? IPAddress.Any : IPAddress.Loopback;

    private static string? ReasonPortUnusable(IPAddress address, int port)
    {
        try
        {
            using TcpListener probe = new(address, port);
            probe.Start();
            return null;
        }
        catch (SocketException exception)
        {
            return exception.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {port} is already used by another program. Choose another one."
                : $"Port {port} cannot be used: {exception.Message}";
        }
    }

    private List<string> Addresses()
    {
        List<string> hosts = ["localhost"];
        if (_settings.Access == "network")
        {
            // The first address is the one shown to the user, so prefer one that works from other computers.
            hosts.InsertRange(0, NetworkInterface.GetAllNetworkInterfaces()
                .Where(network => network.OperationalStatus == OperationalStatus.Up
                    && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(network => network.GetIPProperties())
                .OrderByDescending(properties => properties.GatewayAddresses.Count > 0)
                .SelectMany(properties => properties.UnicastAddresses)
                .Where(unicast => unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(unicast => unicast.Address.ToString()));
        }
        return hosts.Select(host => $"http://{host}:{_settings.Port}").ToList();
    }

    private static StoredSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new StoredSettings();
            StoredSettings settings = JsonSerializer.Deserialize<StoredSettings>(File.ReadAllText(path), FileFormat) ?? new StoredSettings();
            if (settings.Port is >= 1 and <= 65535 && settings.Access is "local" or "network") return settings;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _ = Logger.LogE($"daemon.json could not be read ({exception.GetType().Name})");
        }
        // Never open a port because of a damaged file.
        return new StoredSettings();
    }
}
