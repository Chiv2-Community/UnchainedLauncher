using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Tests.Unit.Portable.Paks;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class DllCatalogTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalMetadataStaysAbsentThroughCatalogSelectionAndStorage(bool server) {
        var root = Path.Combine(Path.GetTempPath(), "dll-canonical-" + Guid.NewGuid().ToString("N"));
        try {
            var (historical, current, registry) = HistoricalCatalog(root, server);
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.Empty(catalog.Errors);
            var package = Assert.Single(catalog.Packages);
            Assert.Same(package.Releases.Single(r => r.Version == current.Version).Info, package.LatestReleaseInfo);
            var registered = package.Releases.Single(r => r.Version == historical.Version);
            var selected = Assert.Single(Resolve(catalog.Packages,
                [new(historical.Organization, historical.Name, historical.Tag!)], server, false));
            Assert.Same(registered, selected);
            Assert.Null(selected.Info);
            Assert.Null(selected.ReleaseDate);
            Assert.Null(selected.DllFileName);
            var assets = new ProfileAssetPaths("Historical", root);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var manager = DllManager.CreateForLaunch(assets.Plugins, package.Releases, [selected], http, () => [], assets.DllCache);
            await manager.PrepareAsync(server);
            Assert.True(MatchesFile(Assert.Single(new DllInjector(manager).GetProtonDlls(server)).Path, historical));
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
                var directory = Path.Combine(root, source, "dll_db", "packages", release.Organization);
                Directory.CreateDirectory(directory);
                var record = source == "second" && conflict ? release with { Size = release.Size + 1 } : release;
                File.WriteAllText(Path.Combine(directory, release.Name + ".json"), SerializePackage(record));
                registries.Add(new LocalModRegistry(Path.Combine(root, source)));
            }
            var registry = new AggregateModRegistry(registries.ToArray());
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.Single(Assert.Single(catalog.Packages).Releases);
            if (conflict) {
                Assert.Contains("Conflicting DLL registry records", Assert.Single(catalog.Errors));
                var assets = new ProfileAssetPaths("Conflict", root);
                var mods = new ModManager(registry, assets.CreatePakDir(root), []);
                var installer = new Chivalry2ModsInstaller(assets.Plugins, mods, new InventoryDialogue(), cacheDirectory: assets.DllCache);
                await Assert.ThrowsAsync<InvalidOperationException>(() => installer.PrepareAsync(TestLaunch.Server));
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
            var directory = Path.Combine(root, "dll_db", "packages", release.Organization);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, release.Name + ".json"), SerializePackage(release));
            var catalog = await DllCatalog.ReadAsync(new AggregateModRegistry(new LocalModRegistry(root)), CancellationToken.None);
            Assert.Empty(catalog.Errors);
            var registered = Assert.Single(Assert.Single(catalog.Packages).Releases);
            Assert.Equal(modernOverride ? 0 : 1, registered.Info!.RequiredMods.Count);
            Assert.NotNull(registered.Info.Dependencies);
            ResolvedDependencies ResolveRegistered() => DependencyResolver.Resolve([], [registered], [],
                [new(registered.Organization, registered.Name, registered.Tag!)], new());
            if (modernOverride) Assert.Same(registered, Assert.Single(ResolveRegistered().Dlls));
            else Assert.Contains("Missing Pak dependency", Assert.Throws<InvalidOperationException>(ResolveRegistered).Message);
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
    public async Task RegisteredPackagesUseTheSameDependencyGrammarThroughStorageAndInjection(string requirement) {
        var root = Path.Combine(Path.GetTempPath(), "dll-registered-range-" + Guid.NewGuid().ToString("N"));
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
            var catalog = await DllCatalog.ReadAsync(new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry"))), CancellationToken.None);
            Assert.Empty(catalog.Errors);
            Assert.Equal(2, catalog.Packages.Count);
            var resolved = Resolve(catalog.Packages, [], false, false);
            Assert.Equal(new[] { dependency.Id, core.Id }, resolved.Select(r => r.Id));
            Assert.All(resolved, r => Assert.Equal("v1.0.0", r.Tag));
            var assets = new ProfileAssetPaths("Range", root);
            foreach (var release in new[] { core, dependency }) {
                var cache = Path.Combine(assets.DllCache, release.Sha256, release.EffectiveFileName);
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                File.WriteAllBytes(cache, [1, 2, 3]);
            }
            using var http = new HttpClient();
            var manager = DllManager.CreateForLaunch(assets.Plugins, catalog.Packages.SelectMany(package => package.Releases).ToArray(),
                resolved, http, () => [], assets.DllCache);
            await manager.PrepareAsync(allowDownloads: false);
            var files = new DllInjector(manager).GetProtonDlls();
            Assert.Equal(2, files.Count);
            if (OperatingSystem.IsWindows())
                Assert.Equal(2, Directory.GetFiles(assets.Plugins, "*.dll", SearchOption.AllDirectories).Length);
            Assert.All(files, dll => {
                Assert.Equal(3, dll.Size);
                Assert.Equal(core.Sha256, dll.Sha256, ignoreCase: true);
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(dll.Path));
            });
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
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
        var root = Path.Combine(Path.GetTempPath(), "dll-invalid-range-" + Guid.NewGuid().ToString("N"));
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin", dependencies: [new Dependency("https://github.com/org/dependency", requirement)]);
            var directory = Path.Combine(root, "registry", "dll_db", "packages", release.Organization);
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, release.Name + ".json"), SerializePackage(release));
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var catalog = await DllCatalog.ReadAsync(registry, CancellationToken.None);
            Assert.NotEmpty(catalog.Errors);
            var assets = new ProfileAssetPaths("Invalid", root);
            var mods = new ModManager(registry, assets.CreatePakDir(root), []);
            var installer = new Chivalry2ModsInstaller(assets.Plugins, mods, new InventoryDialogue(), cacheDirectory: assets.DllCache);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => installer.PrepareAsync(TestLaunch.Server));
            Assert.Contains("DLL registry loading failed", error.Message);
            Assert.False(Directory.Exists(assets.Plugins));
            Assert.False(Directory.Exists(assets.DllCache));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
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
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}