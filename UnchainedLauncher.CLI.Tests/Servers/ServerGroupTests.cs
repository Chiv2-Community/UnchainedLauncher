using System.Diagnostics;
using UnchainedLauncher.CLI.Commands;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using Xunit;

using UnchainedLauncher.CLI.Tests.Configuration.Yaml;
namespace UnchainedLauncher.CLI.Tests.Servers;

[Collection("Installation directory")]
public sealed class ServerGroupTests : IDisposable {
    private readonly string _root = Path.Combine(System.Environment.GetEnvironmentVariable("TMPDIR") ?? Path.GetTempPath(),
        "server-group-" + Guid.NewGuid().ToString("N"));

    private LauncherCommand Parse(string fixture, string command = "server", params string[] extra) {
        var path = YamlTestResources.Write(_root, "server-group/" + fixture);
        return Parsed.Command([command, "--config-path", path, .. extra]);
    }

    private ServerGroupOptions Group() {
        var group = Assert.IsType<ServerGroupOptions>(Parse("servers"));
        foreach (var entry in group.Servers)
            entry.Options.Shared.Assets = new UnchainedLauncher.Core.Services.Mods.ProfileAssetPaths(entry.Options.Shared.SavedDirSuffix, _root);
        return group;
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void DictionaryPreservesOrderSharedSettingsAndIsolatedProfiles() {
        var group = Group();
        Assert.Equal(["courtyard", "arena"], group.Servers.Select(entry => entry.Id));
        Assert.Equal(["courtyard", "arena"], group.Servers.Select(entry => entry.Options.Shared.SavedDirSuffix));
        Assert.All(group.Servers, entry => Assert.Equal(Path.Combine(_root, "game"), entry.Options.Shared.Chivalry2Path));
        Assert.Equal(["Courtyard", "Arena"], group.Servers.Select(entry => entry.Options.ToLaunchOptions().ServerLaunchOptions.Single().Name));
        Assert.Equal(["FFA_Courtyard", "TO_Stronghold"], group.Servers.Select(entry => entry.Options.ToLaunchOptions().ServerLaunchOptions.Single().Map));
        Assert.Equal(7006, group.Servers[1].Options.ToLaunchOptions().ServerLaunchOptions.Single().QueryPort);
        Assert.Equal(2, group.Servers.Select(entry => entry.Options.InstancePaths.Paks).Distinct().Count());
        Assert.Equal(2, group.Servers.Select(entry => entry.Options.InstancePaths.Plugins).Distinct().Count());
    }

    [Fact]
    public void PerServerProfilesAndArgumentsRemainIndependent() {
        var group = Assert.IsType<ServerGroupOptions>(Parse("independent-arguments"));
        Assert.Equal("ArenaProfile", group.Servers[1].Options.Shared.SavedDirSuffix);
        Assert.Equal(["common"], group.Servers[0].Options.GameArguments);
        Assert.Equal(["common", "arena-only"], group.Servers[1].Options.GameArguments);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("singular")]
    [InlineData("singular-with-servers")]
    [InlineData("missing")]
    [InlineData("global-only")]
    [InlineData("null-servers")]
    [InlineData("scalar-servers")]
    [InlineData("list-servers")]
    [InlineData("unsafe-id")]
    [InlineData("case-folded-ids")]
    [InlineData("default-port-collision")]
    [InlineData("zero-port")]
    [InlineData("wrong-map-key")]
    [InlineData("unsafe-suffix")]
    [InlineData("unsafe-dll-option")]
    [InlineData("root-mods")]
    [InlineData("root-suffix")]
    public void InvalidGroupsFailBeforeLaunch(string fixture) => Assert.Throws<ArgumentException>(() => Parse(fixture));

    [Theory]
    [InlineData("singular")]
    [InlineData("singular-with-servers")]
    public void SingularServerIsNotRecognizedByTheServerSchema(string fixture) {
        var error = Assert.Throws<ArgumentException>(() => Parse(fixture));
        Assert.Contains("Invalid YAML configuration or schema", error.Message);
        Assert.Null(typeof(ServerConfiguration).GetProperty("Server"));
        Assert.IsType<ClientOptions>(Parse(fixture, "client"));
        var path = YamlTestResources.Write(_root, "server-group/" + fixture);
        Assert.IsType<ModQueryOptions>(Parsed.Command(["mod-query", "list", "--config-path", path]));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("global-only")]
    [InlineData("empty")]
    [InlineData("null-servers")]
    public void NamedServersAreRequiredEvenWithGlobalSettings(string fixture) {
        var error = Assert.Throws<ArgumentException>(() => Parse(fixture));
        Assert.Contains("servers must contain at least one named server", error.Message);
    }

    [Fact]
    public void OneNamedServerIsStillAGroupAndUsesItsKeyAsTheProfileDefault() {
        var group = Assert.IsType<ServerGroupOptions>(Parse("single"));
        var entry = Assert.Single(group.Servers);
        Assert.Equal("server", entry.Id);
        Assert.Equal("server", entry.Options.Shared.SavedDirSuffix);
        Assert.Equal("FFA_Courtyard", entry.Options.ToLaunchOptions().ServerLaunchOptions.Single().Map);
        var cli = Assert.IsType<ServerOptions>(Parsed.Command(["server", "--chivalry2-path", ".", "--platform", "Steam"]));
        Assert.Equal("UnchainedCLI", cli.Shared.SavedDirSuffix);
        Assert.Equal("FFA_Courtyard", cli.ToLaunchOptions().ServerLaunchOptions.Single().Map);
    }

    [Fact]
    public void PerServerModsDllsRegistriesAndIniDoNotLeakAcrossServers() {
        var group = Assert.IsType<ServerGroupOptions>(Parse("independent-packages"));
        var first = group.Servers[0].Options;
        var second = group.Servers[1].Options;
        Assert.Equal("one", Assert.Single(first.Shared.Core.EnabledReleases).ModuleName);
        Assert.Equal("two", Assert.Single(second.Shared.Core.EnabledReleases).ModuleName);
        Assert.Single(first.Shared.Core.EnabledDlls);
        Assert.Empty(second.Shared.Core.EnabledDlls);
        Assert.Equal(Path.Combine(_root, "one"), Assert.Single(first.Shared.RegistryOptions.Registries).Location);
        Assert.Equal(Path.Combine(_root, "two"), Assert.Single(second.Shared.RegistryOptions.Registries).Location);
        Assert.True(first.Ini.Contains("Game", "/Script/TBL.TBLGameMode", "BotBackfillEnabled"));
        Assert.False(second.Ini.Contains("Game", "/Script/TBL.TBLGameMode", "BotBackfillEnabled"));
    }

    [Fact]
    public void DuplicatePortsAndCaseInsensitiveProfilesAreRejected() {
        var path = YamlTestResources.Write(_root, "server-group/servers");
        File.WriteAllText(path, File.ReadAllText(path).Replace("7007", "7000"));
        Assert.Throws<ArgumentException>(() => Parsed.Command(["server", "--config-path", path]));
        var profiles = YamlTestResources.Write(_root, "server-group/profile-collision", ("FIRST", "SAME"), ("SECOND", "same"));
        Assert.Throws<ArgumentException>(() => Parsed.Command(["server", "--config-path", profiles]));
    }

    [Fact]
    public void ProfilesThatCollideAfterGameHyphenRemovalAreRejected() {
        var path = YamlTestResources.Write(_root, "server-group/profile-collision", ("FIRST", "Host-one"), ("SECOND", "Hostone"));
        Assert.Throws<ArgumentException>(() => Parsed.Command(["server", "--config-path", path]));
    }

    [Fact]
    public void InstanceLeasePreventsConcurrentReuseAndCanBeReacquiredAfterRelease() {
        var paths = Group().Servers[0].Options.InstancePaths;
        using (paths.AcquireLease()) Assert.Throws<IOException>(() => paths.AcquireLease());
        using (paths.AcquireLease()) Assert.True(Directory.Exists(paths.Root));
    }

    [Fact]
    public void NativePakDirectoriesDoNotAddPluginArguments() {
        Assert.All(Group().Servers, entry =>
            Assert.DoesNotContain("--additional-pak-dir", entry.Options.ToLaunchOptions().LaunchArgs));
    }

    [Fact]
    public void CliOverridesAreIgnoredAndUnsafeAuthorizationAppliesToEveryServer() {
        var group = Assert.IsType<ServerGroupOptions>(Parse("servers", "server", "--name", "ignored", "--platform", "invalid",
            "--unsafe-very-dangerous-load-all-dlls"));
        Assert.All(group.Servers, entry => Assert.True(entry.Options.Shared.UnsafeLoadAllDlls));
        Assert.Equal("Courtyard", group.Servers[0].Options.ToLaunchOptions().ServerLaunchOptions.Single().Name);
        Assert.All(Group().Servers, entry => Assert.False(entry.Options.Shared.UnsafeLoadAllDlls));
    }

    [Fact]
    public void ClientAndRegistryQueriesSkipInactiveServersSchema() {
        var path = YamlTestResources.Write(_root, "server-group/inactive");
        Assert.IsType<ClientOptions>(Parsed.Command(["client", "--config-path", path]));
        Assert.IsType<ModQueryOptions>(Parsed.Command(["mod-query", "list", "--config-path", path]));
    }

    private static Process Child(int? exitCode = null) {
        var info = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh") {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        info.ArgumentList.Add(exitCode.HasValue ? $"exit {exitCode}" : OperatingSystem.IsWindows() ? "ping -n 30 127.0.0.1 > nul" : "sleep 30");
        return Process.Start(info)!;
    }

    [Fact]
    public async Task StartupFailureStopsAlreadyLaunchedServers() {
        using var stop = new CancellationTokenSource();
        Task? exited = null;
        var calls = 0;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ServerGroupRunner.RunAsync(Group(), stop,
            (_, _) => {
                if (++calls == 2) throw new InvalidOperationException("launch failed");
                var child = Child();
                exited = child.WaitForExitAsync();
                return Task.FromResult(new LaunchedGame(child));
            }));
        Assert.Equal("launch failed", error.Message);
        await exited!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task GroupCancellationStopsEveryServer() {
        using var stop = new CancellationTokenSource();
        var exits = new List<Task>();
        var order = new List<string>();
        Assert.Equal(0, await ServerGroupRunner.RunAsync(Group(), stop, async (options, _) => {
            order.Add(options.ToLaunchOptions().ServerLaunchOptions.Single().Name);
            var child = Child();
            exits.Add(child.WaitForExitAsync());
            if (exits.Count == 2) stop.CancelAfter(250);
            await Task.Yield();
            return new LaunchedGame(child);
        }).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(["Courtyard", "Arena"], order);
        await Task.WhenAll(exits).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task NaturalExitsReturnFailureWithoutStoppingOtherServersEarly() {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var calls = 0;
        Assert.Equal(7, await ServerGroupRunner.RunAsync(Group(), stop,
            (_, _) => Task.FromResult(new LaunchedGame(Child(++calls == 1 ? 7 : 0)))));
        Assert.Equal(2, calls);
        Assert.False(stop.IsCancellationRequested);
    }
}