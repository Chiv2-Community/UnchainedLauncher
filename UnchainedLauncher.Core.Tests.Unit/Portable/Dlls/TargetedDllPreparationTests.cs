using LanguageExt;
using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;
using DllManager = UnchainedLauncher.Core.Services.Dlls.TargetedDllPlanner;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class TargetedDllPreparationTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReusingPreparerReadsOnlyTheCurrentOptionsAndDoesNotPersistSelection(bool server) {
        var root = Path.Combine(Path.GetTempPath(), "dll-options-" + Guid.NewGuid().ToString("N"));
        try {
            var core = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var first = Release("org/first", target: server ? "server" : "client") with { DllFileName = "first.dll" };
            var second = Release("org/second", target: server ? "server" : "client") with { DllFileName = "second.dll" };
            foreach (var release in new[] { core, first, second }) {
                var package = Path.Combine(root, "registry", "dll_db", "packages", release.Organization);
                Directory.CreateDirectory(package);
                File.WriteAllText(Path.Combine(package, release.Name + ".json"), SerializePackage(release));
            }
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var assets = new ProfileAssetPaths("Options", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            var guiSelection = Path.Combine(root, FilePaths.DllManagerConfigPath);
            Directory.CreateDirectory(Path.GetDirectoryName(guiSelection)!);
            const string savedSelection = "{\"org/unrequested\":\"9.0.0\"}";
            File.WriteAllText(guiSelection, savedSelection);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var preparer = DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins,
                client: http, cacheDirectory: assets.DllCache);
            var options = TestLaunch.Server with { EnabledDlls = [new("org", first.Name, "v1.0.0")] };
            if (!server) options = options with { ServerLaunchOptions = default };
            var preparedFirst = (await preparer.PrepareLaunch(options)).IfNone(options);
            Assert.NotNull(preparedFirst.PreparedDlls);
            Assert.Null(options.PreparedDlls);
            Assert.Equal(new[] { core.Id, first.Id }, preparedFirst.PreparedDlls!.EnabledSelections.Keys);
            var changed = options with { EnabledDlls = [new("org", second.Name, "v1.0.0")] };
            var preparedSecond = (await preparer.PrepareLaunch(changed)).IfNone(changed);
            Assert.NotNull(preparedSecond.PreparedDlls);
            Assert.NotSame(preparedFirst.PreparedDlls, preparedSecond.PreparedDlls);
            Assert.Equal(new[] { core.Id, second.Id }, preparedSecond.PreparedDlls!.EnabledSelections.Keys);
            var paths = new DllInjector(preparedSecond.PreparedDlls).GetProtonDlls(server);
            Assert.Equal(new[] { core.EffectiveFileName, second.EffectiveFileName }, paths.Select(dll => Path.GetFileName(dll.Path)));
            Assert.Equal(JsonHelpers.Serialize(changed), JsonHelpers.Serialize(preparedSecond));
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(changed),
                System.Text.Json.JsonSerializer.Serialize(preparedSecond));
            Assert.Equal(savedSelection, File.ReadAllText(guiSelection));
            Assert.Empty(mods.EnabledModReleaseCoordinates);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    public async Task ApprovedFilesAreRevalidatedAndHandlesAreReleasedAtBothInjectionBoundaries(string change) {
        var root = Path.Combine(Path.GetTempPath(), "dll-approved-" + Guid.NewGuid().ToString("N"));
        try {
            var (historical, _, registry) = HistoricalCatalog(root, false);
            var assets = new ProfileAssetPaths("Approved", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var options = TestLaunch.Server with {
                ServerLaunchOptions = default,
                EnabledDlls = [new(historical.Organization, historical.Name, historical.Tag!)]
            };
            var prepared = (await DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins,
                client: http, cacheDirectory: assets.DllCache).PrepareLaunch(options)).IfNone(options);
            var manager = Assert.IsType<UnchainedLauncher.Core.Services.Dlls.DllManager>(prepared.PreparedDlls);
            var injector = new DllInjector(manager);
            var path = Assert.Single(injector.GetProtonDlls()).Path;
            var files = manager.OpenForInjection();
            try {
                Assert.Equal(path, Assert.Single(files).Path);
                if (OperatingSystem.IsWindows())
                    Assert.Throws<IOException>(() => File.Open(path, FileMode.Open, FileAccess.Write).Dispose());
            }
            finally { foreach (var file in files) file.Dispose(); }
            // Descriptor generation closed its handles; native injection owns fresh ones.
            if (change == "missing") File.Delete(path);
            else File.WriteAllBytes(path, [3, 2, 1]);
            if (change == "missing") Assert.Throws<FileNotFoundException>(() => injector.GetProtonDlls());
            else Assert.Throws<InvalidDataException>(() => injector.GetProtonDlls());
            Assert.False(injector.Inject(new System.Diagnostics.Process()));
            if (File.Exists(path)) {
                using var released = File.Open(path, FileMode.Open, FileAccess.Write, FileShare.None);
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancelledPreparationDoesNotProduceApprovalsOrDownload() {
        var root = Path.Combine(Path.GetTempPath(), "dll-cancelled-" + Guid.NewGuid().ToString("N"));
        try {
            var (_, _, registry) = HistoricalCatalog(root, false);
            var assets = new ProfileAssetPaths("Cancelled", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            var handler = new DownloadHandler([1, 2, 3]);
            using var http = new HttpClient(handler);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            var options = TestLaunch.Server;
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins, stop.Token,
                    http, assets.DllCache).PrepareLaunch(options));
            Assert.Null(options.PreparedDlls);
            Assert.Equal(0, handler.Requests);
            Assert.False(Directory.Exists(assets.DllCache));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void PathOnlyInjectorCannotSupplyApprovedProtonDescriptors() {
        var injector = new DllInjector(Path.GetTempPath());
        Assert.Throws<InvalidOperationException>(() => injector.GetProtonDlls());
        Assert.False(injector.Inject(new System.Diagnostics.Process()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalMetadataStaysAbsentThroughCatalogSelectionAndPreparation(bool server) {
        var root = Path.Combine(Path.GetTempPath(), "dll-canonical-" + Guid.NewGuid().ToString("N"));
        try {
            var (historical, current, registry) = HistoricalCatalog(root, server);
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.Empty(catalog.Errors);
            var package = Assert.Single(catalog.Packages);
            Assert.Same(package.Releases.Single(r => r.Version == current.Version).Info, package.LatestReleaseInfo);
            var registered = package.Releases.Single(r => r.Version == historical.Version);
            var selected = Assert.Single(DllManager.Resolve(catalog.Packages,
                [new(historical.Organization, historical.Name, historical.Tag!)], server, false));
            Assert.Same(registered, selected);
            Assert.Null(selected.Info);
            Assert.Null(selected.ReleaseDate);
            Assert.Null(selected.DllFileName);
            var assets = new ProfileAssetPaths("Historical", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var preparer = DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins,
                client: http, cacheDirectory: assets.DllCache);
            var options = TestLaunch.Server with {
                EnabledDlls = [new(historical.Organization, historical.Name, historical.Tag!)]
            };
            if (!server) options = options with { ServerLaunchOptions = default };
            var prepared = (await preparer.PrepareLaunch(options)).IfNone(options);
            Assert.NotNull(prepared.PreparedDlls);
            Assert.Null(options.PreparedDlls);
            Assert.True(MatchesFile(Assert.Single(new DllInjector(prepared.PreparedDlls!).GetProtonDlls(server)).Path, historical));
            Assert.Empty(mods.EnabledModReleaseCoordinates);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanonicalCatalogMergesEquivalentSourcesAndRejectsConflictingApprovals(bool conflict) {
        var root = Path.Combine(Path.GetTempPath(), "dll-catalog-conflict-" + Guid.NewGuid().ToString("N"));
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin");
            var registries = new List<IModRegistry>();
            foreach (var source in new[] { "first", "second" }) {
                var path = Path.Combine(root, source);
                var directory = Path.Combine(path, "dll_db", "packages", release.Organization);
                Directory.CreateDirectory(directory);
                var record = source == "second" && conflict ? release with { Size = release.Size + 1 } : release;
                File.WriteAllText(Path.Combine(directory, release.Name + ".json"), SerializePackage(record));
                registries.Add(new LocalModRegistry(path));
            }
            var registry = new AggregateModRegistry(registries.ToArray());
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.Single(Assert.Single(catalog.Packages).Releases);
            if (conflict) {
                Assert.Contains("Conflicting DLL registry records", Assert.Single(catalog.Errors));
                var assets = new ProfileAssetPaths("Conflict", root);
                var mods = new ModManager(registry, assets.CreatePakDir(root), []);
                var session = DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins, cacheDirectory: assets.DllCache);
                var options = new LaunchOptions([], default, "", true, false, default, default);
                await Assert.ThrowsAsync<InvalidOperationException>(() => session.PrepareLaunch(options));
                Assert.False(Directory.Exists(assets.Plugins));
                Assert.False(Directory.Exists(assets.DllCache));
            }
            else Assert.Empty(catalog.Errors);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanonicalDeprecatedPakDependenciesRetainModernEmptyOverride(bool modernOverride) {
        var root = Path.Combine(Path.GetTempPath(), "dll-deprecated-" + Guid.NewGuid().ToString("N"));
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin");
            release = release with {
                Info = release.Info! with {
                    Dependencies = [new("https://github.com/org/missing", "1.0.0")],
                    ModDependencies = modernOverride ? [] : null
                }
            };
            var directory = Path.Combine(root, "registry", "dll_db", "packages", release.Organization);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, release.Name + ".json"), SerializePackage(release));
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.Empty(catalog.Errors);
            var registered = Assert.Single(Assert.Single(catalog.Packages).Releases);
            Assert.Equal(modernOverride ? 0 : 1, registered.Info!.RequiredMods.Count);
            Assert.NotNull(registered.Info.Dependencies);
            var assets = new ProfileAssetPaths("Deprecated", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var session = DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins, client: http, cacheDirectory: assets.DllCache);
            var options = new LaunchOptions([], default, "", true, false, default, default);
            if (modernOverride) Assert.True((await session.PrepareLaunch(options)).IsSome);
            else {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.PrepareLaunch(options));
                Assert.Contains("DLL pak dependency unavailable", error.Message);
                Assert.False(Directory.Exists(assets.Plugins));
            }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(">=v1.0.0,<2.0.0")]
    [InlineData("^v1.0.0")]
    [InlineData(" >=v1.0.0 , <v2.0.0 ")]
    [InlineData(">=1.0.0,<2.0.0")]
    [InlineData("^1.0.0")]
    [InlineData("v1.0.0")]
    [InlineData("==v1.0.0")]
    [InlineData("!=v2.0.0")]
    public async Task RegisteredLocalPackagesUseTheSameDependencyGrammarDuringPreparation(string requirement) {
        var root = Path.Combine(Path.GetTempPath(),
            "dll-registered-range-" + Guid.NewGuid().ToString("N"));
        try {
            var core = Release("Chiv2-Community/UnchainedPlugin", dependencies: [new Dependency("https://github.com/org/dependency", requirement)])
                with { DllFileName = "UnchainedPlugin.dll" };
            var dependency = Release("org/dependency") with { DllFileName = "dependency.dll" };
            var newer = dependency with { Tag = "v2.0.0", Version = "2.0.0" };
            foreach (var package in new[] { Package(core), Package(dependency, newer) }) {
                var id = package.Identifier;
                var directory = Path.Combine(root, "registry", "dll_db", "packages", id.Org);
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, id.ModuleName + ".json"), SerializePackage(package));
            }
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.Empty(catalog.Errors);
            Assert.Equal(2, catalog.Packages.Count);
            var resolved = DllManager.Resolve(catalog.Packages, [], false, false);
            Assert.Equal(new[] { dependency.Id, core.Id }, resolved.Select(r => r.Id));
            Assert.All(resolved, r => Assert.Equal("v1.0.0", r.Tag));
            var assets = new ProfileAssetPaths("Range", root);
            foreach (var release in new[] { core, dependency }) {
                var cache = Path.Combine(assets.DllCache, release.Sha256, release.DllFileName!);
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                File.WriteAllBytes(cache, [1, 2, 3]);
            }
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            var preparer = DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins, cacheDirectory: assets.DllCache);
            var options = new LaunchOptions([], Option<string>.None, "", false, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            var prepared = (await preparer.PrepareLaunch(options)).IfNone(options);
            Assert.NotNull(prepared.PreparedDlls);
            var injector = new DllInjector(prepared.PreparedDlls!);
            Assert.Equal(2, injector.GetProtonDlls().Count);
            if (OperatingSystem.IsWindows())
                Assert.Equal(2, Directory.GetFiles(assets.Plugins, "*.dll", SearchOption.AllDirectories).Length);
            Assert.All(injector.GetProtonDlls(), dll => {
                Assert.Equal(3, dll.Size);
                Assert.Equal(core.Sha256, dll.Sha256, ignoreCase: true);
            });
            foreach (var file in injector.GetProtonDlls().Select(dll => dll.Path))
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(file));
            using var inventory = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(assets.Plugins, "dll_manager.json")));
            Assert.Equal(new[] { dependency.Info!.RepoUrl, core.Info!.RepoUrl },
                inventory.RootElement.EnumerateArray().Select(item => item.GetProperty("Repository").GetString()));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("^vv1.0.0")]
    [InlineData(">=v1.0,<2.0.0")]
    [InlineData(">=v01.0.0")]
    [InlineData(">=V1.0.0")]
    [InlineData("=v1.0.0")]
    [InlineData(">=v1.0.0,garbage")]
    [InlineData(">=v1.0.0,")]
    public async Task MalformedRegisteredRequirementsFailBeforePreparationMutatesPlugins(string requirement) {
        var root = Path.Combine(Path.GetTempPath(),
            "dll-invalid-range-" + Guid.NewGuid().ToString("N"));
        try {
            var core = Release("Chiv2-Community/UnchainedPlugin", dependencies: [new Dependency("https://github.com/org/dependency", requirement)]);
            var directory = Path.Combine(root, "registry", "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "UnchainedPlugin.json"), SerializePackage(core));
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.NotEmpty(catalog.Errors);
            var assets = new ProfileAssetPaths("Invalid", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            var session = DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins, cacheDirectory: assets.DllCache);
            var options = new LaunchOptions([], Option<string>.None, "", false, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => session.PrepareLaunch(options));
            Assert.Contains("DLL registry loading failed", error.Message);
            Assert.False(Directory.Exists(assets.Plugins));
            Assert.False(Directory.Exists(assets.DllCache));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingFilesRequireRegistryHashAndSizeAndInventoryRecordsApprovedSelection(bool legacyCli) {
        var root = Path.Combine(Path.GetTempPath(), "dll-manager-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var packagePath = Path.Combine(root, "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(release));
            var registry = new AggregateModRegistry(new LocalModRegistry(root));
            var mods = new ModManager(registry, new PakDir(root, []), []);
            var plugins = Path.Combine(root, "Plugins");
            Directory.CreateDirectory(plugins);
            var preparer = DllLaunchPreparer.ForTargets(registry, mods, plugins);
            var options = new LaunchOptions([], Option<string>.None, "", false, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            var plugin = legacyCli
                ? Path.Combine(plugins, ".dll-managed", release.Sha256, "UnchainedPlugin.dll")
                : Path.Combine(plugins, "Managed", "Chiv2-Community", "UnchainedPlugin", release.Sha256, "UnchainedPlugin.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(plugin)!);
            await File.WriteAllBytesAsync(plugin, [1, 2, 3]);
            var prepared = (await preparer.PrepareLaunch(options)).IfNone(options);
            Assert.NotNull(prepared.PreparedDlls);
            var injector = new DllInjector(prepared.PreparedDlls!);
            plugin = Assert.Single(injector.GetProtonDlls()).Path;
            if (OperatingSystem.IsWindows())
                Assert.Equal(plugin, Assert.Single(Directory.GetFiles(plugins, "*.dll", SearchOption.AllDirectories)));
            Assert.Contains(release.Sha256, await File.ReadAllTextAsync(Path.Combine(plugins, "dll_manager.json")));
            if (OperatingSystem.IsWindows())
                Assert.Equal(Path.Combine(plugins, "Managed", "Chiv2-Community", "UnchainedPlugin", "UnchainedPlugin.dll"), plugin);
            else Assert.Contains(Path.Combine(".cache", "dlls"), plugin);
            await File.WriteAllBytesAsync(plugin, [3, 2, 1]);
            Assert.Throws<InvalidDataException>(() => injector.GetProtonDlls());
            Assert.False(MatchesFile(plugin, release));
            Assert.False(injector.Inject(new System.Diagnostics.Process()));
            await File.WriteAllBytesAsync(Path.Combine(root, ".cache", "dlls", release.Sha256.ToLowerInvariant(), release.EffectiveFileName), [3, 2, 1]);
            await Assert.ThrowsAsync<InvalidOperationException>(() => preparer.PrepareLaunch(options));
            Assert.False(injector.Inject(new System.Diagnostics.Process()));
            Assert.Equal(new byte[] { 3, 2, 1 }, await File.ReadAllBytesAsync(plugin));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"latest_release_info\":null,\"releases\":[]}")]
    [InlineData("{\"latest_release_info\":{},\"releases\":null}")]
    public async Task InvalidNullMetadataIsReportedAsCatalogError(string package) {
        var root = Path.Combine(Path.GetTempPath(), "dll-catalog-" + Guid.NewGuid().ToString("N"));
        try {
            var directory = Path.Combine(root, "dll_db", "packages", "org");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "plugin.json"), package);
            var catalog = await DllCatalog.ReadAsync(new AggregateModRegistry(new LocalModRegistry(root)), CancellationToken.None);
            Assert.Single(catalog.Errors);
            Assert.Empty(catalog.Packages);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SwitchingVersionsInjectsOnlySelectedDllAndReusesExternalCache() {
        var root = Path.Combine(Path.GetTempPath(), "dll-switch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var plugins = Path.Combine(root, "Plugins");
            var rc3 = Release("Chiv2-Community/UnchainedPlugin", "v1.0.0-RC3") with { DllFileName = "UnchainedPlugin.dll" };
            var rc2 = rc3 with { Tag = "v1.0.0-RC2", Version = "1.0.0-RC2", Sha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 4, 5, 6 })).ToLowerInvariant() };
            var oldManagedPath = Path.Combine(plugins, ".dll-managed", rc2.Sha256.ToLowerInvariant(), rc2.EffectiveFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(oldManagedPath)!);
            await File.WriteAllBytesAsync(oldManagedPath, [4, 5, 6]);
            var packagePath = Path.Combine(root, "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(rc3, rc2));
            var registry = new AggregateModRegistry(new LocalModRegistry(root));
            var mods = new ModManager(registry, new PakDir(root, []), []);
            var options = new LaunchOptions([], Option<string>.None, "", true, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            foreach (var (release, bytes, download) in new[] {
                (rc3, new byte[] { 1, 2, 3 }, true),
                (rc2, new byte[] { 4, 5, 6 }, true),
                (rc3, Array.Empty<byte>(), false)
            }) {
                using var client = new HttpClient(new DownloadHandler(bytes));
                var preparer = DllLaunchPreparer.ForTargets(registry, mods, plugins, client: client);
                var launch = download ? options : new LaunchOptions([], Option<string>.None, "", false, false, Option<string>.None, Option<ServerLaunchOptions>.None);
                launch = launch with { EnabledDlls = [new("Chiv2-Community", "UnchainedPlugin", release.Tag!)] };
                var prepared = (await preparer.PrepareLaunch(launch)).IfNone(launch);
                Assert.NotNull(prepared.PreparedDlls);
                var active = Assert.Single(new DllInjector(prepared.PreparedDlls!).GetProtonDlls()).Path;
                if (OperatingSystem.IsWindows())
                    Assert.Equal(active, Assert.Single(Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories)));
                Assert.True(MatchesFile(active, release));
                Assert.False(Directory.Exists(Path.Combine(plugins, ".cache")));
            }
            Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(root, ".cache"), "*.dll", SearchOption.AllDirectories).Count());
            Assert.Equal(OperatingSystem.IsLinux(), File.Exists(oldManagedPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PakDependenciesAreEnabledOrRejectedWhenExistingSelectionConflicts(bool conflict) {
        var root = Path.Combine(Path.GetTempPath(), "dll-pak-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var registryRoot = Path.Combine(root, "registry");
            var plugins = Path.Combine(root, "plugins");
            Directory.CreateDirectory(plugins);
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            release = release with { Info = release.Info! with { ModDependencies = [new Dependency("https://github.com/org/mod", "<2.0.0")] } };
            var packagePath = Path.Combine(registryRoot, "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(release));
            var info = new ModInfo("https://github.com/org/mod", "test", "test", null, null, [], ["test"], []);
            var pakReleases = new[] { "v1.0.0", "v2.0.0" }.Select(tag => new Release(tag, "hash", "mod.pak", DateTime.UtcNow,
                info, new UnchainedLauncher.UnrealModScanner.JsonModels.AssetCollections([], [], [], [], []), null)).ToList();
            var metadata = Path.Combine(registryRoot, "org", "mod");
            Directory.CreateDirectory(metadata);
            File.WriteAllText(Path.Combine(metadata, "mod.json"), JsonHelpers.Serialize(new Mod(info, pakReleases)));
            var managed = Path.Combine(plugins, "Managed", "Chiv2-Community", "UnchainedPlugin", "UnchainedPlugin.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(managed)!);
            await File.WriteAllBytesAsync(managed, [1, 2, 3]);
            var registry = new AggregateModRegistry(new LocalModRegistry(registryRoot));
            var mods = new ModManager(registry, new PakDir(root, []), conflict ? [new ReleaseCoordinates("org", "mod", "v2.0.0")] : []);
            var manager = DllLaunchPreparer.ForTargets(registry, mods, plugins);
            var options = new LaunchOptions([], Option<string>.None, "", false, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            if (conflict) await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareLaunch(options));
            else {
                Assert.True((await manager.PrepareLaunch(options)).IsSome);
                Assert.Contains(new ReleaseCoordinates("org", "mod", "v1.0.0"), mods.EnabledModReleaseCoordinates);
                Assert.True((await manager.PrepareLaunch(options)).IsSome); // Already enabled is not an error.
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadsAreVerifiedBeforePublicationAndUnknownRootFilesArePreserved(bool valid) {
        var root = Path.Combine(Path.GetTempPath(), "dll-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var packagePath = Path.Combine(root, "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(release));
            var plugins = Path.Combine(root, "Plugins");
            Directory.CreateDirectory(plugins);
            var legacy = Path.Combine(plugins, "UnchainedPlugin.dll");
            await File.WriteAllBytesAsync(legacy, [9, 9, 9]);
            var registry = new AggregateModRegistry(new LocalModRegistry(root));
            var mods = new ModManager(registry, new PakDir(root, []), []);
            using var client = new HttpClient(new DownloadHandler(valid ? [1, 2, 3] : [3, 2, 1]));
            var manager = DllLaunchPreparer.ForTargets(registry, mods, plugins, client: client);
            var options = new LaunchOptions([], Option<string>.None, "", true, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            var destination = Path.Combine(root, ".cache", "dlls", release.Sha256.ToLowerInvariant(), release.EffectiveFileName);
            if (valid) {
                var prepared = (await manager.PrepareLaunch(options)).IfNone(options);
                Assert.NotNull(prepared.PreparedDlls);
                var injector = new DllInjector(prepared.PreparedDlls!);
                Assert.True(MatchesFile(destination, release));
                var installed = Assert.Single(injector.GetProtonDlls()).Path;
                Assert.True(MatchesFile(installed, release));
                Assert.True(File.Exists(Path.Combine(plugins, "dll_manager.json")));
                Assert.DoesNotContain(injector.GetProtonDlls(), dll => dll.Path == legacy);
                var unsafeInjector = new DllInjector(prepared.PreparedDlls!, plugins, unsafeLoadAllDlls: true);
                var unsafeDll = Assert.Single(unsafeInjector.GetProtonDlls().Where(dll => dll.Path == legacy));
                Assert.Equal(3, unsafeDll.Size);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(new byte[] { 9, 9, 9 })), unsafeDll.Sha256);
            }
            else {
                await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareLaunch(options));
                Assert.False(File.Exists(destination));
                Assert.False(File.Exists(Path.Combine(plugins, "dll_manager.json")));
                Assert.Null(options.PreparedDlls);
                Assert.Equal(new byte[] { 9, 9, 9 }, await File.ReadAllBytesAsync(legacy));
            }
            Assert.Equal(new byte[] { 9, 9, 9 }, await File.ReadAllBytesAsync(legacy));
            Assert.Empty(Directory.GetFiles(Path.Combine(root, ".cache", "dlls"), "*.tmp", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}