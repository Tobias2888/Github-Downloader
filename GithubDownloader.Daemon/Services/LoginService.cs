using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GithubDownloader.Daemon.Services;

public enum LoginResult
{
    Success,
    InvalidCredentials,
    NotAllowed,
    TooManyAttempts
}

/// <summary>Signs in Linux accounts that belong to one of the allowed groups, and slows down password guessing.</summary>
public sealed partial class LoginService
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly IPasswordAuthenticator _authenticator;
    private readonly Func<string, IReadOnlyCollection<string>> _groupsOf;
    private readonly Func<DateTimeOffset> _now;
    private readonly HashSet<string> _allowedGroups;
    private readonly string? _onlyUser;
    private readonly Dictionary<string, FailureWindow> _failures = new();

    private sealed record FailureWindow(int Count, DateTimeOffset FirstFailure);

    /// <param name="onlyUser">
    /// The only account that may log in, whatever its groups: the owner of a user's own daemon. Others are refused
    /// before their password is checked, so the login page cannot lock their accounts.
    /// </param>
    public LoginService(IPasswordAuthenticator authenticator, IEnumerable<string> allowedGroups,
        Func<string, IReadOnlyCollection<string>>? groupsOf = null, Func<DateTimeOffset>? now = null, string? onlyUser = null)
    {
        _onlyUser = onlyUser;
        _authenticator = authenticator;
        _allowedGroups = new HashSet<string>(allowedGroups, StringComparer.Ordinal);
        _groupsOf = groupsOf ?? GroupsOf;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public IReadOnlyCollection<string> AllowedGroups => _allowedGroups;

    [GeneratedRegex("^[a-z_][a-z0-9_.-]{0,31}\\$?$", RegexOptions.IgnoreCase)]
    private static partial Regex UserNamePattern();

    public LoginResult Login(string? userName, string? password, string client)
    {
        // Count the attempt as failed before checking the password, so parallel guesses cannot pass the limit.
        if (!TryStartAttempt(client))
        {
            return LoginResult.TooManyAttempts;
        }

        if (string.IsNullOrEmpty(userName) || string.IsNullOrEmpty(password) || !UserNamePattern().IsMatch(userName)
            || _onlyUser is not null && userName != _onlyUser
            || !_authenticator.Authenticate(userName, password))
        {
            return LoginResult.InvalidCredentials;
        }

        lock (_failures)
        {
            _failures.Remove(client);
        }
        return _onlyUser is not null || _groupsOf(userName).Any(_allowedGroups.Contains) ? LoginResult.Success : LoginResult.NotAllowed;
    }

    private bool TryStartAttempt(string client)
    {
        DateTimeOffset now = _now();
        lock (_failures)
        {
            if (_failures.Count > 10_000)
            {
                foreach (string expired in _failures.Where(pair => now - pair.Value.FirstFailure >= LockoutDuration).Select(pair => pair.Key).ToList())
                {
                    _failures.Remove(expired);
                }
            }

            if (!_failures.TryGetValue(client, out FailureWindow? window) || now - window.FirstFailure >= LockoutDuration)
            {
                _failures[client] = new FailureWindow(1, now);
                return true;
            }
            if (window.Count >= MaxFailures)
            {
                return false;
            }
            _failures[client] = window with { Count = window.Count + 1 };
            return true;
        }
    }

    private static IReadOnlyCollection<string> GroupsOf(string userName)
    {
        ProcessStartInfo start = new("/usr/bin/id")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add("-Gn");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(userName);
        try
        {
            using Process? process = Process.Start(start);
            if (process is null)
            {
                return [];
            }
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
        }
        catch (Exception)
        {
            return [];
        }
    }
}
