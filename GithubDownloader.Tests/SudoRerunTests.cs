using GithubDownloader.Client;
using Xunit;

namespace GithubDownloader.Tests;

public sealed class SudoRerunTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("ghd-sudo-").FullName;
    private static readonly SudoRerun.SudoUser Someone = new(1000, 1001, "someone", "/home/someone");

    [Theory]
    [InlineData("1000", "/home/someone")]
    [InlineData("0", null)]
    [InlineData("-1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    // Not in the file, and sudo does not say where their home is.
    [InlineData("5000", null)]
    public void TheUserWhoRunsSudoIsFound(string? id, string? home)
    {
        string accounts = Path.Combine(_directory, "passwd");
        File.WriteAllLines(accounts, ["root:x:0:0::/root:/bin/bash", "broken", "someone:x:1000:1001:Some One:/home/someone:/bin/bash"]);
        SudoRerun.SudoUser? user = SudoRerun.FindUser(name => name switch { "SUDO_UID" => id, "SUDO_GID" => "7", "SUDO_USER" => "other", _ => null }, accounts);
        Assert.Equal(home is null ? null : Someone, user);
    }

    [Fact]
    public void AnAccountFromANetworkDirectoryIsTakenFromSudo()
    {
        string accounts = Path.Combine(_directory, "passwd");
        File.WriteAllText(accounts, "root:x:0:0::/root:/bin/bash");
        Dictionary<string, string> variables = new() { ["SUDO_UID"] = "5000", ["SUDO_GID"] = "7", ["SUDO_USER"] = "far", ["SUDO_HOME"] = "/net/far" };
        Assert.Equal(new SudoRerun.SudoUser(5000, 7, "far", "/net/far"), SudoRerun.FindUser(name => variables.GetValueOrDefault(name), accounts));
    }

    [Fact]
    public void TheProgramGetsTheUsersEnvironment()
    {
        Dictionary<string, string> variables = new()
        {
            ["HOME"] = "/root", ["USER"] = "root", ["SUDO_UID"] = "1000", ["SUDO_COMMAND"] = "ghd", ["XDG_RUNTIME_DIR"] = "/run/user/0", ["DISPLAY"] = ":0"
        };
        SudoRerun.ChangeEnvironment(variables, Someone, _directory);
        Assert.Equal(new Dictionary<string, string>
        {
            ["HOME"] = "/home/someone", ["USER"] = "someone", ["LOGNAME"] = "someone", ["XDG_RUNTIME_DIR"] = _directory, ["DISPLAY"] = ":0"
        }, variables);

        SudoRerun.ChangeEnvironment(variables, Someone, Path.Combine(_directory, "missing"));
        Assert.False(variables.ContainsKey("XDG_RUNTIME_DIR"));
        Assert.Equal(["/usr/bin/setpriv", "--reuid=1000", "--regid=1001", "--init-groups", "--", "/opt/ghd", "list", "repos"],
            SudoRerun.Command(Someone, ["/opt/ghd"], ["list", "repos"]));
    }

    [Fact]
    public void OnlySwitchingTheModeStaysRoot()
    {
        Assert.True(SudoRerun.IsForRoot(["daemon", "mode", "server"]));
        Assert.False(SudoRerun.IsForRoot(["daemon", "status"]));
        Assert.False(SudoRerun.IsForRoot(["update"]));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
