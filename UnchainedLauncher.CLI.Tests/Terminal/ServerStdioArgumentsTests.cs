using UnchainedLauncher.CLI.Configuration;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Terminal;

public sealed class ServerStdioArgumentsTests {
    [Theory]
    [InlineData(false, false, null, true)]
    [InlineData(false, false, "1", false)]
    [InlineData(false, true, null, false)]
    [InlineData(true, true, "1", true)]
    public void ColorFollowsTerminalAndEnvironmentUnlessForced(bool force, bool redirected, string? noColor, bool expected) =>
        Assert.Equal(expected, UnchainedLauncher.CLI.Commands.LaunchVerb.UseColoredStdout(force, redirected, noColor));

    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public void ExplicitColorReachesPluginOnceEvenWithPassthrough(string role) {
        foreach (string[] tail in new[] { Array.Empty<string>(), new[] { "--", "--force-colored-stdout" } }) {
            var request = Parsed.Launch([role, "--chivalry2-path", ".", "--platform", "Steam", "--force-colored-stdout", .. tail]);
            Assert.Single(request.ToLaunchOptions().LaunchArgs.Split(' ').Where(arg => arg == "--force-colored-stdout"));
        }
    }

    [Theory]
    [InlineData("--attach-stdio")]
    [InlineData("-attach-stdio")]
    public void ServerLaunchAlwaysAttachesStdioWithoutDuplicatingExplicitArguments(string flag) {
        var defaults = Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam"]);
        Assert.Contains("--attach-stdio", defaults.ToLaunchOptions().LaunchArgs);
        var passthrough = Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam", "--", flag]);
        Assert.Equal(1, passthrough.ToLaunchOptions().LaunchArgs.Split(' ').Count(arg => arg is "--attach-stdio" or "-attach-stdio"));
    }

    [Fact]
    public void ConsoleSuppressionPreservesStandardCapture() {
        var options = Assert.IsType<ServerOptions>(Parsed.Launch([
            "server", "--chivalry2-path", ".", "--platform", "Steam", "--no-spawn-console"]));
        Assert.Contains("--attach-stdio", options.ToLaunchOptions().LaunchArgs);
        Assert.Contains("--no-spawn-console", options.ToLaunchOptions().LaunchArgs);
    }
}