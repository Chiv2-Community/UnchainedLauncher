using Moq;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Tests.Unit.Services.Processes;
using UnchainedLauncher.GUI.Services;
using UnchainedLauncher.GUI.ViewModels.ServersTab;
using UnchainedLauncher.GUI.Views.Servers.Sections;
using UnchainedLauncher.UnrealModScanner.GUI.ViewModels;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using ManagedPakDir = UnchainedLauncher.Core.Services.Mods.PakDir;

namespace UnchainedLauncher.Core.Tests.Unit.Services.Server {
    [Collection("Home launch UI")]
    public class ServerSelectionMigrationTests(HomeLaunchUi ui) {
        private static BlueprintDto Blueprint(string name) => new($"{name}.uasset", "hash", $"/Game/{name}.{name}_C", null,
            name, "1", null, null, null, false, false, true, false, false, true, false);

        private static Mod Mod(string name, params BlueprintDto[] blueprints) {
            var release = new Release("v1.0.0", "hash", "mod.pak", DateTime.UtcNow,
                new($"Chiv2-Community/{name}", name, "", null, null, [], [], []), new([], blueprints.ToList(), [], [], []), "");
            var newer = release with { Tag = "v2.0.0", Manifest = new([], [Blueprint("NewVersion")], [], [], []) };
            return new Mod(release.Info, [release, newer]);
        }

        private static ServerConfigurationCodec Codec(IModManager manager) {
            var scan = new ModScanTabVM();
            return new ServerConfigurationCodec(manager, scan, new AvailableModsAndMapsService(manager, scan));
        }

        private static ObservableCollection<ServerConfigurationVM> Decode(ServerConfigurationCodec codec, string json) {
            var result = codec.Deserialize(json);
            Assert.True(result.Success, result.Exception?.ToString());
            return result.Result!;
        }

        private static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "LegacyServerSelections.json"));

        private static JsonElement[] SavedEntries(string json) {
            using var document = JsonDocument.Parse(json);
            return document.RootElement[0].GetProperty("EnabledServerModList").EnumerateArray().Select(entry => entry.Clone()).ToArray();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LegacyCoordinatesResolveExactReleaseAndSurviveSaveReload(bool metadataInitiallyAvailable) {
            RunSta(() => {
                var first = Blueprint("FirstActor");
                var second = Blueprint("SecondActor");
                var mod = Mod("ExampleMod", first, second);
                var registry = new Mock<IModRegistry>();
                registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult([], [mod]));
                var manager = new ModManager(registry.Object, Mock.Of<IPakDir>(), [], metadataInitiallyAvailable ? [mod] : []);
                var codec = Codec(manager);
                var configs = Decode(codec, Fixture());
                // Hold the actual UI-bound collection: refresh must update it, not just a later getter.
                var selected = configs[0].EnabledServerModList;
                if (!metadataInitiallyAvailable) {
                    Assert.Empty(selected);
                    var savedBeforeRefresh = codec.Serialize(configs);
                    Assert.Equal(SavedEntries(Fixture()).Select(e => JsonSerializer.Serialize(e)), SavedEntries(savedBeforeRefresh).Select(e => JsonSerializer.Serialize(e)));
                    configs = Decode(codec, savedBeforeRefresh);
                    selected = configs[0].EnabledServerModList;
                    manager.UpdateModsList().GetAwaiter().GetResult();
                }
                Assert.Equal([first, second], selected);
                var saved = codec.Serialize(configs);
                Assert.Equal("v3.0.0", Assert.Single(SavedEntries(saved).Where(e => e.TryGetProperty("Org", out _))).GetProperty("Version").GetString());
                var reloaded = Decode(codec, saved);
                Assert.Equal([first, second], reloaded[0].EnabledServerModList);
                Assert.Equal(SavedEntries(saved).Select(e => JsonSerializer.Serialize(e)), SavedEntries(codec.Serialize(reloaded)).Select(e => JsonSerializer.Serialize(e)));
                reloaded[0].DisableServerBlueprintMod(first);
                var edited = Decode(codec, codec.Serialize(reloaded));
                Assert.Equal([second], edited[0].EnabledServerModList);
                Assert.Single(SavedEntries(codec.Serialize(edited)).Where(e => e.TryGetProperty("Org", out _)));
            });
        }

        [Fact]
        public void IniEditsRoundTripWithoutPublishingGameFiles() {
            RunSta(() => {
                var name = "IniOptions" + Guid.NewGuid().ToString("N");
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), []);
                var codec = Codec(manager);
                var configurations = Decode(codec, $"[{{\"Name\":\"{name}\"}}]");
                configurations[0].GameSession.MaxPlayers = 37;
                var saved = codec.Serialize(configurations);
                var restored = Decode(codec, saved);
                Assert.Equal(37, restored[0].GameSession.MaxPlayers);
                Assert.NotNull(restored[0].ToServerConfiguration().IniSettings);
                Assert.False(Directory.Exists(UnchainedLauncher.Core.Utilities.FilePaths.Chiv2ConfigPath(name)));
            });
        }

        [Fact]
        public void ExternalIniEditsOverridePersistedGuiSnapshotsOnRestart() {
            RunSta(() => {
                var name = "IniExternal" + Guid.NewGuid().ToString("N");
                var directory = UnchainedLauncher.Core.Utilities.FilePaths.Chiv2ConfigPath(name);
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), []);
                var codec = Codec(manager);
                var configurations = Decode(codec, $"[{{\"Name\":\"{name}\"}}]");
                configurations[0].GameSession.MaxPlayers = 37;
                var saved = codec.Serialize(configurations);
                try {
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "Game.ini"), "[/Script/Engine.GameSession]\nMaxPlayers=42\n");
                    var restored = Decode(codec, saved);
                    Assert.Equal(42, restored[0].GameSession.MaxPlayers);
                    Assert.Contains("MaxPlayers=42", File.ReadAllText(Path.Combine(directory, "Game.ini")));
                }
                finally {
                    if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                }
            });
        }

        [Fact]
        public Task OfflineV3UpgradeRefreshRestoresCatalogsAndSelectionsInPlace() {
            return ui.RunAsync(async () => {
                var pakDir = Path.Combine(Path.GetTempPath(), "offline-upgrade-" + Guid.NewGuid());
                Directory.CreateDirectory(pakDir);
                AvailableModsAndMapsService? catalog = null;
                try {
                    File.WriteAllBytes(Path.Combine(pakDir, "ExampleMod.pak"), []);
                    var json = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "ModManagerV3.json"))
                        .Replace("Unchained-Mods", "ExampleMod"))!;
                    json["PakDir"]!["DirPath"] = pakDir;
                    var actor = Blueprint("UpgradeActor");
                    var map = new MapDto("TBL/Content/Maps/Upgrade.umap", "hash", null, null, null, "Upgrade", null, null, null, "FFA", null);
                    var mod = Mod("ExampleMod", actor);
                    var release = mod.Releases.First() with {
                        Tag = "v0.0.2",
                        ReleaseHash = Convert.ToHexString(System.Security.Cryptography.SHA512.HashData([])),
                        Manifest = new([], [actor], [map], [], [])
                    };
                    mod = mod with { Releases = [release] };
                    var coordinates = ReleaseCoordinates.FromRelease(release);
                    var registry = new Mock<IModRegistry>();
                    registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult(
                        [RegistryMetadataException.PackageListRetrieval("offline", LanguageExt.Prelude.None)], []));
                    var decoded = new ModManagerCodec(registry.Object).Deserialize(json.ToJsonString());
                    Assert.True(decoded.Success, decoded.Exception?.ToString());
                    var manager = decoded.Result!;
                    Assert.Empty(manager.Mods);
                    Assert.Equal([coordinates], manager.EnabledModReleaseCoordinates);
                    var installed = ((ManagedPakDir)manager.PakDir).ManagedPaks.ToList();
                    Assert.Single(installed);

                    // App startup awaits this refresh before constructing the catalog and saved servers.
                    Assert.True((await manager.UpdateModsList()).HasErrors);
                    Assert.True(manager.NeedsMetadataRefresh);
                    var scan = new ModScanTabVM();
                    catalog = new AvailableModsAndMapsService(manager, scan);
                    var codec = new ServerConfigurationCodec(manager, scan, catalog);
                    var savedSelections = Fixture().Replace("v1.0.0", "v0.0.2");
                    var configs = Decode(codec, savedSelections);
                    var selected = configs[0].EnabledServerModList;
                    var actors = catalog.AvailableServerModBlueprints;
                    var maps = catalog.AvailableMaps;
                    Assert.Empty(selected);
                    Assert.Empty(actors);
                    Assert.DoesNotContain(map, maps);
                    Assert.Equal(SavedEntries(savedSelections).Select(e => JsonSerializer.Serialize(e)),
                        SavedEntries(codec.Serialize(configs)).Select(e => JsonSerializer.Serialize(e)));

                    // Reconnect through the production refresh boundary, without a toggle, scan, or restart.
                    registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult([], [mod]));
                    for (var i = 0; i < 3; i++) {
                        Assert.False((await manager.UpdateModsList()).HasErrors);
                        await catalog.WaitForCatalogAsync();
                        Assert.False(manager.NeedsMetadataRefresh);
                        Assert.Same(actors, catalog.AvailableServerModBlueprints);
                        Assert.Same(maps, catalog.AvailableMaps);
                        Assert.Same(selected, configs[0].EnabledServerModList);
                        Assert.Equal(actor, Assert.Single(selected));
                        Assert.Equal(actor, Assert.Single(actors));
                        Assert.Single(maps.Where(m => m == map));
                        Assert.Equal(maps.Count, maps.Distinct().Count());
                        Assert.Equal([coordinates], manager.EnabledModReleaseCoordinates);
                        Assert.Equal(installed, ((ManagedPakDir)manager.PakDir).ManagedPaks);
                        Assert.False(manager.EnableModRelease(coordinates));
                    }
                    // The restored actor is available to deselect, and refresh does not reselect it.
                    configs[0].DisableServerBlueprintMod(actor);
                    await manager.UpdateModsList();
                    await catalog.WaitForCatalogAsync();
                    Assert.Empty(selected);
                    Assert.Equal(actor, Assert.Single(actors));
                    Assert.Contains(map, maps);
                    Assert.Single(SavedEntries(codec.Serialize(configs)).Where(e => e.TryGetProperty("Org", out _)));
                }
                finally {
                    if (catalog != null) {
                        await catalog.LocalModScan.RefreshAsync();
                        await catalog.WaitForCatalogAsync();
                        catalog.Dispose();
                    }
                    Directory.Delete(pakDir, recursive: true);
                }
            });
        }

        [Fact]
        public void MissingSelectedVersionAndEmptyManifestRemainLossless() {
            RunSta(() => {
                var mod = Mod("ExampleMod");
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), [], [mod]);
                var codec = Codec(manager);
                var configs = Decode(codec, Fixture());
                Assert.Empty(configs[0].EnabledServerModList);
                var saved = codec.Serialize(configs);
                Assert.Equal(SavedEntries(Fixture()).Select(e => JsonSerializer.Serialize(e)), SavedEntries(saved).Select(e => JsonSerializer.Serialize(e)));
                var missingVersion = Fixture().Replace("v1.0.0", "v9.0.0");
                configs = Decode(codec, missingVersion);
                Assert.Empty(configs[0].EnabledServerModList);
                Assert.Equal(SavedEntries(missingVersion).Select(e => JsonSerializer.Serialize(e)), SavedEntries(codec.Serialize(configs)).Select(e => JsonSerializer.Serialize(e)));
            });
        }

        [Fact]
        public void MixedBlueprintAndUnresolvedCoordinateSelectionsSurviveRepeatedRoundTrips() {
            RunSta(() => {
                var codec = Codec(new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), []));
                var configs = Decode(codec, Fixture());
                var blueprint = Blueprint("ExistingActor") with { ModName = null };
                configs[0].EnableServerBlueprintMod(blueprint);
                var saved = codec.Serialize(configs);
                for (var i = 0; i < 3; i++) {
                    configs = Decode(codec, saved);
                    Assert.Equal(blueprint, Assert.Single(configs[0].EnabledServerModList));
                    var next = codec.Serialize(configs);
                    Assert.Equal(SavedEntries(saved).Select(e => JsonSerializer.Serialize(e)), SavedEntries(next).Select(e => JsonSerializer.Serialize(e)));
                    Assert.Equal(3, SavedEntries(next).Length);
                    saved = next;
                }
            });
        }

        [Fact]
        public void DisablingActorRemovesAllSavedDuplicatesAndPreservesOtherSelections() {
            RunSta(() => {
                var codec = Codec(new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), []));
                var configs = Decode(codec, Fixture());
                var actor = Blueprint("DuplicateActor");
                var other = Blueprint("OtherActor");
                foreach (var entry in new[] { actor, other, actor with { }, actor })
                    configs[0].EnabledServerModList.Add(entry);
                configs = Decode(codec, codec.Serialize(configs));
                configs[0].DisableServerBlueprintMod(actor);
                Assert.Equal(other, Assert.Single(configs[0].EnabledServerModList));
                configs[0].DisableServerBlueprintMod(actor);
                var reloaded = Decode(codec, codec.Serialize(configs));
                Assert.Equal(other, Assert.Single(reloaded[0].EnabledServerModList));
                Assert.Equal(2, SavedEntries(codec.Serialize(reloaded)).Count(entry => entry.TryGetProperty("Org", out _)));
            });
        }

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        public Task OpeningSavedActorCheckboxDoesNotDuplicateSelectionAndAllowsUnchecking(int savedCopies) =>
            ui.RunAsync(() => {
                var actor = Blueprint("SelectedActor");
                var mod = Mod("ExampleMod", actor);
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(),
                    [ReleaseCoordinates.FromRelease(mod.Releases.First())], [mod]);
                var scan = new ModScanTabVM();
                var catalog = new AvailableModsAndMapsService(manager, scan);
                var config = new ServerConfigurationVM(manager, scan, catalog,
                    enabledServerModList: new ObservableCollection<BlueprintDto>(Enumerable.Repeat(actor, savedCopies)));
                for (var i = 0; i < 2; i++) {
                    var view = new ServerModActorsSectionView { DataContext = config };
                    view.Measure(new Size(640, 480));
                    view.Arrange(new Rect(0, 0, 640, 480));
                    view.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    var checkbox = Descendants<CheckBox>(view).Single();
                    Assert.True(checkbox.IsChecked);
                    Assert.Equal(savedCopies, config.EnabledServerModList.Count);
                    Assert.All(config.EnabledServerModList, selected => Assert.Equal(actor, selected));
                    if (i == 1) {
                        checkbox.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        Assert.False(checkbox.IsChecked);
                        Assert.Empty(config.EnabledServerModList);
                    }
                    view.DataContext = null;
                }
                return Task.CompletedTask;
            });

        [Fact]
        public Task ClassPathIdentityDeduplicatesJsonCheckboxesAndLaunchDespiteMetadataChanges() =>
            ui.RunAsync(async () => {
                var old = Blueprint("IdentityActor");
                var current = old with { Version = "2", Hash = "new", ModName = "Renamed", ClassPath = old.ClassPath!.ToUpperInvariant() };
                var mod = Mod("IdentityMod", current);
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(),
                    [ReleaseCoordinates.FromRelease(mod.Releases.First())], [mod]);
                var codec = Codec(manager);
                var configs = Decode(codec, "[{\"Name\":\"Identity\"}]");
                var config = configs[0];
                config.EnabledServerModList.Add(old);
                config.EnableServerBlueprintMod(old with { });
                config.EnableServerBlueprintMod(current);
                Assert.Single(config.EnabledServerModList);
                config.EnabledServerModList.Add(current);
                Assert.Single(SavedEntries(codec.Serialize(configs)));
                Assert.Single(Decode(codec, codec.Serialize(configs))[0].EnabledServerModList);
                var converter = new UnchainedLauncher.GUI.Converters.ReleaseEnabledConverter();
                Assert.Equal(true, converter.Convert([current, config.EnabledServerModList], typeof(bool), null!, System.Globalization.CultureInfo.InvariantCulture));
                var unknown = Blueprint("UnknownActor");
                config.EnabledServerModList.Add(unknown);
                Assert.Equal(current, Assert.Single(await config.PrepareServerBlueprintsForLaunch()));
                Assert.Equal(new[] { current, unknown }, config.EnabledServerModList);
                Assert.Equal(current, Assert.Single(await config.PrepareServerBlueprintsForLaunch()));
                config.DisableServerBlueprintMod(old);
                Assert.Equal(unknown, Assert.Single(config.EnabledServerModList));
            });

        [Fact]
        public Task DisablingReleaseCleansOwnedPreferencesButRetainsUnknownActorsAndSharedProviders() =>
            ui.RunAsync(async () => {
                var actor = Blueprint("OwnedActor");
                var unknown = Blueprint("UnknownActor");
                var first = Mod("FirstProvider", actor);
                var second = Mod("SecondProvider", actor with { Hash = "other" });
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(),
                    [ReleaseCoordinates.FromRelease(first.Releases.First()), ReleaseCoordinates.FromRelease(second.Releases.First())], [first, second]);
                var codec = Codec(manager);
                var configs = Decode(codec, "[{\"Name\":\"Owned\"}]");
                var config = configs[0];
                config.EnabledServerModList.Add(actor);
                config.EnabledServerModList.Add(unknown);
                manager.DisableModRelease(ReleaseCoordinates.FromRelease(first.Releases.First()));
                Assert.Equal(2, config.EnabledServerModList.Count);
                Assert.Single(await config.PrepareServerBlueprintsForLaunch());
                manager.DisableModRelease(ReleaseCoordinates.FromRelease(second.Releases.First()));
                Assert.Equal(unknown, Assert.Single(config.EnabledServerModList));
                Assert.Empty(await config.PrepareServerBlueprintsForLaunch());
                Assert.Equal(unknown, Assert.Single(Decode(codec, codec.Serialize(configs))[0].EnabledServerModList));
            });

        [Fact]
        public Task LaunchPrunesSavedDisabledActors() =>
            ui.RunAsync(async () => {
                var actor = Blueprint("SavedActor");
                var mod = Mod("SavedMod", actor);
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), [], [mod]);
                var codec = Codec(manager);
                var config = Decode(codec, "[{\"Name\":\"Saved\"}]")[0];
                config.EnabledServerModList.Add(actor);
                Assert.Empty(await config.PrepareServerBlueprintsForLaunch());
                Assert.Empty(config.EnabledServerModList);
            });

        [Fact]
        public Task UnresolvedEnabledParentPreservesSelectedDependencyActorAcrossLaunchAndSave() =>
            ui.RunAsync(async () => {
                var actor = Blueprint("DependencyActor");
                var dependency = Mod("Dependency", actor);
                var parent = Mod("Parent");
                var oldParent = parent.Releases.First() with {
                    Info = parent.LatestReleaseInfo with {
                        Dependencies = [new Dependency("Chiv2-Community/Dependency", "v1.0.0")]
                    }
                };
                parent = parent with { Releases = [oldParent] };
                var unresolved = ReleaseCoordinates.FromRelease(oldParent) with { Version = "v9.0.0" };
                var manager = new ModManager(Mock.Of<IModRegistry>(), Mock.Of<IPakDir>(), [unresolved], [parent, dependency]);
                var codec = Codec(manager);
                var configs = Decode(codec, "[{\"Name\":\"UnresolvedParent\"}]");
                configs[0].EnabledServerModList.Add(actor);
                Assert.Empty(await configs[0].PrepareServerBlueprintsForLaunch());
                Assert.Equal(actor, Assert.Single(configs[0].EnabledServerModList));
                Assert.Equal(actor, Assert.Single(Decode(codec, codec.Serialize(configs))[0].EnabledServerModList));
            });

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public Task PartialCyclicDependencyRefreshPreservesActorAcrossLaunchSaveReloadAndRecovery(bool emptyReleases) =>
            ui.RunAsync(async () => {
                var actor = Blueprint("LeafActor");
                var leaf = Mod("Leaf", actor);
                leaf = leaf with { Releases = [leaf.Releases.First()] };
                var middle = Mod("Middle");
                var middleRelease = middle.Releases.First() with {
                    Info = middle.LatestReleaseInfo with {
                        Dependencies = [new Dependency("Chiv2-Community/Leaf", "v1.0.0"), new Dependency("Chiv2-Community/Parent", "v1.0.0")]
                    }
                };
                middle = middle with { Releases = [middleRelease] };
                var parent = Mod("Parent");
                var parentRelease = parent.Releases.First() with {
                    Info = parent.LatestReleaseInfo with {
                        Dependencies = [new Dependency("Chiv2-Community/Middle", "v1.0.0")]
                    }
                };
                parent = parent with { Releases = [parentRelease] };
                var coordinates = ReleaseCoordinates.FromRelease(parentRelease);
                var registry = new Mock<IModRegistry>();
                var manager = new ModManager(registry.Object, Mock.Of<IPakDir>(), [coordinates], [parent, middle, leaf]);
                var codec = Codec(manager);
                var configs = Decode(codec, "[{\"Name\":\"PartialDependencies\"}]");
                configs[0].EnableServerBlueprintMod(actor);
                Assert.Equal(actor, Assert.Single(await configs[0].PrepareServerBlueprintsForLaunch()));

                registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult(
                    [RegistryMetadataException.PackageListRetrieval("middle-offline", LanguageExt.Prelude.None)],
                    emptyReleases ? [parent, middle with { Releases = [] }, leaf] : [parent, leaf]));
                Assert.True((await manager.UpdateModsList()).HasErrors);
                Assert.True(manager.GetRelease(coordinates).IsSome);
                Assert.Empty(await configs[0].PrepareServerBlueprintsForLaunch());
                configs = Decode(codec, codec.Serialize(configs));
                Assert.Equal(actor, Assert.Single(configs[0].EnabledServerModList));
                Assert.Empty(await configs[0].PrepareServerBlueprintsForLaunch());

                registry.Setup(r => r.GetAllMods()).ReturnsAsync(new GetAllModsResult([], [parent, middle, leaf]));
                Assert.False((await manager.UpdateModsList()).HasErrors);
                Assert.Equal(actor, Assert.Single(await configs[0].PrepareServerBlueprintsForLaunch()));
                Assert.Equal(actor, Assert.Single(configs[0].EnabledServerModList));
                Assert.True(manager.DisableModRelease(coordinates));
                Assert.Empty(configs[0].EnabledServerModList);
                Assert.Empty(await configs[0].PrepareServerBlueprintsForLaunch());
            });

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var descendant in Descendants<T>(child)) yield return descendant;
            }
        }

        private static void RunSta(Action action) {
            if (!OperatingSystem.IsWindows()) { action(); return; }
            Exception? error = null;
            var thread = new Thread(() => {
                try { action(); }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}