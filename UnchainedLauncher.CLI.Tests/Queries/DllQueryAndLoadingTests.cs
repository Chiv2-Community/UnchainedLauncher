using UnchainedLauncher.CLI.Commands;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using Xunit;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.CLI.Tests.Queries;

public sealed class DllQueryAndLoadingTests : IDisposable {
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dll-query-" + Guid.NewGuid().ToString("N"));
    public DllQueryAndLoadingTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public void UnsafePermissionIsExplicitAndHiddenFromGeneratedHelp(string command) {
        string[] args = [command, "--chivalry2-path", ".", "--platform", "Steam"];
        Assert.False(Parsed.Launch(args).Shared.UnsafeLoadAllDlls);
        Assert.True(Parsed.Launch([.. args, UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        Assert.False(Parsed.Launch([.. args, "--", UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        var help = Parsed.Help([command, "--help"]);
        Assert.DoesNotContain(UnsafeDllLoading.FlagName, help);
    }

    [Fact]
    public void UnsafePermissionSurvivesAuthoritativeYamlOnlyWhenExplicitlyOnCommandLine() {
        var path = Path.Combine(_directory, "launch.yaml");
        File.WriteAllText(path, "chiv2-path: .\nplatform: Steam\n");
        Assert.False(Parsed.Launch(["client", "--config-path", path]).Shared.UnsafeLoadAllDlls);
        Assert.True(Parsed.Launch(["client", "--config-path", path, UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        Assert.True(Parsed.Launch(["client", UnsafeDllLoading.FlagName, "--config-path=" + path]).Shared.UnsafeLoadAllDlls);
        Assert.False(Parsed.Launch(["client", "--config-path", path, "--unknown", UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        Assert.False(Parsed.Launch(["client", "--config-path", path, "--name=" + UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        Assert.False(Parsed.Launch(["client", "--config-path", path, "--", UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        Assert.False(Parsed.Launch(["client", "--config-path", path, "--saved-dir-suffix", UnsafeDllLoading.FlagName]).Shared.UnsafeLoadAllDlls);
        File.AppendAllText(path, "unsafe-very-dangerous-load-all-dlls: true\n");
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["client", "--config-path", path]));
    }

    [Fact]
    public void OptionValueIsNotAPermissionToken() {
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam", "--name", UnsafeDllLoading.FlagName]));
        var server = Assert.IsType<ServerOptions>(Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam", "--name=" + UnsafeDllLoading.FlagName]));
        Assert.Equal(UnsafeDllLoading.FlagName, server.ToLaunchOptions().ServerLaunchOptions.Single().Name);
        Assert.False(server.Shared.UnsafeLoadAllDlls);
    }

    [Theory]
    [InlineData("--unsafe-very-dangerous-load-all-dlls=true")]
    [InlineData("--unsafe-very-dangerous-load-all-dlls=false")]
    public void PermissionIsAValueLessFlagEvenWhenYamlIgnoresOtherArguments(string flag) {
        var path = Path.Combine(_directory, "launch.yaml");
        File.WriteAllText(path, "chiv2-path: .\nplatform: Steam\n");
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["server", "--config-path", path, flag]));
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam", flag]));
    }

    [Fact]
    public void DuplicatePermissionAndQueryPermissionAreRejected() {
        Assert.Throws<ArgumentException>(() => Parsed.Launch(["client", "--chivalry2-path", ".", "--platform", "Steam", UnsafeDllLoading.FlagName, UnsafeDllLoading.FlagName]));
        Assert.Throws<ArgumentException>(() => Parsed.Command(["dll-query", "list", UnsafeDllLoading.FlagName]));
    }

    private const string Info = """
        {"repo_url":"https://github.com/org/plugin","name":"Example plugin","description":"Native plugin","authors":["Author"],"plugin_dependencies":[{"repo_url":"https://github.com/org/native","version":">=1.0.0"}],"mod_dependencies":[{"repo_url":"https://github.com/org/pak","version":"^1.0.0"}]}
        """;

    private LocalModRegistry Registry() {
        var packages = Path.Combine(_directory, "dll_db", "packages", "org");
        Directory.CreateDirectory(packages);
        string Release(string tag, int day) => $$"""
            {"tag":"{{tag}}","hash":"{{new string('a', 64)}}","dll_file_name":"Example.dll","download_url":"https://example.test/Example.dll","size":12345,"release_date":"2026-01-0{{day}}T00:00:00Z","info":{{Info}},"release_notes_markdown":"Notes"}
            """;
        File.WriteAllText(Path.Combine(packages, "plugin.json"), $$"""
            {"latest_release_info":{{Info}},"releases":[{{Release("v1.0.0", 1)}},{{Release("v2.0.0", 2)}},{{Release("v3.0.0-rc.1", 3)}}]}
            """);
        return new LocalModRegistry(_directory);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("get")]
    [InlineData("versions")]
    public void DllQueryHelpOmitsLaunchPermission(string operation) {
        var help = Parsed.Help(["dll-query", operation, "--help"]);
        Assert.DoesNotContain(UnsafeDllLoading.FlagName, help);
        Assert.Contains("--add-registry", help);
    }

    [Fact]
    public async Task DllQueryReadsExistingSchemaAndShowsIndependentDependencyKinds() {
        var local = Registry();
        var registry = new AggregateModRegistry(local, local);
        var list = Assert.IsType<ModQueryOptions>(Parsed.Command(["dll-query", "list"]));
        Assert.Equal(RegistryPackageKind.Dll, list.Kind);
        var output = new StringWriter();
        Assert.Equal(0, await DllQuery.RunAsync(list, registry, output, new StringWriter(), CancellationToken.None));
        Assert.Contains("org/plugin\tExample plugin\tv2.0.0", output.ToString());
        var detail = Assert.IsType<ModQueryOptions>(Parsed.Command(["dll-query", "get", "org/plugin", "--version", "v1.0.0"]));
        output = new StringWriter();
        Assert.Equal(0, await DllQuery.RunAsync(detail, registry, output, new StringWriter(), CancellationToken.None));
        foreach (var expected in new[] { "Version: v1.0.0", "Target: shared", "DLL file: Example.dll", "Hash (SHA-256): " + new string('a', 64), "Size: 12345 bytes", "org/native: >=1.0.0", "org/pak: ^1.0.0", "Release notes: Notes" })
            Assert.Contains(expected, output.ToString());
        var versions = Assert.IsType<ModQueryOptions>(Parsed.Command(["dll-query", "versions", "org/plugin"]));
        output = new StringWriter();
        Assert.Equal(0, await DllQuery.RunAsync(versions, registry, output, new StringWriter(), CancellationToken.None));
        Assert.Equal(new[] { "v3.0.0-rc.1", "v2.0.0", "v1.0.0" }, output.ToString()
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split('\t')[0]));
    }

    [Fact]
    public async Task MissingAndMalformedDllMetadataAreReportedWithoutLoadingAnything() {
        var registry = new AggregateModRegistry(Registry());
        var query = Assert.IsType<ModQueryOptions>(Parsed.Command(["dll-query", "get", "org/missing"]));
        Assert.Equal(1, await DllQuery.RunAsync(query, registry, new StringWriter(), new StringWriter(), CancellationToken.None));
        File.WriteAllText(Path.Combine(_directory, "dll_db", "packages", "org", "plugin.json"), "{}");
        var errors = new StringWriter();
        Assert.Equal(1, await DllQuery.RunAsync(query, registry, new StringWriter(), errors, CancellationToken.None));
        Assert.NotEmpty(errors.ToString());
    }

    [Fact]
    public void DllQueryUsesConfiguredRegistriesAndQueryYamlCannotGrantUnsafePermission() {
        Registry();
        var path = Path.Combine(_directory, "query.yaml");
        File.WriteAllText(path, "mod-setup: {registries: ['local:.']}\n");
        var query = Assert.IsType<ModQueryOptions>(Parsed.Command(["dll-query", "get", "org/plugin", "--config-path", path, "--version", "v1.0.0"]));
        Assert.Equal(RegistryPackageKind.Dll, query.Kind);
        Assert.Equal(_directory, Assert.Single(query.RegistryOptions.Registries).Location.TrimEnd(Path.DirectorySeparatorChar));
        Assert.Equal("v1.0.0", query.Version);
        Assert.Equal(2, query.RegistryOptions.CreateRegistry().ModRegistries.Count);
        File.AppendAllText(path, "unsafe-very-dangerous-load-all-dlls: true\n");
        Assert.Throws<ArgumentException>(() => Parsed.Command(["dll-query", "list", "--config-path", path]));
    }

    [Fact]
    public async Task QueryReportsMissingHistoricalMetadataWithoutBorrowingTheLatest() {
        var (historical, _, registry) = HistoricalCatalog(_directory, server: false);
        var query = Assert.IsType<ModQueryOptions>(Parsed.Command(
            ["dll-query", "get", historical.Id, "--version", historical.Tag!]));
        var output = new StringWriter();
        Assert.Equal(0, await DllQuery.RunAsync(query, registry, output, new StringWriter(), CancellationToken.None));
        Assert.Contains("Metadata unavailable for this historical release.", output.ToString());
        Assert.Contains("Plugin dependencies (0)", output.ToString());
        Assert.Contains("DLL file: UnchainedPlugin.dll", output.ToString());
    }
}