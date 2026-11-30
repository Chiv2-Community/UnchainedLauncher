using UnchainedLauncher.CLI.Commands;
using UnchainedLauncher.CLI.Configuration;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Commands;

public class CommandLineOptionsTests {
    [Theory]
    [InlineData("server")]
    [InlineData("client")]
    public void GeneratedHelpIsSpecificToTheCommand(string command) {
        var options = Parsed.Help([command, "--help"]);
        Assert.Contains("--chivalry2-path", options);
        Assert.Contains("--config-path", options);
        if (command == "server") {
            Assert.Contains("--starting-map", options);
            Assert.DoesNotContain("--map", options);
        }
        Assert.Equal(command == "server", options.Contains("--no-desync-patch"));
        Assert.Equal(command == "server", options.Contains("--discord-bot-token"));
    }

    [Fact]
    public void RootHelpListsBothCommands() {
        var options = Parsed.Help([]);
        Assert.Contains("server", options);
        Assert.Contains("client", options);
    }

    [Theory]
    [InlineData("--no-desync-patch")]
    [InlineData("--name=test")]
    [InlineData("--game-port=7778")]
    public void ServerSpecificOptionsAreRejectedByClient(string flag) {
        Assert.Throws<ArgumentException>(() => Parsed.Launch([
            "client", "--chivalry2-path", ".", "--platform", "Steam", flag
        ]));
    }

    [Theory]
    [InlineData("--no-desync-patch")]
    [InlineData("--no-plugin-update")]
    [InlineData("--name=test")]
    public void SingletonOptionsCannotBeRepeated(string flag) {
        Assert.Throws<ArgumentException>(() => Parsed.Launch([
            "server", "--chivalry2-path", ".", "--platform", "Steam", flag, flag
        ]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("client")]
    [InlineData("server")]
    [InlineData("mod-query")]
    [InlineData("dll-query")]
    [InlineData("mod-query list")]
    [InlineData("mod-query get")]
    [InlineData("mod-query versions")]
    [InlineData("dll-query list")]
    [InlineData("dll-query get")]
    [InlineData("dll-query versions")]
    public void HelpPathsMatchTheAdvertisedGrammar(string path) {
        var words = path.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var text = Parsed.Help([.. words, "--help"]);
        Assert.Equal(Parsed.Help([]), Parsed.Help(["help", .. words]));
        if (path.Contains("query")) Assert.Contains(words.Length == 1 ? "versions" : "--add-registry", text);
        else Assert.Contains(words.Length == 0 ? "server" : "--chivalry2-path", text);
        Assert.DoesNotContain("Display version information", text);
        Assert.DoesNotContain("--list", text);
        Assert.DoesNotContain("--get", text);
        Assert.DoesNotContain("--versions", text);
    }

    [Theory]
    [InlineData("help")]
    [InlineData("server")]
    [InlineData("--help")]
    public void ValuesDoNotSelectHelpOrCommands(string value) {
        var launch = Assert.IsType<ServerOptions>(Parsed.Command(["server", "--name=" + value, "--chivalry2-path", ".", "--platform", "Steam"]));
        Assert.Equal(value, launch.ToLaunchOptions().ServerLaunchOptions.Single().Name);
        foreach (var verb in new[] { "mod-query", "dll-query" }) {
            var query = Assert.IsType<ModQueryOptions>(Parsed.Command([verb, "get", "org/id", "--version=" + value]));
            Assert.Equal(value, query.Version);
        }
    }

    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public void SequenceOptionsRetainValueOrder(string verb) {
        var launch = Parsed.Launch([verb, "--mod", "org/a:v1", "org/b:v2", "--dll", "org/c:v3", "org/d:v4", "--platform", "Steam",
            "--add-registry", "github:owner/repo", "--chivalry2-path", "."]);
        Assert.Equal(new[] { "a", "b" }, launch.Shared.Core.EnabledReleases.Select(m => m.ModuleName));
        Assert.Equal(new[] { "c", "d" }, launch.Shared.Core.EnabledDlls.Select(m => m.ModuleName));
        Assert.Single(launch.Shared.RegistryOptions.Registries);
    }

    [Fact]
    public void ClientOnlyCreatesSetupForRequestedSelections() {
        string[] client = ["client", "--chivalry2-path", ".", "--platform", "Steam"];
        var defaults = Parsed.Launch(client);
        Assert.Empty(defaults.ToLaunchOptions().EnabledDlls);
        Assert.Empty(defaults.Shared.RegistryOptions.Registries);
        var dll = Parsed.Launch([.. client, "--dll", "org/id:v1"]).ToLaunchOptions();
        Assert.Equal("v1", Assert.Single(dll.EnabledDlls).Version);
        Assert.Empty(dll.EnabledReleases);
        var registry = Parsed.Launch([.. client, "--add-registry", "github:org/repo"]);
        Assert.Equal("org/repo", Assert.Single(registry.Shared.RegistryOptions.Registries).Location);
        Assert.Empty(registry.ToLaunchOptions().EnabledDlls);
    }

    [Fact]
    public void BadTypedArgumentIdentifiesOptionWithoutEchoingValues() {
        var error = Assert.Throws<ArgumentException>(() => Parsed.Command(["server", "--platform", "Steam", "--chivalry2-path", ".",
            "--password", "secret1", "--game-port", "secret2"]));
        Assert.Contains("game-port", error.Message);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Theory]
    [InlineData("mod-query")]
    [InlineData("dll-query")]
    public void QueryHelpNeverLoadsARegistrySelector(string command) {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "missing.yaml");
        Assert.Contains("--config-path", Parsed.Help([command, "get", "--help"]));
        Assert.Throws<ArgumentException>(() => Parsed.Command([command, "--config-path", path, "get", "--help"]));
        Assert.Throws<ArgumentException>(() => Parsed.Command([command, "get", "org/id", "--config-path", path]));
    }

    [Fact]
    public void GameArgumentsMustFollowSeparatorAndArePreservedExactly() {
        string[] prefix = ["server", "--chivalry2-path", ".", "--platform", "Steam"];
        Assert.Throws<ArgumentException>(() => Parsed.Launch([.. prefix, "unexpected"]));
        string[] forwarded = ["--help", "--config-path", "not-a-launcher-config", "-AUTH_PASSWORD=with spaces", "", "@game-file"];
        var options = Parsed.Launch([.. prefix, "--", .. forwarded]);
        Assert.Equal(forwarded, options.GameArguments);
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