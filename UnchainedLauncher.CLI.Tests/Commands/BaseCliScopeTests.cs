using Xunit;

namespace UnchainedLauncher.CLI.Tests.Commands;

public sealed class BaseCliScopeTests {
    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public void LaunchConfigurationFilesAreNotAcceptedByTheBaseCli(string command) {
        Assert.Throws<ArgumentException>(() => Parsed.Command([
            command, "--chivalry2-path", ".", "--platform", "Steam", "--config-path", "launch.yaml"]));
        var help = Parsed.Help([command, "--help"]);
        Assert.DoesNotContain("--config-path", help);
    }

    [Theory]
    [InlineData("Steam")]
    [InlineData("steam")]
    [InlineData("EGS")]
    [InlineData("EpicGamesStore")]
    public void PlatformAliasesDoNotRequireYamlParsing(string platform) {
        foreach (var command in new[] { "client", "server" }) {
            var options = Parsed.Launch([command, "--chivalry2-path", ".", "--platform", platform]);
            Assert.Equal(platform.Equals("steam", StringComparison.OrdinalIgnoreCase)
                ? Core.JsonModels.InstallationType.Steam : Core.JsonModels.InstallationType.EpicGamesStore, options.Shared.Platform);
        }
    }
}