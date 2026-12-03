using LanguageExt;
using Moq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Tests.Unit.Portable.Paks;
using UnchainedLauncher.Core.Utilities;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;
using PakRelease = UnchainedLauncher.Core.JsonModels.ModMetadata.Release;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class SharedLaunchPreparationTests {
    [Fact]
    public async Task RecoveryCannotAuthorizeInstallationWithoutResolvingDependencies() {
        var paks = new Mock<IPakDir>(MockBehavior.Strict);
        paks.Setup(p => p.RecoverReleases(It.IsAny<IReadOnlyList<PakRelease>>(), It.IsAny<IEnumerable<PakRelease>>(),
            It.IsAny<IUserDialogueSpawner>(), It.IsAny<ICollection<PakRelease>>(), It.IsAny<bool>(),
            It.IsAny<Func<IReadOnlyList<PakRelease>, IReadOnlyList<PakRelease>>>())).ReturnsAsync(true);
        var manager = new ModManager(new AggregateModRegistry(), paks.Object, []);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new Chivalry2ModsInstaller(manager, new InventoryDialogue()).PrepareAsync(TestLaunch.Server));
        Assert.Contains("did not resolve", error.Message);
        Assert.Empty(manager.EnabledModReleaseCoordinates);
        paks.VerifyAll();
        paks.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task GuiAndCliResolveValidateAndInstallThroughTheSameCaches(bool gui, bool corruptPak, bool corruptDll) {
        var root = Path.Combine(Path.GetTempPath(), "shared-preparation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var source = Path.Combine(root, "source.pak");
            byte[] payload = [5, 6, 7];
            await File.WriteAllBytesAsync(source, corruptPak ? [7, 6, 5] : payload);
            var hash = Convert.ToHexString(SHA512.HashData(payload)).ToLowerInvariant();
            var common = Pak("Chiv2-Community/Unchained-Mods");
            var selected = Pak("org/selected", plugin: new("https://github.com/org/bridge", "^1.0.0"));
            var leaf = Pak("org/leaf");
            var core = Release(DllManager.DefaultPluginId) with { DllFileName = "UnchainedPlugin.dll" };
            var bridge = Release("org/bridge") with {
                DllFileName = "bridge.dll",
                Info = Release("org/bridge").Info! with { ModDependencies = [new("https://github.com/org/leaf", "^1.0.0")] }
            };
            var local = new CountingRegistry(Path.Combine(root, "registry"));
            foreach (var pak in new[] { common, selected, leaf }) await local.AddRelease(pak, source);
            foreach (var plugin in new[] { core, bridge }) {
                var directory = Path.Combine(local.RegistryPath, "dll_db", "packages", plugin.Organization);
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, plugin.Name + ".json"), SerializePackage(plugin));
            }
            var assets = new ProfileAssetPaths("Shared", root);
            var installation = Path.Combine(root, "installation");
            var installationPaks = Path.Combine(installation, FilePaths.PakDir);
            Directory.CreateDirectory(installationPaks);
            await File.WriteAllTextAsync(Path.Combine(installationPaks, "pakchunk0-WindowsNoEditor.sig"), "signature");
            var paks = gui
                ? (PakDir)ModManagerCodec.ToClassType(new StandardModManagerMetadata([], [],
                    new PakDirMetadata(installationPaks, [], CachePath: assets.PakCache)), local, installationPaks).PakDir
                : assets.CreatePakDir(installation);
            Assert.Equal(!gui, paks.Isolated);
            var registry = new AggregateModRegistry(local);
            var mods = new ModManager(registry, paks, [ReleaseCoordinates.FromRelease(selected)]);
            await mods.UpdateModsList();
            var state = Path.Combine(root, "dll-selections.json");
            var pluginPath = gui ? Path.Combine(installation, FilePaths.PluginDir) : assets.Plugins;
            using var http = new HttpClient(new CatalogAndDownloadHandler([core, bridge], () => {
                Assert.Empty(paks.ManagedPaks);
                Assert.Equal(0, local.Downloads);
            }, corruptDll));
            DllManager? saved = null;
            if (gui) {
                saved = new DllManager(pluginPath, state, http,
                    () => LaunchDependencies.SelectedPaks(mods),
                    () => ["https://registry.test/dll_db"], assets.DllCache);
                await saved.RefreshAsync();
            }
            else await File.WriteAllTextAsync(state, "{\"org/unrequested\":\"9.0.0\"}");
            var before = await File.ReadAllTextAsync(state);
            var options = TestLaunch.Server with { EnabledReleases = [ReleaseCoordinates.FromRelease(selected)] };
            var inputs = gui
                ? new LaunchInputs(await LaunchInputs.FromSavedAsync(mods, saved!, new Settings(), new InventoryDialogue(), options), saved!)
                : await LaunchInputs.FromRequestAsync(mods, options, pluginPath, client: http, cacheDirectory: assets.DllCache);
            options = inputs.Options;
            var installer = new Chivalry2ModsInstaller(mods, new InventoryDialogue(), inputs.Dlls);
            if (corruptDll) {
                await Assert.ThrowsAsync<InvalidOperationException>(() => installer.PrepareAsync(options));
                Assert.Empty(paks.ManagedPaks);
                Assert.Equal(0, local.Downloads);
                Assert.Empty(Directory.GetFiles(paks.DirPath, "*.pak"));
                return;
            }
            var result = await installer.PrepareAsync(options);
            if (corruptPak) {
                Assert.Null(result);
                Assert.Empty(paks.ManagedPaks);
                Assert.False(File.Exists(Path.Combine(assets.PakCache, hash, "mod.pak")));
                Assert.Empty(Directory.GetFiles(paks.DirPath, "*.pak"));
                return;
            }
            Assert.NotNull(result);
            Assert.Equal(3, paks.ManagedPaks.Count());
            Assert.Equal(1, local.Downloads); // Identical content is fetched once, not once per release.
            Assert.True(new PakCache(assets.PakCache).Contains(hash));
            Assert.Equal(2, new DllInjector(result!.Dlls!).GetProtonDlls(server: true).Count);
            foreach (var pak in paks.ManagedPaks) {
                var path = Path.Combine(paks.DirPath, pak.PakFileName);
                Assert.Equal(payload, await File.ReadAllBytesAsync(path));
                Assert.True(File.Exists(Path.ChangeExtension(path, ".sig")));
            }
            if (gui) Assert.True(saved!.IsEnabled(bridge));
            else Assert.Equal(before, await File.ReadAllTextAsync(state));
            // A second install cannot acquire any registry payload: it must use the shared cache.
            await foreach (var resultOfRemoval in paks.InstallModSet([], Option<AccumulatedMemoryProgress>.None))
                Assert.True(resultOfRemoval.IsRight);
            local.RejectDownloads = true;
            Assert.NotNull(await installer.PrepareAsync(options));
            Assert.Equal(1, local.Downloads);
            Assert.Equal(3, paks.ManagedPaks.Count());

            UnchainedLauncher.Core.JsonModels.ModMetadata.Release Pak(string id, Dependency? plugin = null) =>
                new("v1.0.0", hash, "payload.pak", DateTime.UnixEpoch,
                    new("https://github.com/" + id, id.Split('/')[1], "test", null, null, [], [],
                        PluginDependencies: plugin == null ? [] : [plugin]), new([], [], [], [], []), null);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void InstallationDefaultsToSharedCacheWithoutBecomingAnIsolatedProfile() {
        var root = Path.Combine(Path.GetTempPath(), "installation-cache-" + Guid.NewGuid().ToString("N"));
        try {
            var manager = ModManagerCodec.ToClassType(new StandardModManagerMetadata([], [], null),
                new AggregateModRegistry(), root);
            var paks = Assert.IsType<PakDir>(manager.PakDir);
            Assert.Equal(new ProfileAssetPaths(ProfileAssetPaths.SharedSuffix).PakCache, paks.CachePath);
            Assert.False(paks.Isolated);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CacheDoesNotChooseWhetherUnmanagedFilesMayBecomeLaunchRoots(bool isolated) {
        var root = Path.Combine(Path.GetTempPath(), "cached-ownership-" + Guid.NewGuid().ToString("N"));
        try {
            var directory = Path.Combine(root, "paks");
            Directory.CreateDirectory(directory);
            byte[] bytes = [5, 6, 7];
            await File.WriteAllBytesAsync(Path.Combine(directory, "local.pak"), bytes);
            var release = new UnchainedLauncher.Core.JsonModels.ModMetadata.Release("v1.0.0",
                Convert.ToHexString(SHA512.HashData(bytes)), "local.pak", DateTime.UnixEpoch,
                new("https://github.com/org/local", "local", "test", null, null, [], [], []), new([], [], [], [], []), null);
            var registry = new AggregateModRegistry();
            var manager = new ModManager(registry, new PakDir(directory, [], cachePath: Path.Combine(root, "cache"), isolated: isolated), []);
            var codec = new ModManagerCodec(registry);
            manager = codec.Deserialize(codec.Serialize(manager)).Result!;
            Assert.Equal(isolated, Assert.IsType<PakDir>(manager.PakDir).Isolated);
            var adopted = new List<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>();
            IReadOnlyList<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>? roots = null;
            Assert.True(await manager.PakDir.RecoverReleases([], [release], new InventoryDialogue(allowRecovery: true), adopted,
                resolvePlan: selected => roots = selected));
            Assert.NotNull(roots);
            Assert.Equal(isolated ? 0 : 1, roots!.Count);
            Assert.Equal(isolated ? 0 : 1, adopted.Count);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(directory, "local.pak")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class Settings : IUnmanagedPakSettings {
        public bool AlwaysKeepUnmanagedPaks { get; set; } = true;
        public bool AutomaticallyDownloadPakDependencies { get; set; } = true;
    }

    private sealed class CountingRegistry(string root) : LocalModRegistry(root) {
        public int Downloads { get; private set; }
        public bool RejectDownloads { get; set; }
        public override EitherAsync<ModPakStreamAcquisitionFailure, FileWriter> DownloadPak(ReleaseCoordinates coordinates, string outputLocation) {
            Assert.False(RejectDownloads, "The cached pak must not be downloaded again.");
            Downloads++;
            return base.DownloadPak(coordinates, outputLocation);
        }
    }

    private sealed class CatalogAndDownloadHandler(IReadOnlyList<DllRelease> catalog, Action beforeDownload, bool corruptDll) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            if (request.RequestUri!.AbsolutePath.EndsWith("/plugin_list_index.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(string.Join("\n", catalog.Select(release => release.Id))) });
            if (catalog.FirstOrDefault(release => request.RequestUri.AbsolutePath == $"/dll_db/packages/{release.Id}.json") is { } package)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                    RequestMessage = request,
                    Content = new StringContent(SerializePackage(package), Encoding.UTF8, "application/json")
                });
            beforeDownload();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                RequestMessage = request,
                Content = new ByteArrayContent(corruptDll ? [3, 2, 1] : [1, 2, 3])
            });
        }
    }
}