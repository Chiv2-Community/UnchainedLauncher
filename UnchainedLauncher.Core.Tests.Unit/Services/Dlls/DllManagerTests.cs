using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

namespace UnchainedLauncher.Core.Tests.Unit.Services.Dlls {
    public sealed class DllManagerTests : IDisposable {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "dll-tests-" + Guid.NewGuid().ToString("N"));
        private readonly byte[] _binary = Encoding.UTF8.GetBytes("registered DLL bytes");
        private readonly FixtureHandler _handler = new();
        private readonly HttpClient _http;
        private string StatePath => Path.Combine(_dir, "dll-manager.json");
        private string PluginPath => Path.Combine(_dir, "Plugins");

        public DllManagerTests() { Directory.CreateDirectory(_dir); _http = new HttpClient(_handler); }

        private DllRelease Release(string name = "UnchainedPlugin", string version = "1.0.0") => new(
            "Chiv2-Community", name, version, "https://example.com/" + name + ".dll",
            Convert.ToHexString(SHA256.HashData(_binary)).ToLowerInvariant(), _binary.Length,
            new PluginInfo("Display " + name, "Description", ["Author"]));

        private DllManager Manager() => new(PluginPath, StatePath, _http);

        private IChivalry2LaunchPreparer<UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions> Installer(DllManager plugins, UpdateDialogue dialogue) {
            var paks = Directory.CreateDirectory(Path.Combine(_dir, "paks")).FullName;
            var mods = new ModManager(new AggregateModRegistry(), new UnchainedLauncher.Core.Services.Mods.PakDir(paks, []), []);
            return Chivalry2LaunchPreparer.Create<UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions>(
                async options => LanguageExt.Prelude.Some(await LaunchInputs.FromSavedAsync(mods, plugins,
                    new DevelopmentSettings(), dialogue, options)))
                .AndThen(new Chivalry2ModsInstaller(mods, dialogue, plugins));
        }

        private sealed class DevelopmentSettings : IUnmanagedPakSettings {
            public bool AlwaysKeepUnmanagedPaks { get; set; }
            public bool AutomaticallyDownloadPakDependencies { get; set; }
        }

        [Fact]
        public async Task ProfilesShareCachedDllIdentityAndDownloadOnce() {
            Index(Release());
            var cacheRoot = Path.Combine(_dir, "shared-cache");
            var first = new DllManager(Path.Combine(_dir, "first", "Plugins"), null, _http, cacheDirectory: cacheRoot);
            var second = new DllManager(Path.Combine(_dir, "second", "Plugins"), null, _http, cacheDirectory: cacheRoot);
            await first.RefreshAsync();
            await second.RefreshAsync();
            first.SetEnabled(Release(), true);
            second.SetEnabled(Release(), true);
            var downloads = 0;
            _handler.OnBinaryRequest = () => Interlocked.Increment(ref downloads);
            await Task.WhenAll(Task.Run(() => first.PrepareAsync()), Task.Run(() => second.PrepareAsync()));
            Assert.Equal(1, downloads);
            var cache = Assert.Single(Directory.GetFiles(cacheRoot, "*.dll", SearchOption.AllDirectories));
            var firstPath = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "first"), "*.dll", SearchOption.AllDirectories));
            var secondPath = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "second"), "*.dll", SearchOption.AllDirectories));
            AssertSameFile(cache, firstPath);
            AssertSameFile(cache, secondPath);
            File.Delete(firstPath);
            Assert.Equal(_binary, File.ReadAllBytes(secondPath));
            Assert.Equal(_binary, File.ReadAllBytes(cache));
        }

        [Fact]
        public async Task ProfileCanLinkWhilePeerHoldsDllOpenWithoutDeleteSharing() {
            Index(Release());
            var first = Manager();
            await first.RefreshAsync();
            await first.PrepareAsync();
            var path = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var secondRoot = Path.Combine(_dir, "second", "Plugins");
            var second = new DllManager(secondRoot, null, _http, cacheDirectory: Path.Combine(_dir, ".cache", "dlls"));
            await second.RefreshAsync();
            second.SetEnabled(Release(), true);
            await second.PrepareAsync(allowDownloads: false);
            var secondPath = Assert.Single(Directory.GetFiles(secondRoot, "*.dll", SearchOption.AllDirectories));
            AssertSameFile(path, secondPath);
            Assert.Equal(_binary, File.ReadAllBytes(secondPath));
        }

        private static void AssertSameFile(string first, string second) {
            if (OperatingSystem.IsWindows()) {
                static string Identity(string path) {
                    using var file = File.OpenRead(path);
                    Assert.True(GetFileInformationByHandle(file.SafeFileHandle, out var info));
                    return $"{info.Volume}:{info.IndexHigh}:{info.IndexLow}";
                }
                Assert.Equal(Identity(first), Identity(second));
            }
            else if (OperatingSystem.IsLinux()) {
                static string Identity(string path) {
                    var start = new System.Diagnostics.ProcessStartInfo("stat") { RedirectStandardOutput = true };
                    start.ArgumentList.Add("--format=%d:%i");
                    start.ArgumentList.Add("--");
                    start.ArgumentList.Add(path);
                    using var process = System.Diagnostics.Process.Start(start)!;
                    var identity = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    Assert.Equal(0, process.ExitCode);
                    return identity;
                }
                Assert.Equal(Identity(first), Identity(second));
            }
        }

        [Fact]
        public async Task CrossVolumeDllRestorationCopiesValidatedCacheWithoutDownloading() {
            var otherVolume = OperatingSystem.IsWindows() ? @"Z:\dev\shm" : "/dev/shm";
            if (!Directory.Exists(otherVolume)) return;
            var plugins = Path.Combine(otherVolume, "dll-copy-test-" + Guid.NewGuid().ToString("N"));
            try {
                Index(Release());
                var first = Manager();
                await first.RefreshAsync();
                await first.PrepareAsync();
                var cacheRoot = Path.Combine(_dir, ".cache", "dlls");
                var cache = Assert.Single(Directory.GetFiles(cacheRoot, "*.dll", SearchOption.AllDirectories));
                var second = new DllManager(plugins, null, _http, cacheDirectory: cacheRoot);
                await second.RefreshAsync();
                second.SetEnabled(Release(), true);
                await second.PrepareAsync(allowDownloads: false);
                var installed = Assert.Single(Directory.GetFiles(plugins, "*.dll", SearchOption.AllDirectories));
                // Deliberately corrupt the test cache to prove the fallback is an independent copy.
                File.WriteAllText(cache, "tampered test cache");
                Assert.Equal(_binary, File.ReadAllBytes(installed));
                Assert.Empty(Directory.GetFiles(plugins, "*.tmp", SearchOption.AllDirectories));
            }
            finally { if (Directory.Exists(plugins)) Directory.Delete(plugins, true); }
        }

        [Fact]
        public async Task WaitingForDllCacheLeaseCanBeCancelledWithoutDownloading() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            var directory = Path.Combine(_dir, ".cache", "dlls", Release().Sha256);
            Directory.CreateDirectory(directory);
            using var held = new FileStream(Path.Combine(directory, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            _handler.OnBinaryRequest = () => throw new InvalidOperationException("Cancelled cache waiter must not download.");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.PrepareAsync(cancellationToken: stop.Token)
                .WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(Directory.Exists(PluginPath));
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct FileInformation {
            public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
                Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInformation information);

        [Fact]
        public async Task MissingPackageListMakesNoAdditionalRequests() {
            var manager = Manager();
            await manager.RefreshAsync();
            Assert.Empty(manager.Releases);
            Assert.Equal(new[] { DllManager.DefaultPackageListUrl }, _handler.Requests);
        }

        [Fact]
        public async Task RemovedReleaseCanBeDisabledButNeverReenabled() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            Index();
            await manager.RefreshAsync();
            Assert.Throws<InvalidOperationException>(() => manager.SetEnabled(Release(), true));
            manager.SetEnabled(Release(), false);
            Assert.Empty(manager.EnabledSelections);
            Assert.Empty(Manager().EnabledSelections);
            Assert.Empty(manager.OpenForInjection());
        }

        [Fact]
        public async Task DisableDoesNotRequireCurrentSourcesAndPersistsWithoutReapproving() {
            Index(Release());
            IReadOnlyList<string> sources = [DllManager.DefaultDatabaseUrl];
            var manager = new DllManager(PluginPath, StatePath, _http, registryUrls: () => sources);
            await manager.RefreshAsync();
            sources = [];
            Assert.Throws<InvalidOperationException>(() => manager.SetEnabled(Release(), true));
            manager.Disable(DllManager.DefaultPluginId.ToLowerInvariant());
            Assert.Empty(manager.EnabledSelections);
            Assert.Equal("{}", File.ReadAllText(StatePath));
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
            var restarted = new DllManager(PluginPath, StatePath, _http, registryUrls: () => sources);
            Assert.Empty(restarted.EnabledSelections);
            await restarted.RefreshAsync();
            Assert.Empty(restarted.OpenForInjection());
        }

        [Fact]
        public async Task AlternateRegistriesMergeAndPersistApprovals() {
            const string alternate = "https://example.com/registry/dll_db";
            Index(Release());
            var other = Release("OtherPlugin");
            var info = new PluginInfo("Other", "Description", ["Author"], []);
            var record = new PluginRelease("v1.0.0", other.Sha256, "OtherPlugin.dll", other.DownloadUrl,
                other.Size, DateTimeOffset.Parse("2023-01-01T00:00:00Z"), info, "# Plugin notes");
            _handler.Responses[alternate + "/plugin_list_index.txt"] = "Chiv2-Community/OtherPlugin\n";
            _handler.Responses[alternate + "/packages/Chiv2-Community/OtherPlugin.json"] =
                JsonSerializer.Serialize(new PluginPackage(info, [record]));
            var manager = new DllManager(PluginPath, StatePath, _http, registryUrls: () => [DllManager.DefaultDatabaseUrl, alternate]);
            await manager.RefreshAsync();
            Assert.Equal(2, manager.Releases.Count);
            var registered = manager.Releases.Single(release => release.Name == "OtherPlugin");
            Assert.Equal("# Plugin notes", registered.ReleaseNotesMarkdown);
            manager.SetEnabled(registered, true);
            await manager.PrepareAsync();
            var restarted = new DllManager(PluginPath, StatePath, _http, registryUrls: () => [alternate, DllManager.DefaultDatabaseUrl]);
            Assert.Equal(2, restarted.Releases.Count);
            Assert.True(restarted.IsEnabled(registered));
        }

        [Fact]
        public async Task RegistryChangesInvalidateCachedAndLiveApprovals() {
            Index(Release());
            IReadOnlyList<string> sources = [DllManager.DefaultDatabaseUrl];
            var manager = new DllManager(PluginPath, StatePath, _http, registryUrls: () => sources);
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            sources = [];
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            var restarted = new DllManager(PluginPath, StatePath, _http, registryUrls: () => sources);
            Assert.Empty(restarted.Releases);
            await manager.RefreshAsync();
            Assert.Empty(manager.Releases);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
        }

        [Fact]
        public async Task ConflictingAlternateRegistryPreservesPreviousApprovals() {
            const string alternate = "https://example.com/registry/dll_db";
            Index(Release());
            IReadOnlyList<string> sources = [DllManager.DefaultDatabaseUrl];
            var manager = new DllManager(PluginPath, StatePath, _http, registryUrls: () => sources);
            await manager.RefreshAsync();
            var cached = File.ReadAllText(StatePath + ".index.json");
            var conflicting = Release() with { Sha256 = new string('a', 64) };
            _handler.Responses[alternate + "/plugin_list_index.txt"] = conflicting.Id;
            _handler.Responses[$"{alternate}/packages/{conflicting.Id}.json"] = Package(conflicting.Id, conflicting);
            sources = [DllManager.DefaultDatabaseUrl, alternate];
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.RefreshAsync());
            Assert.Equal(cached, File.ReadAllText(StatePath + ".index.json"));
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
        }

        [Fact]
        public async Task IdenticalRecordsAndModOnlyRegistriesAreSupported() {
            const string alternate = "https://example.com/registry/dll_db";
            const string modOnly = "https://example.com/mod-only/dll_db";
            Index(Release());
            _handler.Responses[alternate + "/plugin_list_index.txt"] = Release().Id;
            _handler.Responses[$"{alternate}/packages/{Release().Id}.json"] = Package(Release().Id, Release());
            _handler.Responses[modOnly + "/plugin_list_index.txt"] = null;
            var manager = new DllManager(PluginPath, StatePath, _http, registryUrls: () => [DllManager.DefaultDatabaseUrl, alternate, modOnly]);
            await manager.RefreshAsync();
            Assert.Single(manager.Releases);
        }

        [Fact]
        public void PluginImagesRoundTripAndAreOptional() {
            var info = new PluginInfo("Plugin", "Description", ["Author"], [],
                "https://example.com/icon.png", ["https://example.com/screenshot.png"]);
            var release = Release() with { Info = info };
            var parsed = Assert.Single(DllManager.ParseCachedReleases(JsonSerializer.Serialize(new[] { release })));
            Assert.Equal(info.IconUrl, parsed.Info!.IconUrl);
            Assert.Equal(info.ImageUrls, parsed.Info.ImageUrls);
            var optional = new PluginInfo("Plugin", "Description", ["Author"], []);
            optional.Validate();
            Assert.Null(optional.IconUrl);
            Assert.Null(optional.ImageUrls);
        }

        [Theory]
        [InlineData("http://example.com/image.png")]
        [InlineData("file:///image.png")]
        [InlineData("https://user:password@example.com/image.png")]
        public void InvalidPluginImagesAreRejected(string url) {
            Assert.Throws<InvalidDataException>(() => new PluginInfo("Plugin", "Description", ["Author"], [], url).Validate());
            Assert.Throws<InvalidDataException>(() => new PluginInfo("Plugin", "Description", ["Author"], [], null, [url]).Validate());
        }

        [Fact]
        public async Task PluginDependenciesMustBeExplicitlyEnabledAndLoadFirst() {
            var info = new PluginInfo("Display Name", "Description", ["Author"],
                [new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Chiv2-Community/OtherPlugin", ">=1.0.0,<2.0.0")]);
            var plugin = Release() with { Info = info };
            var other = Release("OtherPlugin");
            var incompatible = Release("OtherPlugin", "2.0.0");
            Index(plugin, other, incompatible);
            var manager = Manager();
            await manager.RefreshAsync();
            Assert.Equal("Display Name", manager.Releases[0].Info!.Name);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
            manager.SetEnabled(incompatible, true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            manager.SetEnabled(other, true);
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try {
                Assert.Equal(new[] { "OtherPlugin.dll", "UnchainedPlugin.dll" }, files.Select(file => Path.GetFileName(file.Path)));
            }
            finally { foreach (var file in files) file.Dispose(); }
        }

        [Fact]
        public async Task PluginModDependenciesAreCheckedAgainBeforeInjection() {
            var plugin = Release() with {
                Info = new PluginInfo("Plugin", "Description", ["Author"], [],
                ModDependencies: [new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Test/Pak", "1.0.0")])
            };
            Index(plugin);
            var enabledMods = new List<UnchainedLauncher.Core.JsonModels.ModMetadata.Release>();
            var manager = new DllManager(PluginPath, StatePath, _http, () => enabledMods);
            await manager.RefreshAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            var info = new UnchainedLauncher.Core.JsonModels.ModMetadata.ModInfo("https://github.com/Test/Pak", "Pak", "Description", null, null, [], ["Author"],
                ModDependencies: [], PluginDependencies: []);
            enabledMods.Add(new UnchainedLauncher.Core.JsonModels.ModMetadata.Release("v1.0.0", "hash", "Pak.pak", DateTime.UtcNow, info, null!, null));
            await manager.PrepareAsync();
            var selected = manager.OpenForInjection();
            try { Assert.Single(selected); }
            finally { foreach (var file in selected) file.Dispose(); }
            enabledMods.Clear();
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
        }

        [Fact]
        public async Task CircularDependenciesFailBeforeDownloadsOrInjection() {
            var first = Release() with {
                Info = new PluginInfo("First", "Description", ["Author"],
                [new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Chiv2-Community/OtherPlugin", "1.0.0")])
            };
            var second = Release("OtherPlugin") with {
                Info = new PluginInfo("Second", "Description", ["Author"],
                [new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Chiv2-Community/UnchainedPlugin", "1.0.0")])
            };
            Index(first, second);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(manager.Releases.Single(release => release.Id == second.Id), true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
        }

        [Theory]
        [InlineData("1.2.0", "^1.0.0", true)]
        [InlineData("2.0.0", "^1.0.0", false)]
        [InlineData("0.2.5", "^0.2.0", true)]
        [InlineData("0.3.0", "^0.2.0", false)]
        [InlineData("1.0.0-RC2", ">=1.0.0", false)]
        public void PluginDependencyRangesUseSemver(string version, string range, bool expected) {
            Assert.Equal(expected, PluginInfo.MatchesVersion(version, range));
        }

        private string Package(string id, params DllRelease[] releases) => JsonSerializer.Serialize(new PluginPackage(
            releases.OrderByDescending(release => release.ReleaseDate).First(release => release.Info != null).Info!,
            releases.Select(release => new PluginRelease(release.Tag ?? release.Version, release.Sha256,
                release.DllFileName, release.DownloadUrl, release.Size, release.ReleaseDate, release.Info, release.ReleaseNotesMarkdown)).ToArray()));

        private void Packages(params DllRelease[] releases) {
            _handler.Responses[DllManager.DefaultPackageListUrl] = string.Join("\n", releases.Select(release => release.Id).Distinct());
            foreach (var group in releases.GroupBy(release => release.Id))
                _handler.Responses[$"{DllManager.DefaultDatabaseUrl}/packages/{group.Key}.json"] = Package(group.Key, group.ToArray());
            _handler.Binary = _binary;
        }

        private DllRelease ModernRelease(string name = "UnchainedPlugin", string target = "shared", string version = "1.0.0") =>
            Release(name, version) with {
                Info = new PluginInfo("Display " + name, "Description", ["Author"], RepoUrl: "https://github.com/Chiv2-Community/" + name, Target: target),
                Tag = "v" + version,
                DllFileName = name + "-native.dll",
                ReleaseDate = DateTimeOffset.Parse("2026-03-23T15:37:46+00:00"),
                ReleaseNotesMarkdown = "Release notes"
            };

        [Fact]
        public async Task PackageRefreshPreservesPinsAndCachedApprovals() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            var modern = ModernRelease();
            Packages(modern);
            await manager.RefreshAsync();
            Assert.True(manager.IsEnabled(modern));
            Assert.Equal(modern.Tag, Assert.Single(manager.Releases).Tag);
            Assert.Equal("shared", Assert.Single(manager.Releases).Info!.Target);
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try { Assert.Equal(modern.DllFileName, Path.GetFileName(Assert.Single(files).Path)); }
            finally { foreach (var file in files) file.Dispose(); }
            _handler.Fail = true;
            var cached = Manager();
            Assert.True(cached.IsEnabled(Assert.Single(cached.Releases)));
            await cached.PrepareAsync();
        }

        [Fact]
        public async Task EmptyPackageListRevokesApprovals() {
            var release = ModernRelease();
            Packages(release);
            var manager = Manager();
            await manager.RefreshAsync();
            _handler.Responses[DllManager.DefaultPackageListUrl] = "";
            await manager.RefreshAsync();
            Assert.Empty(manager.Releases);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
        }

        [Fact]
        public async Task LaunchTargetsFilterDownloadsAndInjectionWithoutChangingSelections() {
            var shared = ModernRelease();
            var client = ModernRelease("ClientPlugin", "client");
            var server = ModernRelease("ServerPlugin", "server");
            Packages(shared, client, server);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(manager.Releases.Single(release => release.Id == client.Id), true);
            manager.SetEnabled(manager.Releases.Single(release => release.Id == server.Id), true);
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try { Assert.Equal(new[] { client.DllFileName, shared.DllFileName }.Order(), files.Select(file => Path.GetFileName(file.Path)).Order()); }
            finally { foreach (var file in files) file.Dispose(); }
            Assert.DoesNotContain(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories), file => Path.GetFileName(file) == server.DllFileName);
            if (!OperatingSystem.IsWindows()) {
                await Assert.ThrowsAsync<PlatformNotSupportedException>(() => manager.PrepareAsync(server: true));
                Assert.Contains(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories), file => Path.GetFileName(file) == client.DllFileName);
                return;
            }
            await manager.PrepareAsync(server: true);
            files = manager.OpenForInjection(server: true);
            try { Assert.Equal(new[] { server.DllFileName, shared.DllFileName }.Order(), files.Select(file => Path.GetFileName(file.Path)).Order()); }
            finally { foreach (var file in files) file.Dispose(); }
            // Restore the requested side from cache without changing selections.
            await manager.PrepareAsync(server: false, allowDownloads: false);
            files = manager.OpenForInjection(server: false);
            try { Assert.Equal(new[] { client.DllFileName, shared.DllFileName }.Order(), files.Select(file => Path.GetFileName(file.Path)).Order()); }
            finally { foreach (var file in files) file.Dispose(); }
            Assert.True(manager.IsEnabled(manager.Releases.Single(release => release.Id == client.Id)));
            Assert.True(manager.IsEnabled(manager.Releases.Single(release => release.Id == server.Id)));
        }

        [Fact]
        public async Task IncompatibleDependencyTargetFailsBeforeDownload() {
            var client = ModernRelease("OtherPlugin", "client");
            var shared = ModernRelease() with {
                Info = ModernRelease().Info! with {
                    PluginDependencies = [new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Chiv2-Community/OtherPlugin", "1.0.0")]
                }
            };
            Packages(shared, client);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(manager.Releases.Single(release => release.Id == client.Id), true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync(server: true));
            Assert.False(Directory.Exists(PluginPath));
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection(server: true));
            await manager.PrepareAsync(server: false);
        }

        [Fact]
        public async Task OppositeSidePakRequirementsDoNotBlockClientLaunch() {
            var shared = ModernRelease();
            var server = ModernRelease("ServerPlugin", "server");
            server = server with {
                Info = server.Info! with {
                    ModDependencies = [new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Org/Pak.Mod", "1.0.0")]
                }
            };
            Packages(shared, server);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(manager.Releases.Single(release => release.Id == server.Id), true);
            await manager.PrepareAsync(server: false);
            var files = manager.OpenForInjection(server: false);
            try { Assert.Single(files); }
            finally { foreach (var file in files) file.Dispose(); }
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync(server: true));
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection(server: true));
        }

        [Fact]
        public void PackagesPermitApprovedHistoricalNullMetadataAndDefaultSharedTarget() {
            var latest = ModernRelease();
            var historical = Release(version: "0.5.0") with { Info = null };
            var json = Package(latest.Id, latest, historical);
            var releases = DllManager.ParsePackage(json, latest.Id);
            Assert.Equal(2, releases.Count);
            Assert.Null(releases.Single(release => release.Version == "0.5.0").Info);
            Assert.Null(releases.Single(release => release.Version == "0.5.0").DllFileName);
            var minimalInfo = JsonSerializer.Deserialize<PluginInfo>("""{"name":"Plugin","description":"Test","authors":["Author"]}""")!;
            minimalInfo.Validate();
            Assert.Equal("shared", minimalInfo.Target);
        }

        [Fact]
        public void PackageInfoComparisonUsesSchemaDefaultsAndIgnoresSchemaAnnotation() {
            var release = ModernRelease() with {
                Info = ModernRelease().Info! with {
                    Schema = "https://example.test/plugin.schema.json",
                    PluginDependencies = [],
                    ModDependencies = [],
                    ImageUrls = []
                }
            };
            var json = JsonSerializer.Serialize(new PluginPackage(ModernRelease().Info!, [new PluginRelease(release.Tag!, release.Sha256,
                release.DllFileName, release.DownloadUrl, release.Size, release.ReleaseDate, release.Info, null)]));
            Assert.Single(DllManager.ParsePackage(json, release.Id));
        }

        [Theory]
        [InlineData("both")]
        [InlineData("Client")]
        [InlineData("")]
        [InlineData(null)]
        public void InvalidPluginTargetsAreRejected(string? target) {
            var release = ModernRelease() with { Info = ModernRelease().Info! with { Target = target! } };
            Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage(Package(release.Id, release), release.Id));
        }

        [Fact]
        public void PackageValidationRejectsIdentityMismatchMissingFieldsAndDuplicates() {
            var release = ModernRelease();
            var json = Package(release.Id, release);
            Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage(json, "Another/Plugin"));
            Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage(Package(release.Id, release, release), release.Id));
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
            node["releases"]![0]!.AsObject().Remove("info");
            Assert.Throws<JsonException>(() => DllManager.ParsePackage(node.ToJsonString(), release.Id));
            Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage("""{"latest_release_info":null,"releases":[]}""", release.Id));
        }

        [Fact]
        public void PakDependenciesAllowDottedRepositoriesButPluginsDoNot() {
            var dependency = new UnchainedLauncher.Core.JsonModels.ModMetadata.Dependency("https://github.com/Org/Pak.Mod", "^1.0.0");
            new PluginInfo("Plugin", "Description", ["Author"], ModDependencies: [dependency]).Validate();
            Assert.Throws<InvalidDataException>(() => new PluginInfo("Plugin", "Description", ["Author"], PluginDependencies: [dependency]).Validate());
            Assert.Throws<InvalidDataException>(() => new PluginInfo("Plugin", "Description", ["Author"],
                ModDependencies: [dependency with { RepoUrl = "https://github.com/Org/.." }]).Validate());
        }

        [Theory]
        [InlineData("null")]
        [InlineData("invalid")]
        [InlineData("duplicate")]
        public void CacheAndPackageShareReleaseValidation(string failure) {
            var release = ModernRelease();
            var node = System.Text.Json.Nodes.JsonNode.Parse(Package(release.Id, release))!;
            var releases = node["releases"]!.AsArray();
            switch (failure) {
                case "null": releases.Add((System.Text.Json.Nodes.JsonNode?)null); break;
                case "invalid": releases[0]!["hash"] = "invalid"; break;
                case "duplicate": releases.Add(releases[0]!.DeepClone()); break;
            }
            Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage(node.ToJsonString(), release.Id));
            DllRelease?[] entries = failure switch {
                "null" => [release, null],
                "invalid" => [release with { Sha256 = "invalid" }],
                _ => [release, release with { Organization = release.Organization.ToLowerInvariant() }]
            };
            Assert.Throws<InvalidDataException>(() => DllManager.ParseCachedReleases(JsonSerializer.Serialize(entries)));
        }

        [Fact]
        public async Task DisabledDownloadsRequireExistingValidatedFilesAndWorkOffline() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync(allowDownloads: false));
            Assert.False(Directory.Exists(PluginPath));
            await manager.PrepareAsync();
            _handler.Fail = true;
            await manager.PrepareAsync(allowDownloads: false);
        }

        [Fact]
        public async Task UpdateCandidatesRespectPrereleasePermissionLaunchTargetAndEnabledSelection() {
            var current = ModernRelease();
            Packages(current);
            var manager = Manager();
            await manager.RefreshAsync();
            Packages(current, ModernRelease(version: "2.0.0"), ModernRelease(target: "server", version: "3.0.0"),
                ModernRelease(target: "client", version: "4.0.0-RC1"), ModernRelease("DisabledPlugin", version: "10.0.0"));
            await manager.RefreshAsync();
            Assert.Equal("2.0.0", Assert.Single(manager.GetUpdateCandidates(server: false, allowUnstable: false)).Latest.Version);
            Assert.Equal("4.0.0-RC1", Assert.Single(manager.GetUpdateCandidates(server: false, allowUnstable: true)).Latest.Version);
            Assert.Equal("3.0.0", Assert.Single(manager.GetUpdateCandidates(server: true, allowUnstable: true)).Latest.Version);
            Assert.True(manager.IsEnabled(current)); // Merely checking does not change the pin.
        }

        private sealed class UpdateDialogue(bool approve) : UnchainedLauncher.Core.Services.IUserDialogueSpawner {
            public List<UnchainedLauncher.Core.Services.DependencyUpdate> Updates { get; } = [];
            public List<string> Messages { get; } = [];
            public void DisplayMessage(string message) => Messages.Add(message);
            public UnchainedLauncher.Core.Services.UserDialogueChoice DisplayYesNoMessage(string message, string caption) =>
                approve ? UnchainedLauncher.Core.Services.UserDialogueChoice.Yes : UnchainedLauncher.Core.Services.UserDialogueChoice.No;
            public UnchainedLauncher.Core.Services.UserDialogueChoice? DisplayUpdateMessage(string titleText, string messageText,
                string yesButtonText, string noButtonText, string? cancelButtonText, IEnumerable<UnchainedLauncher.Core.Services.DependencyUpdate> updates) {
                Updates.AddRange(updates);
                return DisplayYesNoMessage(messageText, titleText);
            }
            public Action DisplayProgress(UnchainedLauncher.Core.Utilities.MemoryProgress progress) => () => { };
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task LaunchSettingsControlConfirmedAutomaticUpdates(bool allowUnstable, bool approve) {
            var current = Release();
            Index(current);
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            Index(current, Release(version: "2.0.0+build.abc"), Release(version: "3.0.0-RC1+build.abc"));
            var dialogue = new UpdateDialogue(approve);
            var preparer = Installer(manager, dialogue);
            var options = new UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions([], LanguageExt.Option<string>.None, "",
                true, allowUnstable, LanguageExt.Option<string>.None,
                LanguageExt.Option<UnchainedLauncher.Core.Services.Processes.Chivalry.ServerLaunchOptions>.None);
            Assert.True((await preparer.PrepareLaunch(options)).IsSome);
            var expectedVersion = allowUnstable ? "3.0.0-RC1+build.abc" : "2.0.0+build.abc";
            Assert.Equal(expectedVersion, Assert.Single(dialogue.Updates).LatestVersion);
            Assert.Equal($"https://github.com/{current.Id}/releases/tag/{Uri.EscapeDataString(expectedVersion)}",
                Assert.Single(dialogue.Updates).ReleaseUrl);
            Assert.Equal(approve ? expectedVersion : current.Version, Assert.Single(manager.Releases.Where(manager.IsEnabled)).Version);
            Assert.Empty(dialogue.Messages);
        }

        [Fact]
        public async Task DisabledAutomaticUpdatesSkipRefreshOffersAndDownloads() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            _handler.Fail = true;
            var dialogue = new UpdateDialogue(true);
            var preparer = Installer(manager, dialogue);
            var options = new UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions([], LanguageExt.Option<string>.None, "",
                false, false, LanguageExt.Option<string>.None,
                LanguageExt.Option<UnchainedLauncher.Core.Services.Processes.Chivalry.ServerLaunchOptions>.None);
            Assert.True((await preparer.PrepareLaunch(options)).IsNone);
            Assert.Empty(dialogue.Updates);
            Assert.Contains("downloads are disabled", Assert.Single(dialogue.Messages));
            _handler.Fail = false;
            await manager.PrepareAsync();
            _handler.Fail = true;
            Assert.True((await preparer.PrepareLaunch(options)).IsSome);
            Assert.Empty(dialogue.Updates);
        }

        private void Index(params DllRelease[] releases) {
            Packages(releases);
        }

        [Theory]
        [InlineData(null, "1.0.0%2Bbuild.abc")]
        [InlineData("v1.0.0+build.abc", "v1.0.0%2Bbuild.abc")]
        public void ReleaseUrlEscapesOriginalTagOrFallbackWithoutChangingRegistryJson(string? tag, string encodedTag) {
            var release = Release(version: "1.0.0+build.abc") with { Tag = tag };
            release.Validate();
            Assert.Equal($"https://github.com/{release.Id}/releases/tag/{encodedTag}", release.GithubReleaseUrl);
            var json = JsonSerializer.Serialize(release);
            Assert.DoesNotContain("GithubReleaseUrl", json);
            Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<DllRelease>(json)));
        }

        [Theory]
        [InlineData(null, "UnchainedPlugin.dll")]
        [InlineData("CustomPlugin.dll", "CustomPlugin.dll")]
        public void EffectiveFileNamePreservesAssetOrLegacyFallbackWithoutChangingRegistryJson(string? fileName, string expected) {
            var release = Release() with { DllFileName = fileName };
            release.Validate();
            Assert.Equal(expected, release.EffectiveFileName);
            var json = JsonSerializer.Serialize(release);
            Assert.DoesNotContain("EffectiveFileName", json);
            Assert.Equal(json, JsonSerializer.Serialize(JsonSerializer.Deserialize<DllRelease>(json)));
        }

        [Fact]
        public async Task DefaultPluginOnlyAndLooseFilesIgnored() {
            Index(Release(), Release("OtherPlugin"));
            Directory.CreateDirectory(PluginPath);
            File.WriteAllText(Path.Combine(PluginPath, "arbitrary.dll"), "unregistered");
            var manager = Manager();
            await manager.RefreshAsync();
            Assert.True(manager.IsEnabled(Release()));
            Assert.False(manager.IsEnabled(Release("OtherPlugin")));
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try {
                Assert.Single(files);
                Assert.Equal("UnchainedPlugin.dll", Path.GetFileName(files[0].Path));
                Assert.DoesNotContain("arbitrary", files[0].Path);
            }
            finally { foreach (var file in files) file.Dispose(); }
        }

        [Fact]
        public async Task AdditionalPluginCanBeEnabledAndDefaultDisabledAcrossRestart() {
            var plugin = Release();
            var other = Release("OtherPlugin");
            Index(plugin, other);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(other, true);
            manager.SetEnabled(plugin, false);
            manager = Manager();
            Assert.False(manager.IsEnabled(plugin));
            Assert.True(manager.IsEnabled(other));
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try { Assert.Equal("OtherPlugin.dll", Path.GetFileName(Assert.Single(files).Path)); }
            finally { foreach (var file in files) file.Dispose(); }
        }

        [Fact]
        public async Task InjectionIgnoresDisabledInstalledDllsAndStraysInManagedDirectories() {
            var plugin = Release();
            var other = Release("OtherPlugin");
            Index(plugin, other);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(other, true);
            await manager.PrepareAsync();
            var installed = manager.OpenForInjection();
            string pluginPath;
            string otherPath;
            try {
                pluginPath = installed.Single(file => Path.GetFileName(file.Path) == "UnchainedPlugin.dll").Path;
                otherPath = installed.Single(file => Path.GetFileName(file.Path) == "OtherPlugin.dll").Path;
            }
            finally { foreach (var file in installed) file.Dispose(); }
            // Even byte-identical loose DLLs beside an approved DLL are not selected.
            File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(pluginPath)!, "stray.dll"), _binary);
            File.WriteAllBytes(Path.Combine(PluginPath, "UnchainedPlugin.dll"), _binary);
            manager.SetEnabled(other, false);
            Assert.True(File.Exists(otherPath));
            var selected = manager.OpenForInjection();
            try { Assert.Equal(pluginPath, Assert.Single(selected).Path); }
            finally { foreach (var file in selected) file.Dispose(); }

            manager.SetEnabled(plugin, false);
            Assert.Empty(manager.OpenForInjection());
            // An empty managed selection never invokes native injection, even
            // when DLLs remain on disk. This also runs on non-Windows hosts.
            Assert.True(new UnchainedLauncher.Core.Services.Processes.DllInjector(manager)
                .Inject(System.Diagnostics.Process.GetCurrentProcess()));
        }

        [Fact]
        public async Task InjectorRejectsTamperingWithoutFallingBackToLooseDlls() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var selected = manager.OpenForInjection();
            string path;
            try { path = Assert.Single(selected).Path; }
            finally { foreach (var file in selected) file.Dispose(); }
            File.WriteAllBytes(Path.Combine(PluginPath, "UnchainedPlugin.dll"), _binary);
            File.WriteAllText(path, "tampered");
            Assert.False(new UnchainedLauncher.Core.Services.Processes.DllInjector(manager)
                .Inject(System.Diagnostics.Process.GetCurrentProcess()));
            File.Delete(path);
            Assert.False(new UnchainedLauncher.Core.Services.Processes.DllInjector(manager)
                .Inject(System.Diagnostics.Process.GetCurrentProcess()));
        }

        [Fact]
        public async Task VersionsStayPinnedUntilExplicitlyChanged() {
            var first = Release();
            Index(first);
            var manager = Manager();
            await manager.RefreshAsync();
            var second = Release(version: "2.0.0");
            Index(first, second);
            await manager.RefreshAsync();
            Assert.True(manager.IsEnabled(first));
            Assert.False(manager.IsEnabled(second));
            manager.SetEnabled(second, true);
            Assert.False(manager.IsEnabled(first));
            Assert.True(manager.IsEnabled(second));
        }

        [Fact]
        public async Task SwitchingVersionsRestoresExternalCacheWithoutDownloading() {
            var first = Release();
            var nextBytes = Encoding.UTF8.GetBytes("second registered DLL");
            var second = Release(version: "2.0.0") with {
                Sha256 = Convert.ToHexString(SHA256.HashData(nextBytes)).ToLowerInvariant(),
                Size = nextBytes.Length
            };
            Index(first, second);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(first, true);
            await manager.PrepareAsync();
            _handler.Binary = nextBytes;
            manager.SetEnabled(second, true);
            if (!OperatingSystem.IsWindows()) {
                await Assert.ThrowsAsync<PlatformNotSupportedException>(() => manager.PrepareAsync());
                Assert.Equal(_binary, File.ReadAllBytes(Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories))));
                return;
            }
            await manager.PrepareAsync();
            Assert.Equal(nextBytes, File.ReadAllBytes(Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories))));
            Assert.False(Directory.Exists(Path.Combine(PluginPath, ".cache")));
            _handler.Fail = true;
            manager = Manager();
            manager.SetEnabled(first, true);
            await manager.PrepareAsync(allowDownloads: false);
            var files = manager.OpenForInjection();
            try { Assert.Equal(_binary, File.ReadAllBytes(Assert.Single(files).Path)); }
            finally { foreach (var file in files) file.Dispose(); }
            Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(_dir, ".cache", "dlls"), "*.dll", SearchOption.AllDirectories).Length);
        }

        [Fact]
        public async Task MigratesOnlyRegisteredLegacyManagedFilesAndPreservesUnknownFiles() {
            var release = Release();
            Index(release);
            var legacy = Path.Combine(PluginPath, "Managed", release.Organization, release.Name, release.Sha256, "UnchainedPlugin.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
            File.WriteAllBytes(legacy, _binary);
            var unknownName = Path.Combine(Path.GetDirectoryName(legacy)!, "unknown.dll");
            File.WriteAllBytes(unknownName, _binary);
            var unknownVersion = Path.Combine(PluginPath, "Managed", release.Organization, release.Name, new string('0', 64), "UnchainedPlugin.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(unknownVersion)!);
            File.WriteAllText(unknownVersion, "unregistered version");
            var loose = Path.Combine(PluginPath, "UnchainedPlugin.dll");
            File.WriteAllText(loose, "unregistered root DLL");
            var manager = Manager();
            await manager.RefreshAsync();
            _handler.Fail = true;
            if (!OperatingSystem.IsWindows()) {
                await Assert.ThrowsAsync<PlatformNotSupportedException>(() => manager.PrepareAsync(allowDownloads: false));
                Assert.Equal(_binary, File.ReadAllBytes(legacy));
                Assert.Equal(_binary, File.ReadAllBytes(unknownName));
                Assert.Equal("unregistered version", File.ReadAllText(unknownVersion));
                Assert.Equal("unregistered root DLL", File.ReadAllText(loose));
                return;
            }
            await manager.PrepareAsync(allowDownloads: false);
            Assert.False(File.Exists(legacy));
            Assert.Equal(_binary, File.ReadAllBytes(unknownName));
            Assert.Equal("unregistered version", File.ReadAllText(unknownVersion));
            Assert.Equal("unregistered root DLL", File.ReadAllText(loose));
            Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".cache", "dlls"), "*.dll", SearchOption.AllDirectories));
            var files = manager.OpenForInjection();
            try { Assert.Equal(_binary, File.ReadAllBytes(Assert.Single(files).Path)); }
            finally { foreach (var file in files) file.Dispose(); }
        }

        [Fact]
        public async Task DisabledManagedFilesAreCachedButUnregisteredVersionsStayInPlace() {
            var release = Release();
            Index(release);
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var installed = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            manager.Disable(release.Id);
            if (!OperatingSystem.IsWindows()) {
                await Assert.ThrowsAsync<PlatformNotSupportedException>(() => manager.PrepareAsync(allowDownloads: false));
                Assert.Equal(_binary, File.ReadAllBytes(installed));
                Assert.Empty(manager.OpenForInjection());
                File.WriteAllText(installed, "unregistered version");
                await manager.PrepareAsync(allowDownloads: false);
                Assert.Equal("unregistered version", File.ReadAllText(installed));
                return;
            }
            await manager.PrepareAsync(allowDownloads: false);
            Assert.False(File.Exists(installed));
            Assert.Empty(manager.OpenForInjection());
            File.WriteAllText(installed, "unregistered version");
            await manager.PrepareAsync(allowDownloads: false);
            Assert.Equal("unregistered version", File.ReadAllText(installed));
            Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".cache", "dlls"), "*.dll", SearchOption.AllDirectories));
            manager.SetEnabled(release, true);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync());
            Assert.Equal("unregistered version", File.ReadAllText(installed));
        }

        [Fact]
        public async Task FailedDownloadDoesNotChangeInstalledManagedSet() {
            var first = Release();
            var second = Release(version: "2.0.0") with { Sha256 = new string('b', 64) };
            Index(first, second);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(first, true);
            await manager.PrepareAsync();
            var installed = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            manager.SetEnabled(second, true);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync());
            Assert.Equal(_binary, File.ReadAllBytes(installed));
            Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(Path.Combine(_dir, ".cache"), "*.tmp", SearchOption.AllDirectories));
        }

        [Fact]
        public async Task SelectionChangesDuringDownloadDoNotPublishOrArchiveDlls() {
            var first = Release();
            var nextBytes = Encoding.UTF8.GetBytes("second registered DLL");
            var second = Release(version: "2.0.0") with {
                Sha256 = Convert.ToHexString(SHA256.HashData(nextBytes)).ToLowerInvariant(),
                Size = nextBytes.Length
            };
            Index(first, second);
            var manager = Manager();
            await manager.RefreshAsync();
            manager.SetEnabled(first, true);
            await manager.PrepareAsync();
            var installed = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            manager.SetEnabled(second, true);
            _handler.Binary = nextBytes;
            _handler.OnBinaryRequest = () => manager.Disable(second.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            Assert.Equal(_binary, File.ReadAllBytes(installed));
            Assert.Empty(manager.EnabledSelections);
        }

        [Fact]
        public async Task CorruptCacheCannotBeRestoredOrInjected() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var installed = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            File.Delete(installed);
            var cache = Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".cache"), "*.dll", SearchOption.AllDirectories));
            File.WriteAllText(cache, "tampered");
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync(allowDownloads: false));
            Assert.False(File.Exists(installed));
            Assert.Throws<FileNotFoundException>(() => manager.OpenForInjection());
        }

        [Fact]
        public async Task RevokedManagedReleaseIsLeftInPlaceAndNeverMovedToCache() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var installed = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            var cached = Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".cache"), "*.dll", SearchOption.AllDirectories));
            File.Delete(cached);
            Index();
            await manager.RefreshAsync();
            manager.Disable(Release().Id);
            await manager.PrepareAsync(allowDownloads: false);
            Assert.Equal(_binary, File.ReadAllBytes(installed));
            Assert.Empty(Directory.GetFiles(Path.Combine(_dir, ".cache"), "*.dll", SearchOption.AllDirectories));
            Assert.Empty(manager.OpenForInjection());
        }

        [Fact]
        public async Task LooseRegisteredBytesAreNotAdoptedAsManagedFiles() {
            Index(Release());
            Directory.CreateDirectory(PluginPath);
            var loose = Path.Combine(PluginPath, "UnchainedPlugin.dll");
            File.WriteAllBytes(loose, _binary);
            var manager = Manager();
            await manager.RefreshAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync(allowDownloads: false));
            Assert.Equal(_binary, File.ReadAllBytes(loose));
            await manager.PrepareAsync();
            manager.Disable(Release().Id);
            if (!OperatingSystem.IsWindows()) {
                await Assert.ThrowsAsync<PlatformNotSupportedException>(() => manager.PrepareAsync(allowDownloads: false));
                Assert.Equal(_binary, File.ReadAllBytes(loose));
                return;
            }
            await manager.PrepareAsync(allowDownloads: false);
            Assert.Equal(_binary, File.ReadAllBytes(loose));
            Assert.Equal(loose, Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories)));
        }

        [Fact]
        public void CacheMustBeOutsidePluginDirectory() {
            Assert.Throws<ArgumentException>(() => new DllManager(PluginPath, StatePath, _http, cacheDirectory: PluginPath));
            Assert.Throws<ArgumentException>(() => new DllManager(PluginPath, StatePath, _http,
                cacheDirectory: Path.Combine(PluginPath, ".cache")));
        }

        [Fact]
        public async Task ActivePublicationCollisionPreservesUnknownFileAndBlocksPreparation() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var installed = Assert.Single(Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories));
            var cache = Assert.Single(Directory.GetFiles(Path.Combine(_dir, ".cache"), "*.dll", SearchOption.AllDirectories));
            File.Delete(installed);
            var reached = false;
            Action<string> publishing = path => {
                reached = true;
                Assert.Equal(installed, path);
                Assert.False(File.Exists(path));
                // The production absence check and cache validation have completed.
                // A separate writer wins the destination before link/copy publication.
                Task.Run(() => File.WriteAllText(path, "unknown user version")).GetAwaiter().GetResult();
            };
            var prepare = typeof(DllManager).GetMethod("PrepareAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            await Assert.ThrowsAsync<IOException>(() => (Task)prepare.Invoke(manager, [false, false, publishing, CancellationToken.None, null])!);
            Assert.True(reached);
            Assert.Equal("unknown user version", File.ReadAllText(installed));
            Assert.Equal(_binary, File.ReadAllBytes(cache));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(installed)!, "*.tmp"));
            Assert.Throws<InvalidDataException>(() => manager.OpenForInjection());
        }

        private static void ArchiveAtPublication(string source, string cache, DllRelease release, Action published) {
            // Exercise exactly the helper used by PrepareAsync, not a simulated
            // lock or pathname-delete algorithm. Reflection keeps this seam private.
            var copy = typeof(DllManager).GetMethod("CopyValidated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            try { copy.Invoke(null, [source, cache, release, true, published, null, true]); }
            catch (System.Reflection.TargetInvocationException error) {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
            }
        }

        [Theory]
        [InlineData("write")]
        [InlineData("replace")]
        [InlineData("delete")]
        public void ArchiveProtectsValidatedIdentityAfterCachePublication(string operation) {
            if (!OperatingSystem.IsWindows()) return;
            var source = Path.Combine(_dir, "approved.dll");
            var cache = Path.Combine(_dir, "cache", "approved.dll");
            var replacement = Path.Combine(_dir, "replacement.dll");
            File.WriteAllBytes(source, _binary);
            File.WriteAllText(replacement, "unknown user version");
            var reached = false;
            ArchiveAtPublication(source, cache, Release(), () => {
                reached = true;
                Assert.Equal(_binary, File.ReadAllBytes(cache));
                // A separate writer reaches the original vulnerable boundary
                // deterministically, without sleeps or filesystem watcher timing.
                Task.Run(() => {
                    var error = Record.Exception(() => {
                        switch (operation) {
                            case "write": File.WriteAllText(source, "unknown user version"); break;
                            case "replace": File.Move(replacement, source, true); break;
                            default: File.Delete(source); break;
                        }
                    });
                    Assert.True(error is IOException or UnauthorizedAccessException, $"Writer was not blocked: {error}");
                }).GetAwaiter().GetResult();
                using var reader = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                DllManager.ValidateBytes(reader, Release());
            });
            Assert.True(reached);
            Assert.False(File.Exists(source));
            Assert.Equal(_binary, File.ReadAllBytes(cache));
            Assert.Equal("unknown user version", File.ReadAllText(replacement));
            File.Move(replacement, source);
            Assert.Equal("unknown user version", File.ReadAllText(source));
        }

        [Fact]
        public void ArchiveNeverDeletesOnValidationOrPublicationFailure() {
            if (!OperatingSystem.IsWindows()) return;
            var source = Path.Combine(_dir, "approved.dll");
            var cache = Path.Combine(_dir, "cache", "approved.dll");
            File.WriteAllText(source, "unknown user version");
            Assert.Throws<InvalidDataException>(() => ArchiveAtPublication(source, cache, Release(), () => Assert.True(false)));
            Assert.Equal("unknown user version", File.ReadAllText(source));
            Assert.False(File.Exists(cache));
            File.WriteAllBytes(source, _binary);
            // An existing directory makes the real atomic cache publication fail.
            Directory.CreateDirectory(cache);
            var error = Record.Exception(() => ArchiveAtPublication(source, cache, Release(), () => Assert.True(false)));
            Assert.True(error is IOException or UnauthorizedAccessException, $"Cache publication unexpectedly succeeded: {error}");
            Assert.Equal(_binary, File.ReadAllBytes(source));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(cache)!, "*.tmp"));
        }

        [Fact]
        public async Task DefaultSelectsLatestStableSemanticVersion() {
            Index(Release(version: "2.0.0"), Release(version: "10.0.0"), Release(version: "11.0.0-rc.1"));
            var manager = Manager();
            await manager.RefreshAsync();
            Assert.True(manager.IsEnabled(Release(version: "10.0.0")));
        }

        [Fact]
        public async Task OfflineCachedMetadataAndValidatedBinaryWork() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            _handler.Fail = true;
            manager = Manager();
            await Assert.ThrowsAsync<HttpRequestException>(() => manager.RefreshAsync());
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try { Assert.Single(files); }
            finally { foreach (var file in files) file.Dispose(); }
        }

        [Fact]
        public async Task TamperedInstalledBinaryFailsBeforeLaunchAndAtInjection() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var path = Directory.GetFiles(PluginPath, "*.dll", SearchOption.AllDirectories).Single();
            File.WriteAllBytes(path, Enumerable.Repeat((byte)0, _binary.Length).ToArray());
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync());
            Assert.Throws<InvalidDataException>(() => manager.OpenForInjection());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public async Task CorruptTruncatedAndOversizedDownloadsAreNeverInstalled(int mode) {
            Index(Release());
            _handler.Binary = mode switch {
                0 => Enumerable.Repeat((byte)0, _binary.Length).ToArray(),
                1 => _binary[..^1],
                _ => _binary.Concat(new byte[] { 0 }).ToArray()
            };
            var manager = Manager();
            await manager.RefreshAsync();
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.PrepareAsync());
            Assert.False(Directory.Exists(PluginPath));
            var cache = Path.Combine(_dir, ".cache", "dlls");
            Assert.Empty(Directory.GetFiles(cache, "*.dll", SearchOption.AllDirectories));
            Assert.Empty(Directory.GetFiles(cache, "*.tmp", SearchOption.AllDirectories));
        }

        [Fact]
        public async Task RemovedEnabledReleaseFailsClosed() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            Index();
            await manager.RefreshAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
        }

        [Fact]
        public async Task MissingRegistryDoesNotFallBackToLooseDlls() {
            var manager = Manager();
            await Assert.ThrowsAsync<InvalidOperationException>(() => manager.PrepareAsync());
            Assert.Throws<InvalidOperationException>(() => manager.OpenForInjection());
        }

        [Fact]
        public async Task InvalidRefreshPreservesLastValidCache() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            _handler.Responses[$"{DllManager.DefaultDatabaseUrl}/packages/{Release().Id}.json"] = "null";
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.RefreshAsync());
            Assert.Single(manager.Releases);
            Assert.Single(Manager().Releases);
        }

        [Fact]
        public void InvalidMetadataAndDuplicatesRejected() {
            foreach (var invalid in new[] {
                Release() with { Organization = "../escape" }, Release() with { Name = "foo.dll" },
                Release() with { Version = "latest" }, Release() with { DownloadUrl = "http://example.com/a.dll" },
                Release() with { DownloadUrl = "https://example.com/a.pak" },
                Release() with { Sha256 = "bad" }, Release() with { Size = 0 }
            }) {
                Assert.Throws<InvalidDataException>(() => DllManager.ParseCachedReleases(JsonSerializer.Serialize(new[] { invalid })));
            }
            Assert.Throws<InvalidDataException>(() => DllManager.ParseCachedReleases(JsonSerializer.Serialize(new[] { Release(), Release() })));
            Assert.Throws<InvalidDataException>(() => DllManager.ParseCachedReleases(JsonSerializer.Serialize(new[] {
                Release(), Release() with { Name = "UNCHAINEDPLUGIN" }
            })));
        }

        [Fact]
        public async Task UnregisteredSelectionRejected() {
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            Assert.Throws<InvalidOperationException>(() => manager.SetEnabled(Release("Unregistered"), true));
        }

        [Fact]
        public async Task InjectionHandlesPreventModificationOnWindows() {
            if (!OperatingSystem.IsWindows()) return;
            Index(Release());
            var manager = Manager();
            await manager.RefreshAsync();
            await manager.PrepareAsync();
            var files = manager.OpenForInjection();
            try { Assert.Throws<IOException>(() => File.WriteAllText(files[0].Path, "tampered")); }
            finally { foreach (var file in files) file.Dispose(); }
        }

        public void Dispose() { _http.Dispose(); Directory.Delete(_dir, true); }

        private sealed class FixtureHandler : HttpMessageHandler {
            public Dictionary<string, string?> Responses { get; } = new();
            public List<string> Requests { get; } = [];
            public byte[] Binary { get; set; } = [];
            public bool Fail { get; set; }
            public Action? OnBinaryRequest { get; set; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                Requests.Add(request.RequestUri!.AbsoluteUri);
                if (Fail) throw new HttpRequestException("Offline fixture");
                if (Responses.TryGetValue(request.RequestUri!.AbsoluteUri, out var content))
                    return Task.FromResult(new HttpResponseMessage(content == null ? HttpStatusCode.NotFound : HttpStatusCode.OK) {
                        RequestMessage = request,
                        Content = new StringContent(content ?? "")
                    });
                if (request.RequestUri!.AbsoluteUri == DllManager.DefaultPackageListUrl)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
                if (!request.RequestUri.AbsoluteUri.StartsWith("https://example.com/") || !request.RequestUri.AbsolutePath.EndsWith(".dll"))
                    throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
                OnBinaryRequest?.Invoke();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                    RequestMessage = request,
                    Content = new ByteArrayContent(Binary)
                });
            }
        }
    }
}