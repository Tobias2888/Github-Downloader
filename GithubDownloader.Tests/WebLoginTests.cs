using GithubDownloader.Daemon.Services;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class WebLoginTests
{
    private sealed class FakeAuthenticator(string userName, string password) : IPasswordAuthenticator
    {
        public int Calls { get; private set; }

        public bool Authenticate(string user, string pass)
        {
            Calls++;
            return user == userName && pass == password;
        }
    }

    private static LoginService CreateService(FakeAuthenticator authenticator, Func<DateTimeOffset>? now = null) =>
        new(authenticator, ["sudo", "wheel"], (string user) => user == "alice" ? ["alice", "sudo"] : ["bob"], now);

    [Fact]
    public void AcceptsCorrectPasswordOfUserInAllowedGroup()
    {
        LoginService service = CreateService(new FakeAuthenticator("alice", "secret"));
        Assert.Equal(LoginResult.Success, service.Login("alice", "secret", "1.2.3.4"));
    }

    [Fact]
    public void RejectsWrongPasswordAndUserOutsideAllowedGroups()
    {
        LoginService service = CreateService(new FakeAuthenticator("bob", "secret"));
        Assert.Equal(LoginResult.InvalidCredentials, service.Login("bob", "wrong", "1.2.3.4"));
        Assert.Equal(LoginResult.NotAllowed, service.Login("bob", "secret", "1.2.3.4"));
    }

    [Theory]
    [InlineData(null, "secret")]
    [InlineData("alice", "")]
    [InlineData("-alice", "secret")]
    [InlineData("al ice", "secret")]
    [InlineData("../alice", "secret")]
    public void RejectsMissingOrMalformedInputWithoutAskingPam(string? userName, string password)
    {
        FakeAuthenticator authenticator = new("alice", "secret");
        LoginService service = CreateService(authenticator);
        Assert.Equal(LoginResult.InvalidCredentials, service.Login(userName, password, "1.2.3.4"));
        Assert.Equal(0, authenticator.Calls);
    }

    [Fact]
    public void BlocksClientAfterTooManyFailuresUntilLockoutExpires()
    {
        DateTimeOffset now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        FakeAuthenticator authenticator = new("alice", "secret");
        LoginService service = CreateService(authenticator, () => now);
        for (int attempt = 0; attempt < LoginService.MaxFailures; attempt++)
        {
            Assert.Equal(LoginResult.InvalidCredentials, service.Login("alice", "wrong", "1.2.3.4"));
        }

        Assert.Equal(LoginResult.TooManyAttempts, service.Login("alice", "secret", "1.2.3.4"));
        Assert.Equal(LoginService.MaxFailures, authenticator.Calls);
        Assert.Equal(LoginResult.Success, service.Login("alice", "secret", "5.6.7.8"));

        now += LoginService.LockoutDuration;
        Assert.Equal(LoginResult.Success, service.Login("alice", "secret", "1.2.3.4"));
    }

    [Fact]
    public void SuccessfulLoginResetsFailureCount()
    {
        LoginService service = CreateService(new FakeAuthenticator("alice", "secret"));
        for (int attempt = 0; attempt < LoginService.MaxFailures - 1; attempt++)
        {
            service.Login("alice", "wrong", "1.2.3.4");
        }
        Assert.Equal(LoginResult.Success, service.Login("alice", "secret", "1.2.3.4"));
        for (int attempt = 0; attempt < LoginService.MaxFailures - 1; attempt++)
        {
            Assert.Equal(LoginResult.InvalidCredentials, service.Login("alice", "wrong", "1.2.3.4"));
        }
    }

    [Theory]
    [InlineData("/login.html", true)]
    [InlineData("/api/auth/login", true)]
    [InlineData("/health", true)]
    [InlineData("/", false)]
    [InlineData("/index.html", false)]
    [InlineData("/app.js", false)]
    [InlineData("/api/repositories", false)]
    [InlineData("/api/auth/me", false)]
    [InlineData("/swagger/index.html", false)]
    public void OnlyLoginResourcesArePublic(string path, bool isPublic)
    {
        Assert.Equal(isPublic, LoginGate.IsPublic(new PathString(path)));
    }

    [Fact]
    public async Task GateRedirectsPagesAndRejectsApiCallsWithoutLogin()
    {
        bool reached = false;
        RequestDelegate next = (HttpContext _) => { reached = true; return Task.CompletedTask; };

        DefaultHttpContext page = new();
        page.Request.Method = "GET";
        page.Request.Path = "/";
        await LoginGate.InvokeAsync(page, next);
        Assert.Equal(StatusCodes.Status302Found, page.Response.StatusCode);
        Assert.Equal(LoginGate.LoginPage, page.Response.Headers.Location.ToString());

        DefaultHttpContext api = new();
        api.Request.Method = "POST";
        api.Request.Path = "/api/updates/rootstatus";
        await LoginGate.InvokeAsync(api, next);
        Assert.Equal(StatusCodes.Status401Unauthorized, api.Response.StatusCode);
        Assert.False(reached);
    }

    [Fact]
    public void PamRejectsUnknownAccountWithoutCrashing()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/etc/pam.d/login"))
        {
            return;
        }
        // Drives a real PAM conversation; an unknown account cannot lock anyone out.
        PamAuthenticator authenticator = new("login");
        Assert.False(authenticator.Authenticate("ghd-no-such-user-7f3a", "not-a-password"));
    }
}
