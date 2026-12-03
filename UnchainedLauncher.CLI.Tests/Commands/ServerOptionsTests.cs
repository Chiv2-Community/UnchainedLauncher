using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.Services.Mods.Registry;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Commands;

public class ServerOptionsTests {
    private static string[] Args(params string[] extra) =>
        new[] { "server", "--chivalry2-path", ".", "--platform", "Steam" }.Concat(extra).ToArray();

    [Fact]
    public void DefaultsProduceHeadlessServerLaunch() {
        var options = Assert.IsType<ServerOptions>(Parsed.Launch(Args()));
        var server = options.ToLaunchOptions().ServerLaunchOptions.Single();
        Assert.True(server.Headless);
        Assert.True(server.DiscordIntegration.IsNone);
        Assert.False(server.RegisterWithBackend);
        Assert.True(server.DesyncPatch);
        Assert.True(server.UseBackendBanlist);
        Assert.True(System.Net.IPAddress.TryParse(server.LocalIp.IfNone(""), out var address));
        Assert.Equal(System.Net.Sockets.AddressFamily.InterNetwork, address.AddressFamily);
        Assert.Equal(7777, server.GamePort);
        Assert.Equal(7071, server.QueryPort);
        Assert.Equal("FFA_Courtyard", server.Map);
        Assert.StartsWith("TBL -server ", options.ToLaunchOptions().LaunchArgs);
        Assert.Equal("UnchainedCLI", options.ToLaunchOptions().SavedDirSuffix.IfNone(""));
        Assert.Contains(server.ToCLIArgs(), arg => arg.Rendered == "-nullrhi");
        Assert.Contains(server.ToCLIArgs(), arg => arg.Rendered == "--desync-patch");
    }

    [Fact]
    public void RepeatedCoordinatesRegistriesAndActorsAreAccepted() {
        var options = Parsed.Launch(Args("--mod", "org/one:v1.2.3", "org/two:release-tag",
            "--dll", "org/plugin:v2", "--add-registry", "github:owner/repo",
            "local:my registry", "config:registries.json",
            "--server-mod", "/Game/Mods/Test.Test_C", "/Game/Mods/Other.Other_C"));
        Assert.Equal(2, options.Shared.Core.EnabledReleases.Count());
        Assert.Single(options.Shared.Core.EnabledDlls);
        Assert.Equal(3, options.Shared.RegistryOptions.Registries.Count);
        Assert.Equal(2, Assert.IsType<ServerOptions>(options).ToLaunchOptions().ServerLaunchOptions.Single().ServerMods.Count());
        Assert.Equal("v1.2.3", options.Shared.Core.EnabledReleases.First().Version);
        Assert.True(Path.IsPathFullyQualified(options.Shared.RegistryOptions.Registries[1].Location));
    }

    [Fact]
    public void GameArgumentsAreEscapedAndNotParsedAsLauncherOptions() {
        var options = Parsed.Launch(Args("--", "-AUTH_PASSWORD=secret with spaces", "--mod", "game value"));
        Assert.Empty(options.Shared.Core.EnabledReleases);
        Assert.Equal(3, options.GameArguments.Count);
        Assert.Contains("\"-AUTH_PASSWORD=secret with spaces\"", options.ToLaunchOptions().LaunchArgs);
        Assert.Contains("\"game value\"", options.ToLaunchOptions().LaunchArgs);
    }

    [Fact]
    public void ServerFieldsAreMappedToCoreOptions() {
        var options = Parsed.Launch(Args("--name", "Test Server", "--description", "Test MOTD", "--starting-map", "TO_Test",
            "--password", "secret", "--local-ip", "127.0.0.2", "--game-port", "10001", "--ping-port", "10002",
            "--query-port", "10003", "--rcon-port", "10004", "--register", "--no-plugin-update",
            "--allow-unstable-plugin", "--server-browser-backend", "https://example.test", "--saved-dir-suffix", "Test_1"));
        var server = Assert.IsType<ServerOptions>(options).ToLaunchOptions().ServerLaunchOptions.Single();
        Assert.Equal("Test Server", server.Name);
        Assert.Equal("Test MOTD", server.Description);
        Assert.Equal("TO_Test", server.Map);
        Assert.Equal("secret", server.Password.IfNone(""));
        Assert.Equal("127.0.0.2", server.LocalIp.IfNone(""));
        Assert.Equal((10001, 10002, 10003, 10004), (server.GamePort, server.BeaconPort, server.QueryPort, server.RconPort));
        Assert.True(server.RegisterWithBackend);
        Assert.False(options.ToLaunchOptions().CheckForDependencyUpdates);
        Assert.True(options.ToLaunchOptions().AllowUnstablePluginReleases);
    }

    [Theory]
    [InlineData("--mod", "missing-version")]
    [InlineData("--mod", "org/mod:")]
    [InlineData("--dll", "plugin:v1")]
    [InlineData("--platform", "42")]
    [InlineData("--game-port", "0")]
    [InlineData("--game-port", "65536")]
    [InlineData("--query-port", "7777")]
    [InlineData("--saved-dir-suffix", "../profile")]
    [InlineData("--local-ip", "not-an-ip")]
    [InlineData("--server-browser-backend", "file:///server")]
    [InlineData("--add-registry", "github:bad")]
    [InlineData("--add-registry", "http:unsupported")]
    [InlineData("--name", " ")]
    [InlineData("--starting-map", " ")]
    [InlineData("--headless", "yes")]
    [InlineData("--censor-mode", "invalid")]
    [InlineData("--discord-mention-admins", "maybe")]
    [InlineData("--discord-admin-channel-id", "123")]
    [InlineData("--discord-bot-token", "token")]
    [InlineData("--discord-admin-role-id", "456")]
    [InlineData("--censor-mode", "99")]
    public void RejectsInvalidValues(string key, string value) {
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args(key, value)));
    }

    [Fact]
    public void RejectsMissingRequiredOptionsAndUnknownFlags() {
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["server"]));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["server", "--chivalry2-path", "."]));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args("--typo")));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args("--starting-map")));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args("--map", "TO_Test")));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args("--register=true")));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["client"]));
    }

    [Fact]
    public void RejectsConflictingModVersionsAndDuplicateScalarOptions() {
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args("--mod", "org/mod:v1", "org/mod:v2")));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args("--starting-map", "one", "--starting-map", "two")));
    }

    [Fact]
    public void GitHubRegistryCreatesCoreImplementation() {
        var registry = Assert.IsType<GithubModRegistry>(RegistrySpec.Parse("github:owner/repo").Create());
        Assert.Equal("owner", registry.Organization);
        Assert.Equal("repo", registry.RepoName);
    }

    [Fact]
    public void ExtendedServerArgumentsAreMappedToCore() {
        var options = Parsed.Launch(Args("--headless=false", "--no-desync-patch",
            "--censor-mode=standard", "--discord-bot-token=token",
            "--discord-general-channel-id=123", "--discord-mention-admins=false"));
        var server = Assert.IsType<ServerOptions>(options).ToLaunchOptions().ServerLaunchOptions.Single();
        Assert.False(server.Headless);
        Assert.False(server.DesyncPatch);
        Assert.True(server.UseBackendBanlist);
        Assert.Equal(Core.Services.Processes.Chivalry.CensorArg.Standard, server.CensorMode);
        Assert.Null(server.FFATimeLimit);
        Assert.Null(server.PlayerBotCount);
        Assert.True(server.DiscordIntegration.IsSome);
        Assert.Contains("--discord-mention-admins false", server.ToCLIArgs().Select(arg => arg.Rendered));
        Assert.DoesNotContain("-nullrhi", server.ToCLIArgs().Select(arg => arg.Rendered));
        Assert.DoesNotContain("--desync-patch", server.ToCLIArgs().Select(arg => arg.Rendered));
    }

    [Theory]
    [InlineData("--headless=false")]
    [InlineData("--headless", "false")]
    public void RenderingRequiresExplicitlyDisablingDesyncPatch(params string[] arguments) {
        var error = Assert.Throws<ArgumentException>(() => Parsed.Launch(Args(arguments)));
        Assert.Contains("headless", error.Message);
        Assert.Contains("--no-desync-patch", error.Message);
        Assert.DoesNotContain("YAML", error.Message);
        var options = Parsed.Launch(Args(arguments.Concat(["--no-desync-patch"]).ToArray()));
        var server = Assert.IsType<ServerOptions>(options).ToLaunchOptions().ServerLaunchOptions.Single();
        Assert.False(server.Headless);
        Assert.False(server.DesyncPatch);
        Assert.True(server.UseBackendBanlist);
        Assert.DoesNotContain("-nullrhi", server.ToCLIArgs().Select(arg => arg.Rendered));
        Assert.DoesNotContain("--desync-patch", server.ToCLIArgs().Select(arg => arg.Rendered));
        Assert.True(options.ToLaunchOptions().ServerLaunchOptions.IsSome);
    }

    [Fact]
    public void DefaultEnabledServerFlagsCanBeDisabledOnCommandLine() {
        var options = Parsed.Launch(Args("--no-desync-patch", "--no-backend-banlist"));
        Assert.False(Assert.IsType<ServerOptions>(options).ToLaunchOptions().ServerLaunchOptions.Single().DesyncPatch);
        Assert.False(Assert.IsType<ServerOptions>(options).ToLaunchOptions().ServerLaunchOptions.Single().UseBackendBanlist);
    }

    [Fact]
    public void ClientLaunchDoesNotApplyServerDesyncCompatibilityPolicy() {
        var options = Assert.IsType<ClientOptions>(Parsed.Launch([
            "client", "--chivalry2-path", ".", "--platform", "Steam"
        ]));
        var launch = options.ToLaunchOptions();
        Assert.True(launch.ServerLaunchOptions.IsNone);
        Assert.Equal("TBL --attach-stdio --no-spawn-console", launch.LaunchArgs);
    }

    [Theory]
    [InlineData("--no-desync-patch=false")]
    [InlineData("--no-backend-banlist=true")]
    [InlineData("--desync-patch")]
    [InlineData("--use-backend-banlist")]
    public void DisableOptionsAreValueLessFlags(string flag) {
        Assert.Throws<ArgumentException>(() => Parsed.Launch(Args(flag)));
    }
}