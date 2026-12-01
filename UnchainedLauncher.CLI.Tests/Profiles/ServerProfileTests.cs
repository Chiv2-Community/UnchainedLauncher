using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.Core.Services.Mods;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Profiles;

public sealed class ServerProfileTests : IDisposable {
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "server-profile-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose() {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private ServerOptions ServerRequest(string suffix = "ServerProfileTest") => Assert.IsType<ServerOptions>(Parsed.Launch([
        "server", "--chivalry2-path", _directory, "--platform", "Steam",
        "--saved-dir-suffix", suffix, "--local-ip", "127.0.0.1"
    ]));

    [Fact]
    public void ServerCreatesIniInTheSelectedSavedProfile() {
        var server = ServerRequest();
        server.Shared.Assets = new ProfileAssetPaths(server.InstancePaths.Suffix, _directory);
        CliLauncher.InitializeServerIni(server);
        var directory = Path.Combine(_directory, "Chivalry 2", "Saved_ServerProfileTest", "Config", "WindowsNoEditor");
        Assert.True(File.Exists(Path.Combine(directory, "Game.ini")));
    }

    [Fact]
    public void ServerInitializesTheGameObservedHyphenStrippedProfile() {
        var server = ServerRequest("Host-court-yard");
        Assert.Equal("Hostcourtyard", server.InstancePaths.Suffix);
        CliLauncher.InitializeServerIni(server, _directory);
        Assert.True(File.Exists(Path.Combine(_directory, "Game.ini")));
    }

    [Fact]
    public void ServerPropagatesProfileWriteFailure() {
        Directory.CreateDirectory(_directory);
        var blocked = Path.Combine(_directory, "blocked");
        File.WriteAllText(blocked, "not a directory");
        Assert.ThrowsAny<IOException>(() => CliLauncher.InitializeServerIni(ServerRequest(), blocked));
    }
}