using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Tests.Unit.Portable.Paks;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class ProfileDependencyPreparationTests {
    [Theory]
    [InlineData(true, true, true, true, false, true, false)]
    [InlineData(false, true, true, true, false, false, false)]
    [InlineData(true, false, true, true, false, false, false)]
    [InlineData(true, true, false, true, false, false, false)]
    [InlineData(true, true, true, false, false, false, false)]
    [InlineData(true, true, false, false, true, true, false)]
    [InlineData(false, true, false, false, true, false, false)]
    [InlineData(true, false, false, false, true, false, false)]
    [InlineData(true, true, false, false, true, false, true)]
    public async Task PreparerResolvesBothKindsBeforeInstallingAndHonorsDependencyPolicy(
        bool enablePaks, bool enableDlls, bool downloadPaks, bool downloadDlls, bool cached, bool succeeds,
        bool removeCacheAfterResolution) {
        var root = Path.Combine(Path.GetTempPath(), "profile-dependencies-" + Guid.NewGuid().ToString("N"));
        try {
            var local = new LocalModRegistry(Path.Combine(root, "registry"));
            Directory.CreateDirectory(root);
            var source = Path.Combine(root, "payload.pak");
            await File.WriteAllBytesAsync(source, [5, 6, 7]);
            var hash = Convert.ToHexString(SHA512.HashData([5, 6, 7])).ToLowerInvariant();
            var common = Pak("Chiv2-Community/Unchained-Mods");
            var requested = Pak("org/requested", new("https://github.com/org/bridge", ">=1.0.0"));
            var leaf = Pak("org/leaf", new("https://github.com/org/end", ">=1.0.0"));
            foreach (var pak in new[] { common, requested, leaf }) await local.AddRelease(pak, source);
            var core = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var bridge = Release("org/bridge") with { DllFileName = "bridge.dll" };
            bridge = bridge with {
                Info = bridge.Info! with {
                    ModDependencies = [new("https://github.com/org/leaf", ">=1.0.0")]
                }
            };
            var end = Release("org/end") with { DllFileName = "end.dll" };
            var spare = Release("org/spare") with { DllFileName = "spare.dll" };
            foreach (var plugin in new[] { core, bridge, end, spare }) {
                var directory = Path.Combine(local.RegistryPath, "dll_db", "packages", plugin.Organization);
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, plugin.Name + ".json"), SerializePackage(plugin));
            }
            var pakCache = Path.Combine(root, "pak-cache");
            var dllCache = Path.Combine(root, "dll-cache");
            if (cached) {
                var pak = Path.Combine(pakCache, hash, "mod.pak");
                Directory.CreateDirectory(Path.GetDirectoryName(pak)!);
                File.Copy(source, pak);
                foreach (var plugin in new[] { bridge, end }) {
                    var path = Path.Combine(dllCache, plugin.Sha256, plugin.EffectiveFileName);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllBytesAsync(path, [1, 2, 3]);
                }
            }
            var signature = Path.Combine(root, "vanilla.sig");
            await File.WriteAllTextAsync(signature, "signature");
            Directory.CreateDirectory(Path.Combine(root, "paks"));
            var paks = new PakDir(Path.Combine(root, "paks"), [], signature, pakCache);
            var registry = new AggregateModRegistry(local);
            var coordinate = ReleaseCoordinates.FromRelease(requested);
            var mods = new ModManager(registry, paks, [coordinate]);
            Assert.False((await mods.UpdateModsList()).HasErrors);
            var options = TestLaunch.Server with {
                EnabledReleases = [coordinate],
                Dependencies = new DependencyResolutionSettings(enablePaks, enableDlls, downloadPaks, downloadDlls)
            };
            var downloads = new DownloadHandler([1, 2, 3], () => {
                if (removeCacheAfterResolution) File.Delete(Path.Combine(dllCache, bridge.Sha256, bridge.EffectiveFileName));
            });
            using var http = new HttpClient(downloads);
            var dialogue = new InventoryDialogue();
            var guiSelection = Path.Combine(root, FilePaths.DllManagerConfigPath);
            Directory.CreateDirectory(Path.GetDirectoryName(guiSelection)!);
            const string savedSelection = "{\"org/spare\":\"9.0.0\"}";
            await File.WriteAllTextAsync(guiSelection, savedSelection);
            var inputs = await LaunchInputs.FromRequestAsync(mods, options, Path.Combine(root, "plugins"), client: http, cacheDirectory: dllCache);
            options = inputs.Options;
            var installer = new Chivalry2ModsInstaller(mods, dialogue, inputs.Dlls);
            if (removeCacheAfterResolution) {
                var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    installer.PrepareAsync(options));
                Assert.Contains("Automatic plugin downloads are disabled", failure.Message);
                Assert.Equal(1, downloads.Requests);
                Assert.Empty(paks.ManagedPaks);
                return;
            }
            var result = await installer.PrepareAsync(options);
            if (succeeds) {
                Assert.True(result != null, string.Join("\n", dialogue.Messages));
                Assert.Equal(3, paks.ManagedPaks.Count());
                Assert.NotNull(result!.Dlls);
                Assert.Same(options, result.Options);
                Assert.Equal(new[] { core.Id, bridge.Id, end.Id }.Order(), result.Dlls!.EnabledSelections.Keys.Order());
                Assert.Equal(3, new DllInjector(result.Dlls).GetProtonDlls(server: true).Count);
                Assert.Equal(cached ? 1 : 3, downloads.Requests);
                Assert.All(paks.ManagedPaks, pak => Assert.True(File.Exists(
                    Path.ChangeExtension(Path.Combine(paks.DirPath, pak.PakFileName), ".sig"))));
                var changed = options with { EnabledDlls = [new("org", "spare", spare.Tag!)] };
                var nextInputs = await LaunchInputs.FromRequestAsync(mods, changed, Path.Combine(root, "plugins"), client: http, cacheDirectory: dllCache);
                var next = await new Chivalry2ModsInstaller(mods, dialogue, nextInputs.Dlls).PrepareAsync(nextInputs.Options);
                Assert.NotNull(next);
                Assert.Equal(nextInputs.Options, next!.Options);
                Assert.Contains(spare.Id, next.Dlls!.EnabledSelections.Keys);
                var restoredInputs = await LaunchInputs.FromRequestAsync(mods, options, Path.Combine(root, "plugins"), client: http, cacheDirectory: dllCache);
                var restored = await new Chivalry2ModsInstaller(mods, dialogue, restoredInputs.Dlls).PrepareAsync(restoredInputs.Options);
                Assert.NotNull(restored);
                Assert.DoesNotContain(spare.Id, restored!.Dlls!.EnabledSelections.Keys);
                Assert.DoesNotContain(spare.Id, result.Dlls.EnabledSelections.Keys);
                Assert.Equal(3, new DllInjector(restored.Dlls).GetProtonDlls(server: true).Count);
                Assert.Equal(cached ? 2 : 4, downloads.Requests);
            }
            else {
                Assert.Null(result);
                Assert.Contains(dialogue.Messages, message =>
                    message.Contains(!enablePaks || !enableDlls ? "Automatic enabling" : "No compatible", StringComparison.Ordinal));
                Assert.Equal(0, downloads.Requests);
                Assert.Empty(paks.ManagedPaks);
                Assert.Equal(new[] { coordinate }, mods.EnabledModReleaseCoordinates);
                Assert.False(Directory.Exists(Path.Combine(root, "plugins")));
            }
            Assert.Equal(savedSelection, await File.ReadAllTextAsync(guiSelection));

            Release Pak(string id, Dependency? plugin = null) => new("v1.0.0", hash, "payload.pak", DateTime.UnixEpoch,
                new ModInfo("https://github.com/" + id, id.Split('/')[1], "test", null, null, [], [],
                    PluginDependencies: plugin == null ? [] : [plugin]),
                new AssetCollections([], [], [], [], []), null);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}