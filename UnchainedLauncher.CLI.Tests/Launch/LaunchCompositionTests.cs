using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.JsonModels;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Launch;

public class LaunchCompositionTests {
    [Theory]
    [InlineData("server")]
    [InlineData("client")]
    public void BothLaunchTypesComposeSharedSettingsAndUseCorePlatform(string command) {
        var options = Parsed.Launch([
            command, "--chivalry2-path", ".", "--platform", "EGS", "--saved-dir-suffix=Common",
            "--no-plugin-update", "--allow-unstable-plugin", "--mod=org/test:v1",
            "--dll=org/plugin:v2", "--add-registry=github:owner/repo", "--", "-log"
        ]);
        Assert.Equal(command == "server", options is ServerOptions);
        Assert.Equal(command == "client", options is ClientOptions);
        var shared = Assert.IsType<SharedLaunchOptions>(options.Shared);
        Assert.Equal(InstallationType.EpicGamesStore, shared.Platform);
        Assert.Equal("Common", shared.SavedDirSuffix);
        Assert.Single(shared.Core.EnabledReleases);
        Assert.Single(shared.Core.EnabledDlls);
        Assert.Single(shared.RegistryOptions.Registries);
        Assert.Equal(new[] { "-log" }, shared.GameArguments);
        var core = options.ToLaunchOptions();
        Assert.False(core.CheckForDependencyUpdates);
        Assert.True(core.AllowUnstablePluginReleases);
        Assert.Equal(command == "server", core.ServerLaunchOptions.IsSome);
    }

    [Fact]
    public void OnlyServersReceiveServerOptionsAndArguments() {
        string[] args = ["--chivalry2-path", ".", "--platform", "Steam"];
        var client = Parsed.Launch(["client", .. args]).ToLaunchOptions();
        var server = Parsed.Launch(["server", .. args]).ToLaunchOptions();
        Assert.True(client.ServerLaunchOptions.IsNone);
        Assert.DoesNotContain("-server", client.LaunchArgs);
        Assert.True(server.ServerLaunchOptions.IsSome);
        Assert.Contains("-server", server.LaunchArgs);
    }
}