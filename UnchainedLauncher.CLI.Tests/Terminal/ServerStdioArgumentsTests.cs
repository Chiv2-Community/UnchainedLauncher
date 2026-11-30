using UnchainedLauncher.CLI.Configuration;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Terminal;

public sealed class ServerStdioArgumentsTests {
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
        Assert.True(options.Settings.NoSpawnConsole);
        Assert.Contains("--attach-stdio", options.ToLaunchOptions().LaunchArgs);
        Assert.Contains("--no-spawn-console", options.ToLaunchOptions().LaunchArgs);
    }

    [Fact]
    public void YamlCanSuppressConsoleWithoutChangingStdio() {
        var path = Path.Combine(Path.GetTempPath(), "no-spawn-console-" + Guid.NewGuid().ToString("N") + ".yaml");
        try {
            File.WriteAllText(path, "chiv2-path: .\nplatform: Steam\nserver:\n  no-spawn-console: true\n");
            var options = Assert.IsType<ServerOptions>(YamlConfiguration.Load(path, client: false));
            Assert.True(options.Settings.NoSpawnConsole);
            Assert.Contains("--attach-stdio", options.ToLaunchOptions().LaunchArgs);
        }
        finally { File.Delete(path); }
    }
}