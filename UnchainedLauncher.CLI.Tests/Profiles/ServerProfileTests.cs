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
    public void ServerCreatesStartupSettingsInTheSelectedProfile() {
        var server = ServerRequest();
        Assert.Equal("ServerProfileTest", server.InstancePaths.Suffix);
        server.Shared.Assets = new ProfileAssetPaths(server.InstancePaths.Suffix, _directory);
        IniTestPreparation.PrepareServer(server);

        var directory = Path.Combine(_directory, "Chivalry 2", "Saved_ServerProfileTest", "Config", "WindowsNoEditor");
        var ini = File.ReadAllText(Path.Combine(directory, "Game.ini"));
        Assert.Contains("[/Script/TBL.TBLTitleScreen]", ini);
        Assert.Contains("bSavedHasAgreedToTOS=True", ini);
        Assert.Contains("[/Script/TBL.TBLGameInstance]", ini);
        Assert.Contains("FirstLoadCompleted=True", ini);
        Assert.Single(Directory.GetFiles(directory));
    }

    [Fact]
    public void ServerInitializesTheGameObservedHyphenStrippedProfile() {
        var server = ServerRequest("Host-court-yard");
        Assert.Equal("Hostcourtyard", server.InstancePaths.Suffix);
        IniTestPreparation.PrepareServer(server, _directory);
        var ini = File.ReadAllText(Path.Combine(_directory, "Game.ini"));
        Assert.Contains("bSavedHasAgreedToTOS=True", ini);
        Assert.Contains("FirstLoadCompleted=True", ini);
    }

    [Fact]
    public void HyphenOnlyServerProfileIsRejected() {
        Assert.Throws<ArgumentException>(() => ServerRequest("---"));
    }

    [Fact]
    public void ServerUpdatesStartupSettingsWithoutChangingOtherSettingsAndIsIdempotent() {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "Game.ini");
        File.WriteAllText(path, """
            ; custom server settings
            [/Script/TBL.TBLGameMode]
            ServerName=Keep me
            MapList=FFA_Courtyard
            MapList=FFA_Wardenglade
            [/Script/TBL.TBLTitleScreen]
            bSavedHasAgreedToTOS=False
            CustomTitleSetting=42
            [/Script/TBL.TBLGameInstance]
            FirstLoadCompleted=False
            CustomInstanceSetting=Keep this too
            """);
        File.WriteAllText(Path.Combine(_directory, "Engine.ini"), "engine untouched");
        File.WriteAllText(Path.Combine(_directory, "GameUserSettings.ini"), "player untouched");

        IniTestPreparation.PrepareServer(ServerRequest(), _directory);
        var ini = File.ReadAllText(path);
        Assert.Contains("bSavedHasAgreedToTOS=True", ini);
        Assert.Contains("FirstLoadCompleted=True", ini);
        Assert.DoesNotContain("=False", ini);
        foreach (var setting in new[] { "; custom server settings", "ServerName=Keep me", "MapList=FFA_Courtyard",
            "MapList=FFA_Wardenglade", "CustomTitleSetting=42", "CustomInstanceSetting=Keep this too" })
            Assert.Contains(setting, ini);
        Assert.Equal("engine untouched", File.ReadAllText(Path.Combine(_directory, "Engine.ini")));
        Assert.Equal("player untouched", File.ReadAllText(Path.Combine(_directory, "GameUserSettings.ini")));

        IniTestPreparation.PrepareServer(ServerRequest(), _directory);
        Assert.Equal(ini, File.ReadAllText(path));
    }

    [Fact]
    public void ServerPropagatesProfileWriteFailure() {
        Directory.CreateDirectory(_directory);
        var blocked = Path.Combine(_directory, "blocked");
        File.WriteAllText(blocked, "not a directory");
        Assert.ThrowsAny<IOException>(() => IniTestPreparation.PrepareServer(ServerRequest(), blocked));
    }

}
