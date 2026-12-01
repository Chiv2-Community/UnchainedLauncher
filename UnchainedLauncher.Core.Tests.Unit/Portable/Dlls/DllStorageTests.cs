using System.Security.Cryptography;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Tests.Unit.Portable.Paks;
using UnchainedLauncher.Core.Utilities;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class DllStorageTests {
    [Theory]
    [InlineData("missing-selection", false)]
    [InlineData("missing-selection", true)]
    [InlineData("revoked-metadata", false)]
    [InlineData("changed-metadata", false)]
    [InlineData("changed-metadata", true)]
    [InlineData("selected-version", true)]
    public async Task InjectionRechecksLivePakSelectionsAndPinnedMetadata(string change, bool development) {
        var root = Directory.CreateTempSubdirectory("dll-live-graph-");
        try {
            UnchainedLauncher.Core.JsonModels.ModMetadata.Release Pak(string name, string tag = "v1.0.0") =>
                new(tag, "hash", name + ".pak", DateTime.UnixEpoch,
                    new("https://github.com/org/" + name, name, "", null, null, [], [], [], PluginDependencies: []),
                    new([], [], [], [], []), null);
            var pak = Pak("pak");
            var leaf = Pak("leaf", "v2.0.0");
            var registry = new AggregateModRegistry();
            var mods = new ModManager(registry, new PakDir(root.FullName, []),
                [ReleaseCoordinates.FromRelease(pak)], [new(pak.Info, [pak]), new(leaf.Info, [leaf])]);
            var plugin = Release("org/plugin") with {
                Info = Release("org/plugin").Info! with {
                    ModDependencies = [new("https://github.com/org/pak", "^1.0.0")]
                }
            };
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var dlls = DllManager.CreateForLaunch(Path.Combine(root.FullName, "Plugins"), [plugin], [plugin], http,
                () => LaunchDependencies.SelectedPaks(mods), allowUnmanagedPakDependencies: development);
            await dlls.PrepareAsync();
            var injector = new DllInjector(dlls);
            Assert.Single(injector.GetProtonDlls());
            switch (change) {
                case "missing-selection":
                    mods.DisableModRelease(ReleaseCoordinates.FromRelease(pak));
                    break;
                case "revoked-metadata":
                    await mods.UpdateModsList();
                    break;
                case "changed-metadata":
                    pak.Info.PluginDependencies!.Add(new("https://github.com/org/absent", "*"));
                    break;
                case "selected-version":
                    pak.Info.Dependencies!.Add(new("https://github.com/org/leaf", "<2.0.0"));
                    mods.EnableModRelease(ReleaseCoordinates.FromRelease(leaf));
                    break;
            }
            var error = Record.Exception(() => injector.GetProtonDlls());
            Assert.True(error is InvalidOperationException or ArgumentException, error?.ToString());
            Assert.False(injector.Inject(new System.Diagnostics.Process()));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestLocalManagersDoNotReadOrPersistGuiSelections(bool server) {
        var root = Path.Combine(Path.GetTempPath(), "dll-selections-" + Guid.NewGuid().ToString("N"));
        try {
            var core = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var first = Release("org/first", target: server ? "server" : "client") with { DllFileName = "first.dll" };
            var second = Release("org/second", target: server ? "server" : "client") with { DllFileName = "second.dll" };
            var assets = new ProfileAssetPaths("Options", root);
            var guiSelection = Path.Combine(root, FilePaths.DllManagerConfigPath);
            Directory.CreateDirectory(Path.GetDirectoryName(guiSelection)!);
            const string savedSelection = "{\"org/unrequested\":\"9.0.0\"}";
            File.WriteAllText(guiSelection, savedSelection);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var firstManager = DllManager.CreateForLaunch(assets.Plugins, [core, first, second], [core, first], http, () => [], assets.DllCache);
            await firstManager.PrepareAsync(server);
            var secondManager = DllManager.CreateForLaunch(assets.Plugins, [core, first, second], [core, second], http, () => [], assets.DllCache);
            await secondManager.PrepareAsync(server);
            Assert.Equal(new[] { core.Id, first.Id }, firstManager.EnabledSelections.Keys);
            Assert.Equal(new[] { core.Id, second.Id }, secondManager.EnabledSelections.Keys);
            Assert.Equal(new[] { core.EffectiveFileName, second.EffectiveFileName },
                new DllInjector(secondManager).GetProtonDlls(server).Select(dll => Path.GetFileName(dll.Path)));
            Assert.Equal(savedSelection, File.ReadAllText(guiSelection));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    public async Task ApprovedFilesAreRevalidatedAndHandlesAreReleasedAtBothInjectionBoundaries(string change) {
        var root = Path.Combine(Path.GetTempPath(), "dll-approved-" + Guid.NewGuid().ToString("N"));
        try {
            var release = Release("org/plugin");
            var assets = new ProfileAssetPaths("Approved", root);
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            var manager = DllManager.CreateForLaunch(assets.Plugins, [release], [release], http, () => [], assets.DllCache);
            await manager.PrepareAsync();
            var injector = new DllInjector(manager);
            var path = Assert.Single(injector.GetProtonDlls()).Path;
            var files = manager.OpenForInjection();
            try {
                Assert.Equal(path, Assert.Single(files).Path);
                if (OperatingSystem.IsWindows())
                    Assert.Throws<IOException>(() => File.Open(path, FileMode.Open, FileAccess.Write).Dispose());
            }
            finally { foreach (var file in files) file.Dispose(); }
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
    public async Task CancelledInstallerDoesNotDownloadOrProduceRuntimeApprovals() {
        var root = Path.Combine(Path.GetTempPath(), "dll-cancelled-" + Guid.NewGuid().ToString("N"));
        try {
            var assets = new ProfileAssetPaths("Cancelled", root);
            var mods = new ModManager(new AggregateModRegistry(), assets.CreatePakDir(root), []);
            var handler = new DownloadHandler([1, 2, 3]);
            using var http = new HttpClient(handler);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                LaunchInputs.FromRequestAsync(mods, TestLaunch.Server, assets.Plugins, stop.Token, http, assets.DllCache));
            var installer = new Chivalry2ModsInstaller(mods, new InventoryDialogue());
            await Assert.ThrowsAsync<OperationCanceledException>(() => installer.PrepareAsync(TestLaunch.Server, stop.Token));
            Assert.Equal(0, handler.Requests);
            Assert.False(Directory.Exists(assets.DllCache));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void PathOnlyInjectorCannotSupplyApprovedProtonDescriptors() {
        var injector = new DllInjector();
        Assert.Throws<InvalidOperationException>(() => injector.GetProtonDlls());
        Assert.False(injector.Inject(new System.Diagnostics.Process()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingFilesRequireRegistryHashAndSize(bool legacyCli) {
        var root = Path.Combine(Path.GetTempPath(), "dll-manager-" + Guid.NewGuid().ToString("N"));
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var plugins = Path.Combine(root, "Plugins");
            var path = legacyCli ? Path.Combine(plugins, ".dll-managed", release.Sha256, release.EffectiveFileName)
                : Path.Combine(plugins, "Managed", release.Organization, release.Name, release.Sha256, release.EffectiveFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, [1, 2, 3]);
            using var http = new HttpClient();
            var manager = DllManager.CreateForLaunch(plugins, [release], [release], http, () => []);
            await manager.PrepareAsync(allowDownloads: false);
            var injector = new DllInjector(manager);
            path = Assert.Single(injector.GetProtonDlls()).Path;
            if (OperatingSystem.IsWindows()) {
                Assert.Equal(path, Assert.Single(Directory.GetFiles(plugins, "*.dll", SearchOption.AllDirectories)));
                Assert.Equal(Path.Combine(plugins, "Managed", release.Organization, release.Name, release.EffectiveFileName), path);
            }
            else Assert.Contains(Path.Combine(".cache", "dlls"), path);
            await File.WriteAllBytesAsync(path, [3, 2, 1]);
            Assert.Throws<InvalidDataException>(() => injector.GetProtonDlls());
            Assert.False(MatchesFile(path, release));
            Assert.False(injector.Inject(new System.Diagnostics.Process()));
            var cache = Path.Combine(root, ".cache", "dlls", release.Sha256, release.EffectiveFileName);
            await File.WriteAllBytesAsync(cache, [3, 2, 1]);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync(allowDownloads: false));
            Assert.False(injector.Inject(new System.Diagnostics.Process()));
            Assert.Equal(new byte[] { 3, 2, 1 }, await File.ReadAllBytesAsync(path));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SwitchingVersionsInjectsOnlySelectedDllAndReusesExternalCache() {
        var root = Path.Combine(Path.GetTempPath(), "dll-switch-" + Guid.NewGuid().ToString("N"));
        try {
            var plugins = Path.Combine(root, "Plugins");
            var rc3 = Release("Chiv2-Community/UnchainedPlugin", "v1.0.0-RC3") with { DllFileName = "UnchainedPlugin.dll" };
            var rc2 = rc3 with { Tag = "v1.0.0-RC2", Version = "1.0.0-RC2", Sha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 4, 5, 6 })).ToLowerInvariant() };
            var oldPath = Path.Combine(plugins, ".dll-managed", rc2.Sha256, rc2.EffectiveFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
            await File.WriteAllBytesAsync(oldPath, [4, 5, 6]);
            foreach (var (release, bytes, download) in new[] {
                (rc3, new byte[] { 1, 2, 3 }, true), (rc2, new byte[] { 4, 5, 6 }, true), (rc3, Array.Empty<byte>(), false)
            }) {
                using var http = new HttpClient(new DownloadHandler(bytes));
                var manager = DllManager.CreateForLaunch(plugins, [rc3, rc2], [release], http, () => []);
                await manager.PrepareAsync(allowDownloads: download);
                var active = Assert.Single(new DllInjector(manager).GetProtonDlls()).Path;
                if (OperatingSystem.IsWindows())
                    Assert.Equal(active, Assert.Single(Directory.EnumerateFiles(plugins, "*.dll", SearchOption.AllDirectories)));
                Assert.True(MatchesFile(active, release));
                Assert.False(Directory.Exists(Path.Combine(plugins, ".cache")));
            }
            Assert.Equal(2, Directory.EnumerateFiles(Path.Combine(root, ".cache"), "*.dll", SearchOption.AllDirectories).Count());
            Assert.Equal(OperatingSystem.IsLinux(), File.Exists(oldPath));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AvailabilityDoesNotEnableOrDownloadAndRejectsCorruptBytes(bool cached) {
        var root = Path.Combine(Path.GetTempPath(), "dll-availability-" + Guid.NewGuid().ToString("N"));
        try {
            var assets = new ProfileAssetPaths("Availability", root);
            var release = Release("org/plugin");
            var handler = new DownloadHandler([]);
            using var http = new HttpClient(handler);
            var manager = DllManager.CreateForLaunch(assets.Plugins, [release], [], http, () => [], assets.DllCache);
            Assert.False(manager.IsAvailableLocally(release));
            var path = cached ? Path.Combine(assets.DllCache, release.Sha256, release.EffectiveFileName)
                : Path.Combine(assets.Plugins, "Managed", release.Organization, release.Name, release.EffectiveFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [1, 2, 3]);
            Assert.True(manager.IsAvailableLocally(release));
            File.WriteAllBytes(path, [3, 2, 1]);
            Assert.False(manager.IsAvailableLocally(release));
            Assert.Empty(manager.EnabledSelections);
            Assert.Equal(0, handler.Requests);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadsAreVerifiedBeforePublicationAndUnknownRootFilesArePreserved(bool valid) {
        var root = Path.Combine(Path.GetTempPath(), "dll-download-" + Guid.NewGuid().ToString("N"));
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var plugins = Path.Combine(root, "Plugins");
            Directory.CreateDirectory(plugins);
            var loose = Path.Combine(plugins, release.EffectiveFileName);
            await File.WriteAllBytesAsync(loose, [9, 9, 9]);
            using var http = new HttpClient(new DownloadHandler(valid ? [1, 2, 3] : [3, 2, 1]));
            var manager = DllManager.CreateForLaunch(plugins, [release], [release], http, () => []);
            var cache = Path.Combine(root, ".cache", "dlls", release.Sha256, release.EffectiveFileName);
            if (valid) {
                await manager.PrepareAsync();
                var files = new DllInjector(manager).GetProtonDlls();
                Assert.True(MatchesFile(cache, release));
                Assert.True(MatchesFile(Assert.Single(files).Path, release));
                Assert.DoesNotContain(files, file => file.Path == loose);
                var consent = new UnmanagedDllConsent(plugins, true, new InventoryDialogue(allowRecovery: true), manager);
                Assert.True(consent.Prepare());
                var unsafeDll = Assert.Single(new DllInjector(manager, consent)
                    .GetProtonDlls().Where(file => file.Path == loose));
                Assert.Equal(3, unsafeDll.Size);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(new byte[] { 9, 9, 9 })), unsafeDll.Sha256);
            }
            else {
                await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync());
                Assert.False(File.Exists(cache));
            }
            Assert.Equal(new byte[] { 9, 9, 9 }, await File.ReadAllBytesAsync(loose));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(cache)!, "*.tmp"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}