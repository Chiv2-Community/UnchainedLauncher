using CUE4Parse.UE4.VirtualFileSystem;
using Moq;
using Newtonsoft.Json;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.GUI.Services;
using UnchainedLauncher.UnrealModScanner.Assets;
using UnchainedLauncher.UnrealModScanner.GUI.ViewModels;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using UnchainedLauncher.UnrealModScanner.PakScanning.Config;
using UnchainedLauncher.UnrealModScanner.Services;
using UnchainedLauncher.UnrealModScanner.ViewModels;
using UnrealModScanner.Models;

namespace UnchainedLauncher.Core.Tests.Unit.Services.Mods {
    public class AvailableCatalogRegressionTests {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void HashMatchedLocalPaksUseRegistryAssetsWithoutScanningOrImplicitAdoption(bool managed) {
            RunOnUiContext(async () => {
                var directory = Directory.CreateTempSubdirectory("registry-catalog-");
                try {
                    var path = Path.Combine(directory.FullName, "dropped.pak");
                    File.WriteAllText(path, "approved bytes, not a parseable pak");
                    var hash = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(File.ReadAllBytes(path)));
                    var release = Release("Registry", Assets("Registry")) with { ReleaseHash = hash };
                    var other = Release("Other", Assets("Other")) with { ReleaseHash = hash, Tag = "v2.0.0" };
                    var coordinates = ReleaseCoordinates.FromRelease(release);
                    var paks = new Core.Services.Mods.PakDir(directory.FullName,
                        managed ? [new ManagedPak(coordinates, Path.GetFileName(path), 0)] : []);
                    var manager = new ModManager(new AggregateModRegistry(), paks, managed ? [coordinates] : [],
                        [new Mod(release.Info, [release]), new Mod(other.Info, [other])]);
                    var expected = managed ? release : other;
                    var scanner = new ModScanTabVM { DefaultPakDirectory = directory.FullName };
                    using var catalog = new AvailableModsAndMapsService(manager, scanner);
                    await catalog.RefreshCatalogAsync();
                    AssertAssets(catalog, expected.Manifest, true);
                    AssertAssets(catalog, managed ? other.Manifest : release.Manifest, false);
                    await catalog.LocalModScan.RefreshAsync();
                    Assert.False(catalog.LocalModScan.CanScan);
                    Assert.Equal(!managed, catalog.LocalModScan.HasUnmanagedPaks);
                    await scanner.ScanAsync(directory.FullName); // Parsing these bytes would fail.
                    Assert.Empty(scanner.LastScanResult!.Paks);
                    await catalog.RefreshCatalogAsync();
                    AssertAssets(catalog, expected.Manifest, true);
                    Assert.Equal(managed ? 1 : 0, manager.EnabledModReleaseCoordinates.Count());
                    Assert.Equal(managed ? 1 : 0, paks.ManagedPaks.Count());
                }
                finally { directory.Delete(recursive: true); }
            });
        }

        [Fact]
        public void LaunchWaitsForLocalWorkStartedDuringCatalogValidation() {
            RunOnUiContext(async () => {
                var release = Release("Managed", Assets("Managed"));
                var coordinates = ReleaseCoordinates.FromRelease(release);
                var path = new TaskCompletionSource<LanguageExt.Option<string>>();
                var paks = new Mock<IPakDir>();
                paks.Setup(pak => pak.GetManagedPakFilePath(coordinates)).Returns(path.Task);
                var manager = new ModManager(Mock.Of<IModRegistry>(), paks.Object, [coordinates],
                    [new Mod(release.Info, [release])]);
                using var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());
                var launch = catalog.RefreshCatalogAsync();
                var local = new TaskCompletionSource();
                // Hold watcher work at its async boundary without racing a filesystem timer.
                typeof(AvailableModsAndMapsService).GetField("_localRefresh",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .SetValue(catalog, local.Task);
                path.SetResult(LanguageExt.Prelude.Some(Path.GetFullPath("managed.pak")));
                await Task.Yield();
                Assert.False(launch.IsCompleted);
                local.SetResult();
                await launch;
                Assert.Single(catalog.AvailableServerModBlueprints);
            });
        }

        [Fact]
        public async Task InventoryFailureRetainsThePreviousCompleteCatalog() {
            using var file = new ScannedPak();
            var paks = new Mock<IPakDir>();
            paks.Setup(pak => pak.GetManagedPaks()).ReturnsAsync([]);
            var manager = new ModManager(Mock.Of<IModRegistry>(), paks.Object, []);
            var scan = new ModScanTabVM();
            using var catalog = new AvailableModsAndMapsService(manager, scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            var actors = catalog.AvailableServerModBlueprints.ToArray();
            var maps = catalog.AvailableMaps.ToArray();
            paks.Setup(pak => pak.GetManagedPaks()).ThrowsAsync(new IOException("inventory unavailable"));

            await catalog.RefreshCatalogAsync();

            Assert.Equal(actors, catalog.AvailableServerModBlueprints);
            Assert.Equal(maps, catalog.AvailableMaps);
        }

        [Fact]
        public void AsyncManagedPathResolutionCannotPublishAnObsoleteToggle() {
            RunOnUiContext(async () => {
                var release = Release("Managed", Assets("Managed"));
                var coordinates = ReleaseCoordinates.FromRelease(release);
                var path = new TaskCompletionSource<LanguageExt.Option<string>>();
                var paks = new Mock<IPakDir>();
                paks.Setup(pak => pak.GetManagedPakFilePath(coordinates)).Returns(path.Task);
                var manager = new ModManager(Mock.Of<IModRegistry>(), paks.Object, [coordinates],
                    [new Mod(release.Info, [release])]);
                using var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());
                var obsolete = catalog.WaitForCatalogAsync();
                Assert.False(obsolete.IsCompleted);
                manager.DisableModRelease(coordinates);
                path.SetResult(LanguageExt.Prelude.Some(Path.GetFullPath("managed.pak")));
                await obsolete;
                await catalog.WaitForCatalogAsync();
                Assert.Empty(catalog.AvailableServerModActors);
                Assert.Empty(catalog.AvailableServerModBlueprints);
                Assert.DoesNotContain(release.Manifest.Maps[0], catalog.AvailableMaps);
            });
        }

        [Fact]
        public void ManagedActorRowsUseRegistryTitleAsTheirSource() {
            var release = Release("Managed title", Assets("Actor"));
            var manager = Manager(release);
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
            using var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());
            var row = Assert.Single(catalog.AvailableServerModActors);
            Assert.Equal("Managed title", row.Source);
            Assert.Same(Assert.Single(catalog.AvailableServerModBlueprints), row.Blueprint);
        }

        private static AssetCollections Assets(string name) => new([], [new($"{name}.uasset", "hash", null, null,
            name, "1", "", "", "", true, false, true, false, false, true, false, false)],
            [new($"TBL/Content/Maps/{name}.umap", "hash", null, null, null, name, null, null, null, "FFA", null)], [], []);

        private static Release Release(string name, AssetCollections assets, params Dependency[] dependencies) =>
            new("v1.0.0", "hash", "mod.pak", DateTime.UtcNow,
                new($"Org/{name}", name, "", null, null, [], [], dependencies.ToList()), assets, "");

        private static ModManager Manager(params Release[] releases) => new(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), [],
            releases.GroupBy(release => release.Info.RepoUrl).Select(group => new Mod(group.First().Info, group.ToList())));

        private static void AssertAssets(AvailableModsAndMapsService catalog, AssetCollections assets, bool present) {
            Assert.All(assets.Maps, map => Assert.Equal(present, catalog.AvailableMaps.Contains(map)));
            Assert.All(assets.Blueprints, blueprint => Assert.Equal(present, catalog.AvailableServerModBlueprints.Contains(blueprint)));
        }

        [Theory]
        [InlineData(true, false, false, true)]
        [InlineData(false, false, false, false)]
        [InlineData(null, false, false, true)]
        [InlineData(true, true, false, false)]
        [InlineData(true, false, true, false)]
        [InlineData(null, true, false, false)]
        [InlineData(null, false, true, false)]
        public void ServerActorCatalogHonorsExplicitShowInGuiFalseAndExistingExclusions(
            bool? showInGui, bool clientSide, bool frontend, bool expected) {
            var assets = Assets("Visibility");
            assets.Blueprints[0] = assets.Blueprints[0] with {
                bShowInGUI = showInGui,
                bClientside = clientSide,
                bAllowOnFrontend = frontend
            };
            var release = Release("Visibility", assets);
            var manager = Manager(release);
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));

            var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());

            Assert.Equal(expected, catalog.AvailableServerModBlueprints.Contains(assets.Blueprints[0]));
        }

        [Fact]
        public void LiveEnableAndDisableMatchStartupDependencyCatalog() {
            var dependency = Release("Dependency", Assets("Dependency"));
            var parent = Release("Parent", Assets("Parent"), new Dependency("Org/Dependency", dependency.Tag));
            var manager = Manager(parent, dependency);
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(manager, scan);
            AssertAssets(catalog, dependency.Manifest, false);
            Assert.True(manager.EnableModRelease(ReleaseCoordinates.FromRelease(parent)));
            AssertAssets(catalog, dependency.Manifest, true);
            AssertAssets(catalog, parent.Manifest, true);
            var restarted = new AvailableModsAndMapsService(manager, scan);
            Assert.Equal(catalog.AvailableMaps.OrderBy(map => map.Path), restarted.AvailableMaps.OrderBy(map => map.Path));
            Assert.Equal(catalog.AvailableServerModBlueprints, restarted.AvailableServerModBlueprints);
            Assert.True(manager.DisableModRelease(ReleaseCoordinates.FromRelease(parent)));
            AssertAssets(catalog, dependency.Manifest, false);
            AssertAssets(restarted, dependency.Manifest, false);
            AssertAssets(catalog, parent.Manifest, false);
        }

        [Fact]
        public void SharedDependencyAndDuplicateAssetsSurviveUntilLastProviderIsDisabled() {
            var shared = Assets("Shared");
            var dependency = Release("Dependency", shared);
            var first = Release("First", shared, new Dependency("Org/Dependency", dependency.Tag));
            var second = Release("Second", shared, new Dependency("Org/Dependency", dependency.Tag));
            var manager = Manager(first, second, dependency);
            var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(first));
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(second));
            Assert.Single(catalog.AvailableMaps.Where(map => shared.Maps.Contains(map)));
            Assert.Single(catalog.AvailableServerModBlueprints);
            manager.DisableModRelease(ReleaseCoordinates.FromRelease(first));
            AssertAssets(catalog, shared, true);
            manager.DisableModRelease(ReleaseCoordinates.FromRelease(second));
            AssertAssets(catalog, shared, false);
        }

        [Fact]
        public void VersionSwitchReconcilesTransitiveDependenciesAndPreservesSurvivingEntries() {
            var leaf = Release("Leaf", Assets("Leaf"));
            var dependency = Release("Dependency", Assets("Dependency"), new Dependency("Org/Leaf", leaf.Tag));
            var parent = Release("Parent", Assets("Parent"), new Dependency("Org/Dependency", dependency.Tag));
            var replacement = parent with { Tag = "v2.0.0", Manifest = Assets("ParentV2") };
            var manager = Manager(parent, replacement, dependency, leaf);
            var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(parent));
            AssertAssets(catalog, leaf.Manifest, true);
            var removals = new List<object?>();
            catalog.AvailableMaps.CollectionChanged += (_, args) => {
                if (args.OldItems != null) removals.AddRange(args.OldItems.Cast<object>());
            };
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(replacement));
            AssertAssets(catalog, dependency.Manifest, true);
            AssertAssets(catalog, leaf.Manifest, true);
            AssertAssets(catalog, parent.Manifest, false);
            AssertAssets(catalog, replacement.Manifest, true);
            Assert.DoesNotContain(leaf.Manifest.Maps[0], removals);
            manager.DisableModRelease(ReleaseCoordinates.FromRelease(replacement));
            AssertAssets(catalog, leaf.Manifest, false);
            AssertAssets(catalog, dependency.Manifest, false);
        }

        [Fact]
        public async Task ScanReplacementAndModDisablePreserveOtherSourcesAndVanillaMaps() {
            using var file = new ScannedPak("Shared");
            file.Result._Maps.Add(JsonConvert.DeserializeObject<GameMapInfo>("""
                {"asset_path":"TBL/Content/Maps/Shared.umap","asset_hash":"hash",
                 "settings":{"Map":{"MapName":"Shared","GamemodeType":"FFA"}}}
                """)!);
            var shared = ModManifestConverter.ProcessModScan(file.Scan).Paks.Single().Inventory;
            var release = Release("Shared", shared);
            var manager = Manager(release);
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(manager, scan);
            var vanilla = catalog.AvailableMaps.ToArray();
            Assert.NotEmpty(vanilla);
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Single(catalog.AvailableMaps.Where(map => shared.Maps.Contains(map)));
            // Registry and scan fixtures refer to different physical pak paths.
            Assert.Equal(2, catalog.AvailableServerModBlueprints.Count);
            manager.DisableModRelease(ReleaseCoordinates.FromRelease(release));
            await catalog.WaitForCatalogAsync();
            Assert.All(shared.Maps, map => Assert.Contains(map, catalog.AvailableMaps));
            Assert.Empty(catalog.AvailableServerModBlueprints);
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
            PublishScan(scan, new ModScanResult());
            await catalog.WaitForCatalogAsync();
            AssertAssets(catalog, shared, true);
            manager.DisableModRelease(ReleaseCoordinates.FromRelease(release));
            await catalog.WaitForCatalogAsync();
            AssertAssets(catalog, shared, false);
            PublishScan(scan, file.Scan);
            PublishScan(scan, null);
            await catalog.WaitForCatalogAsync();
            AssertAssets(catalog, shared, false);
            Assert.Equal(vanilla, catalog.AvailableMaps);
        }

        [Fact]
        public async Task EmptyRegistryWithoutScanDoesNotReadPakInventory() {
            var manager = new Mock<IModManager>();
            manager.SetupGet(m => m.PakDir).Throws(new InvalidOperationException("No scan needs a pak inventory"));
            var catalog = new AvailableModsAndMapsService(manager.Object, new ModScanTabVM());
            await catalog.RefreshCatalogAsync();
            Assert.Empty(catalog.AvailableServerModBlueprints);
            Assert.NotEmpty(catalog.AvailableMaps);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ScannerPakIdentityPublishesActorsOutsideWorkingDirectory(bool scanBeforeCatalog) {
            using var file = new ScannedPak();
            Assert.NotEqual(Path.GetFullPath(Path.GetFileName(file.Result.PakPath)), file.Result.PakPath);
            var scan = new ModScanTabVM();
            if (scanBeforeCatalog) PublishScan(scan, file.Scan);
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            if (!scanBeforeCatalog) PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Equal("Scanned", Assert.Single(catalog.AvailableServerModBlueprints).ModName);
            await catalog.RefreshCatalogAsync();
            Assert.Single(catalog.AvailableServerModBlueprints);
        }

        [Fact]
        public async Task SameActorAndPakPathDeduplicateDespiteDifferentMetadataAndCasing() {
            using var file = new ScannedPak();
            var duplicate = new GenericAssetEntry { AssetPath = "SCANNED.uasset", AssetHash = "different hash" };
            duplicate.Properties["ModName"] = "Different display name";
            duplicate.Properties["bShowInGUI"] = true;
            file.Result.AddGenericEntry(duplicate, "/Game/Mods/ArgonSDK/Mods/ArgonSDKModBase.ArgonSDKModBase_C");
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            var actor = Assert.Single(catalog.AvailableServerModBlueprints);
            PublishScan(scan, file.Scan);
            await catalog.RefreshCatalogAsync();
            Assert.Same(actor, Assert.Single(catalog.AvailableServerModBlueprints));
        }

        [Fact]
        public async Task SameActorInDifferentPaksRemainsDistinctAndSurvivorIsPreserved() {
            using var first = new ScannedPak();
            using var second = new ScannedPak();
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            PublishScan(scan, first.Scan);
            await catalog.WaitForCatalogAsync();
            var survivor = Assert.Single(catalog.AvailableServerModBlueprints);
            first.Scan.Paks[second.Result.PakPath] = second.Result;
            PublishScan(scan, first.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Equal(2, catalog.AvailableServerModBlueprints.Count);
            Assert.Contains(catalog.AvailableServerModBlueprints, actor => ReferenceEquals(actor, survivor));
            File.Delete(second.Result.PakPath);
            await catalog.RefreshCatalogAsync();
            Assert.Same(survivor, Assert.Single(catalog.AvailableServerModBlueprints));
        }

        [Fact]
        public async Task DifferentActorPathsInSamePakRemainDistinct() {
            using var file = new ScannedPak();
            var other = new GenericAssetEntry { AssetPath = "Other.uasset", AssetHash = "hash" };
            other.Properties["ModName"] = "Scanned";
            other.Properties["bShowInGUI"] = true;
            file.Result.AddGenericEntry(other, "/Game/Mods/ArgonSDK/Mods/ArgonSDKModBase.ArgonSDKModBase_C");
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Equal(2, catalog.AvailableServerModBlueprints.Count);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LaunchRefreshRejectsDeletedOrReplacedScannedPak(bool replace) {
            using var file = new ScannedPak();
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Single(catalog.AvailableServerModBlueprints);
            if (replace) {
                var modified = File.GetLastWriteTimeUtc(file.Result.PakPath);
                File.WriteAllText(file.Result.PakPath, "altered");
                File.SetLastWriteTimeUtc(file.Result.PakPath, modified.AddMinutes(1));
            }
            else File.Delete(file.Result.PakPath);
            await catalog.RefreshCatalogAsync();
            Assert.Empty(catalog.AvailableServerModBlueprints);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Empty(catalog.AvailableServerModBlueprints);
        }

        [Fact]
        public async Task ChangedScanAndFileMetadataRevalidate() {
            using var file = new ScannedPak();
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Single(catalog.AvailableServerModBlueprints);

            var modified = File.GetLastWriteTimeUtc(file.Result.PakPath);
            File.WriteAllText(file.Result.PakPath, "changed");
            File.SetLastWriteTimeUtc(file.Result.PakPath, modified.AddMinutes(1));
            file.Result.PakHash = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(File.ReadAllBytes(file.Result.PakPath)));
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Single(catalog.AvailableServerModBlueprints);
        }

        [Fact]
        public async Task RepeatedScanAndLaunchReuseUnchangedValidationWithoutReadingBytes() {
            using var file = new ScannedPak();
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(Manager(), scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            var actor = Assert.Single(catalog.AvailableServerModBlueprints);

            using (File.Open(file.Result.PakPath, FileMode.Open, FileAccess.Read, FileShare.None)) {
                PublishScan(scan, file.Scan);
                await catalog.WaitForCatalogAsync();
                Assert.Same(actor, Assert.Single(catalog.AvailableServerModBlueprints));
                await catalog.RefreshCatalogAsync();
                Assert.Same(actor, Assert.Single(catalog.AvailableServerModBlueprints));
            }
        }

        [Fact]
        public void PendingValidationCannotPublishOlderScanOrToggleStateAndPublishesOnUiContext() {
            RunOnUiContext(async () => {
                using var first = new ScannedPak("First");
                using var second = new ScannedPak("Second");
                var release = Release("Registry", Assets("Registry"));
                var manager = Manager(release);
                manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
                var scan = new ModScanTabVM();
                var catalog = new AvailableModsAndMapsService(manager, scan);
                var uiThread = Environment.CurrentManagedThreadId;
                var published = new List<string?>();
                catalog.AvailableServerModBlueprints.CollectionChanged += (_, args) => {
                    Assert.Equal(uiThread, Environment.CurrentManagedThreadId);
                    if (args.NewItems != null)
                        published.AddRange(args.NewItems.Cast<BlueprintDto>().Select(actor => actor.ModName));
                };
                PublishScan(scan, first.Scan);
                var launchValidation = catalog.RefreshCatalogAsync();
                PublishScan(scan, second.Scan);
                manager.DisableModRelease(ReleaseCoordinates.FromRelease(release));
                await launchValidation;
                await catalog.WaitForCatalogAsync();
                Assert.Equal("Second", Assert.Single(catalog.AvailableServerModBlueprints).ModName);
                Assert.DoesNotContain("First", published);
                Assert.DoesNotContain("Registry", published);

                var modified = File.GetLastWriteTimeUtc(second.Result.PakPath);
                File.WriteAllText(second.Result.PakPath, "changed");
                File.SetLastWriteTimeUtc(second.Result.PakPath, modified.AddMinutes(1));
                var firstLaunch = catalog.RefreshCatalogAsync();
                var secondLaunch = catalog.RefreshCatalogAsync();
                PublishScan(scan, second.Scan);
                await Task.WhenAll(firstLaunch, secondLaunch);
                Assert.Empty(catalog.AvailableServerModBlueprints);

                PublishScan(scan, first.Scan);
                var obsoleteValidation = catalog.WaitForCatalogAsync();
                PublishScan(scan, null);
                await obsoleteValidation;
                await catalog.WaitForCatalogAsync();
                Assert.Empty(catalog.AvailableServerModBlueprints);
            });
        }

        // Exercise the production notification/continuation boundary without a WPF dispatcher.
        private static void RunOnUiContext(Func<Task> test) {
            var previous = SynchronizationContext.Current;
            var context = new TestUiContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try {
                var task = test();
                while (!task.IsCompleted) context.RunNext();
                task.GetAwaiter().GetResult();
                context.Drain();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }

        private sealed class TestUiContext : SynchronizationContext {
            private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
            public override void Post(SendOrPostCallback callback, object? state) => _queue.Add((callback, state));
            public void RunNext() {
                Assert.True(_queue.TryTake(out var work, TimeSpan.FromSeconds(10)), "Catalog validation did not resume");
                work.Callback(work.State);
            }
            public void Drain() {
                while (_queue.TryTake(out var work)) work.Callback(work.State);
            }
        }

        [Fact]
        public async Task MetadataRefreshAndLaunchReusePersistedValidation() {
            using var file = new ScannedPak();
            var registry = new Mock<IModRegistry>();
            registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult([], []));
            var manager = new ModManager(registry.Object, Mock.Of<IPakDir>(), []);
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(manager, scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Single(catalog.AvailableServerModBlueprints);
            using (var locked = File.Open(file.Result.PakPath, FileMode.Open, FileAccess.Read, FileShare.None)) {
                await manager.UpdateModsList();
                await catalog.WaitForCatalogAsync();
                Assert.Single(catalog.AvailableServerModBlueprints);
                await catalog.RefreshCatalogAsync();
                Assert.Single(catalog.AvailableServerModBlueprints);
            }
            await catalog.RefreshCatalogAsync();
            Assert.Single(catalog.AvailableServerModBlueprints);
        }

        [Fact]
        public async Task ManagedScanCannotResurrectActorWithoutEnabledRegistryProvider() {
            using var file = new ScannedPak();
            var paks = new Mock<IPakDir>();
            paks.SetupGet(p => p.DirPath).Returns(Path.GetDirectoryName(file.Result.PakPath)!);
            paks.Setup(p => p.GetManagedPaks()).ReturnsAsync([new ManagedPak(new("Org", "Managed", "v1"), Path.GetFileName(file.Result.PakPath), 0)]);
            var manager = new ModManager(Mock.Of<IModRegistry>(), paks.Object, []);
            var scan = new ModScanTabVM();
            var catalog = new AvailableModsAndMapsService(manager, scan);
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Empty(catalog.AvailableServerModBlueprints);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task ReplacedManagedPakUsesFreshScanInsteadOfDisabledOrStaleRegistryMetadata(bool enabled, bool scanBeforeCatalog) {
            using var file = new ScannedPak("Menu");
            file.Result._Maps.Add(JsonConvert.DeserializeObject<GameMapInfo>("""
                {"asset_path":"TBL/Content/Maps/Managed.umap","asset_hash":"hash"}
                """)!);
            var original = ModManifestConverter.ProcessModScan(file.Scan).Paks.Single().Inventory;
            original.Blueprints[0] = original.Blueprints[0] with { ModName = "Registry menu", Version = "0.0.1" };
            var release = Release("Managed", original) with { ReleaseHash = file.Result.PakHash! };
            var registry = new Mock<IModRegistry>();
            var mod = new Mod(release.Info, [release]);
            registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult([], [mod]));
            var paks = new Mock<IPakDir>();
            paks.SetupGet(p => p.DirPath).Returns(Path.GetDirectoryName(file.Result.PakPath)!);
            paks.Setup(p => p.GetManagedPaks()).ReturnsAsync([new ManagedPak(ReleaseCoordinates.FromRelease(release), Path.GetFileName(file.Result.PakPath), 0)]);
            paks.Setup(p => p.GetManagedPakFilePath(ReleaseCoordinates.FromRelease(release)))
                .ReturnsAsync(LanguageExt.Prelude.Some(file.Result.PakPath));
            var manager = new ModManager(registry.Object, paks.Object, [], [mod]);
            if (enabled) manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
            var scan = new ModScanTabVM();
            if (scanBeforeCatalog) PublishScan(scan, file.Scan);
            using var catalog = new AvailableModsAndMapsService(manager, scan);
            if (!scanBeforeCatalog) PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            Assert.Equal(enabled ? 1 : 0, catalog.AvailableServerModBlueprints.Count);
            if (enabled) Assert.Equal("Registry menu", catalog.AvailableServerModBlueprints.Single().ModName);

            // Same length, new modification time: a metadata event must invalidate the cached hash.
            var modified = File.GetLastWriteTimeUtc(file.Result.PakPath);
            File.WriteAllText(file.Result.PakPath, "changed");
            File.SetLastWriteTimeUtc(file.Result.PakPath, modified.AddSeconds(2));
            await manager.UpdateModsList();
            await catalog.WaitForCatalogAsync();
            Assert.Empty(catalog.AvailableServerModBlueprints);
            Assert.DoesNotContain(original.Maps[0], catalog.AvailableMaps);

            file.Result.PakHash = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData(File.ReadAllBytes(file.Result.PakPath)));
            var actor = file.Result.GenericEntries.Values.Single().Single();
            actor.Properties["ModName"] = "Scanned menu";
            actor.Properties["ModVersion"] = "0.2.1";
            PublishScan(scan, file.Scan);
            await catalog.WaitForCatalogAsync();
            var current = Assert.Single(catalog.AvailableServerModBlueprints);
            Assert.Equal("Scanned menu", current.ModName);
            Assert.Equal("0.2.1", current.Version);
            Assert.Empty(catalog.GetConfirmedInactiveSelections([current]));
            await catalog.RefreshCatalogAsync();
            Assert.Same(current, Assert.Single(catalog.AvailableServerModBlueprints));
            using var restarted = new AvailableModsAndMapsService(manager, scan);
            await restarted.WaitForCatalogAsync();
            Assert.Equal("0.2.1", Assert.Single(restarted.AvailableServerModBlueprints).Version);

            // Returning to the registered bytes restores the normal enable/disable policy.
            File.WriteAllText(file.Result.PakPath, "scanned");
            File.SetLastWriteTimeUtc(file.Result.PakPath, modified.AddSeconds(4));
            await catalog.RefreshCatalogAsync();
            Assert.Equal(enabled ? 1 : 0, catalog.AvailableServerModBlueprints.Count);
            if (enabled) Assert.Equal("Registry menu", catalog.AvailableServerModBlueprints.Single().ModName);
            File.Delete(file.Result.PakPath);
            await catalog.RefreshCatalogAsync();
            Assert.Empty(catalog.AvailableServerModBlueprints);
            await catalog.LocalModScan.RefreshAsync();
            await restarted.LocalModScan.RefreshAsync();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void InactiveDetectionUsesDependencyHelpersLatestReleaseAndVersionRangePolicy(bool dependencyAvailable) {
            var owner = Release("InactiveOwner", Assets("InactiveActor"));
            var parent = Release("Parent", Assets("Parent"));
            var latestParent = parent with {
                Tag = "v2.0.0",
                Info = parent.Info with { Dependencies = [new Dependency("Org/Middle", "v9.0.0")] }
            };
            var middle = Release("Middle", Assets("Middle"));
            var manager = dependencyAvailable ? Manager(owner, parent, latestParent, middle) : Manager(owner, parent, latestParent);
            manager.EnableModRelease(ReleaseCoordinates.FromRelease(parent));
            var catalog = new AvailableModsAndMapsService(manager, new ModScanTabVM());
            Assert.Equal(dependencyAvailable, manager.PreviewEnabledPakReleases().Contains(middle));
            Assert.Equal(dependencyAvailable, catalog.GetConfirmedInactiveSelections(owner.Manifest.Blueprints).Length == 1);
        }

        [Fact]
        public void InactiveSelectionBatchReadsStateOnceAndPreservesSelectionOrder() {
            var first = Release("First", Assets("First"));
            var second = Release("Second", Assets("Second"));
            var active = Release("Active", Assets("Active"));
            var manager = new Mock<IModManager>();
            manager.SetupGet(m => m.PakDir).Returns(Mock.Of<IPakDir>());
            manager.SetupGet(m => m.Mods).Returns(new[] { first, second, active }
                .Select(release => new Mod(release.Info, [release])).ToArray());
            manager.SetupGet(m => m.EnabledModReleaseCoordinates).Returns([ReleaseCoordinates.FromRelease(active)]);
            var catalog = new AvailableModsAndMapsService(manager.Object, new ModScanTabVM());
            var firstActor = first.Manifest.Blueprints.Single();
            var secondActor = second.Manifest.Blueprints.Single();
            manager.Invocations.Clear();
            Assert.Equal(firstActor, Assert.Single(catalog.GetConfirmedInactiveSelections([firstActor])));
            var singleStateReads = manager.Invocations.Count;
            manager.Invocations.Clear();
            var selections = new[] { secondActor, active.Manifest.Blueprints.Single(), Assets("Unknown").Blueprints.Single(), firstActor };
            Assert.Equal(new[] { secondActor, firstActor }, catalog.GetConfirmedInactiveSelections(selections));
            Assert.Equal(singleStateReads, manager.Invocations.Count);
            manager.VerifyGet(m => m.EnabledModReleaseCoordinates, Times.Exactly(2));
            Assert.Equal(secondActor, selections[0]);
        }

        [Fact]
        public async Task StartupHydratesPersistedRawScanAndLaunchWaitsWithoutReadingPak() {
            using var file = new ScannedPak();
            var directory = Path.GetDirectoryName(file.Result.PakPath)!;
            await PakScanCache.ScanAsync(directory, UnchainedLauncher.UnrealModScanner.Config.Games.GameScanOptions.Chivalry2,
                _ => Task.FromResult(file.Scan));
            using var locked = File.Open(file.Result.PakPath, FileMode.Open, FileAccess.Read, FileShare.None);
            var tab = new ModScanTabVM { DefaultPakDirectory = directory };
            var catalog = new AvailableModsAndMapsService(Manager(), tab);
            await catalog.RefreshCatalogAsync();
            Assert.NotNull(tab.LastScanResult);
            Assert.Single(tab.LastScanResult!.Paks);
            Assert.Single(ModManifestConverter.ProcessModScan(tab.LastScanResult).Paks.Single().Inventory.Blueprints);
            Assert.Equal("Scanned", Assert.Single(catalog.AvailableServerModBlueprints).ModName);
            await tab.ScanAsync(directory);
            // Scan publication starts catalog validation; drain it before releasing the lock/fixture.
            await catalog.WaitForCatalogAsync();
            Assert.False(tab.IsScanning);
            Assert.Equal("Scanned", Assert.Single(catalog.AvailableServerModBlueprints).ModName);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ToggleAndLaunchDuringFailedScanReconcilePriorCatalogWithoutUnhandledUiException(bool enable) {
            RunOnUiContext(async () => {
                using var file = new ScannedPak(); // Not a readable Unreal pak.
                var release = Release("Registry", Assets("Registry"));
                var manager = Manager(release);
                if (!enable) manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
                var tab = new ModScanTabVM();
                var catalog = new AvailableModsAndMapsService(manager, tab);
                PublishScan(tab, file.Scan);
                await catalog.WaitForCatalogAsync();
                var previousVisual = tab.ResultsVisual;
                var changed = new TaskCompletionSource();
                catalog.ModStateChanged += (_, _) => changed.SetResult();

                var scan = tab.ScanAsync(Path.GetDirectoryName(file.Result.PakPath)!);
                Assert.True(tab.IsScanning);
                tab.DefaultPakDirectory = Path.GetDirectoryName(file.Result.PakPath);
                Assert.Same(scan, tab.LoadCachedAsync()); // Initiating callers still join the strict task.
                var observer = tab.WaitForScanAsync();
                Assert.False(observer.IsCompleted);
                Assert.True(enable ? manager.EnableModRelease(ReleaseCoordinates.FromRelease(release))
                    : manager.DisableModRelease(ReleaseCoordinates.FromRelease(release)));
                var launch = catalog.RefreshCatalogAsync();
                Assert.False(launch.IsCompleted);

                await Assert.ThrowsAnyAsync<Exception>(() => scan);
                await changed.Task;
                await observer;
                await launch;
                Assert.False(tab.IsScanning);
                Assert.Same(file.Scan, tab.LastScanResult);
                Assert.Same(previousVisual, tab.ResultsVisual);
                Assert.Contains(catalog.AvailableServerModBlueprints, actor => actor.ModName == "Scanned");
                AssertAssets(catalog, release.Manifest, enable);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task FailedNativeScanResetsUiStateWithoutPublishingPartialResults(bool previousScan) {
            using var file = new ScannedPak(); // Deliberately not a readable Unreal pak.
            var tab = new ModScanTabVM();
            if (previousScan) PublishScan(tab, file.Scan);
            var previousResult = tab.LastScanResult;
            var previousVisual = tab.ResultsVisual;
            await Assert.ThrowsAnyAsync<Exception>(() => tab.ScanAsync(Path.GetDirectoryName(file.Result.PakPath)!));
            Assert.False(tab.IsScanning);
            Assert.True(tab.IsNotScanning);
            Assert.Same(previousResult, tab.LastScanResult);
            Assert.Same(previousVisual, tab.ResultsVisual);
        }

        private sealed class ScannedPak : IDisposable {
            public PakScanResult Result { get; }
            public ModScanResult Scan { get; } = new();
            public ScannedPak(string name = "Scanned") {
                var directory = Path.Combine(Path.GetTempPath(), "catalog-paks-" + Guid.NewGuid());
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "scanned.pak");
                File.WriteAllText(path, "scanned");
                Result = Scan.GetOrAddPak(Mock.Of<IVfsReader>(reader => reader.Path == path && reader.Name == Path.GetFileName(path)));
                var blueprint = new GenericAssetEntry { AssetPath = $"{name}.uasset", AssetHash = "hash" };
                blueprint.Properties["ModName"] = name;
                blueprint.Properties["bShowInGUI"] = true;
                Result.AddGenericEntry(blueprint, "/Game/Mods/ArgonSDK/Mods/ArgonSDKModBase.ArgonSDKModBase_C");
            }
            public void Dispose() => Directory.Delete(Path.GetDirectoryName(Result.PakPath)!, true);
        }

        private static void PublishScan(ModScanTabVM scan, ModScanResult? result) {
            // Feed deterministic scan data through the production completion notification.
            typeof(ModScanTabVM).GetProperty(nameof(scan.LastScanResult))!.SetValue(scan, result);
            scan.ResultsVisual = new PakScanResultVM();
        }
    }
}