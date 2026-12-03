using LanguageExt;
using Moq;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

// GUI paks belong to the installation, not to the launch's Saved profile.
public sealed class InstallationModsLaunchPreparerTests : IDisposable {
    private readonly string _root = Path.Combine(Environment.GetEnvironmentVariable("TMPDIR") ?? Path.GetTempPath(),
        "gui-ownership-" + Guid.NewGuid().ToString("N"));
    private string Paks => Path.GetFullPath(Path.Combine(_root, FilePaths.PakDir));
    private string Config => Path.Combine(_root, FilePaths.ModManagerConfigPath);
    private readonly LocalModRegistry _registry;
    private readonly Mock<IUserDialogueSpawner> _dialogue = new();
    private readonly Release _selected;
    private readonly Release _dependency;
    private readonly Release _other;

    public InstallationModsLaunchPreparerTests() {
        Directory.CreateDirectory(Paks);
        File.WriteAllText(Path.Combine(Paks, "pakchunk0-WindowsNoEditor.sig"), "base signature");
        File.WriteAllText(Path.Combine(Paks, "user.pak"), "unknown payload");
        File.WriteAllText(Path.Combine(Paks, "user.sig"), "unknown signature");
        var source = Path.Combine(_root, "payload.pak");
        File.WriteAllText(source, "approved payload " + _root);
        var hash = FileHelpers.Sha512(source).Match(Right: h => h, Left: e => throw new Exception(e.Message));
        Release Release(string name, params Dependency[] dependencies) => new("v1.0.0", hash, "mod.pak", DateTime.UnixEpoch,
            new($"https://github.com/org/{name}", name, "test", null, null, [], [], dependencies.ToList()),
            new([], [], [], [], []), null);
        _dependency = Release("Dependency");
        _selected = Release("Selected", new Dependency("https://github.com/org/Dependency", "v1.0.0"));
        _other = Release("Other");
        _registry = new LocalModRegistry(Path.Combine(_root, "registry"));
        foreach (var release in new[] { _dependency, _selected, _other })
            _registry.AddRelease(release, source).GetAwaiter().GetResult();
        _dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => () => { });
    }

    private ModManager Startup() => LegacyOwnershipMigration.Load(Config, _registry, installationPakDirectory: Paks).Manager;
    private static LaunchOptions Options(string? suffix) => new([], Option<string>.None, "", false, false,
        suffix == null ? Option<string>.None : suffix, Option<ServerLaunchOptions>.None);
    private async Task<bool> Prepare(ModManager manager, string? suffix) {
        Assert.False((await manager.UpdateModsList()).HasErrors);
        var settings = Mock.Of<IUnmanagedPakSettings>(s => s.AlwaysKeepUnmanagedPaks && s.AutomaticallyDownloadPakDependencies);
        IChivalry2LaunchPreparer<LaunchOptions> installer = new Chivalry2ModsInstaller(manager, _dialogue.Object);
        return (await installer
            .Sub(SigPreparer.Create(manager.PakDir, _dialogue.Object)).PrepareLaunch(LaunchInputs.WithPakSettings(Options(suffix), settings))).IsSome;
    }
    private ManagedPak[] Owned(ModManager manager) => ((PakDir)manager.PakDir).ManagedPaks.ToArray();
    private void AssertUnknown() {
        Assert.Equal("unknown payload", File.ReadAllText(Path.Combine(Paks, "user.pak")));
        Assert.Equal("unknown signature", File.ReadAllText(Path.Combine(Paks, "user.sig")));
    }
    private void AssertDurable(ModManager manager) =>
        Assert.Equal(Owned(manager), Owned(new ModManagerCodec(_registry).Deserialize(File.ReadAllText(Config)).Result!));

    [Theory]
    [InlineData(null, "success")]
    [InlineData("unchained", "success")]
    [InlineData("Other", "success")]
    [InlineData("Other", "cancel")]
    [InlineData("Other", "error")]
    [InlineData("Other", "throw-cancel")]
    public async Task AsyncDllPreparationKeepsInstallationManagerAndDoesNotUseCliProfiles(string? suffix, string outcome) {
        var common = _other with {
            Info = _other.Info with {
                RepoUrl = "https://github.com/Chiv2-Community/Unchained-Mods",
                Name = "Unchained-Mods"
            }
        };
        await _registry.AddRelease(common, Path.Combine(_root, "payload.pak"));
        var manager = Startup();
        await manager.UpdateModsList();
        manager.EnableModRelease(ReleaseCoordinates.FromRelease(_other));
        var assets = new ProfileAssetPaths(suffix ?? "unchained", _root);
        using var profileLease = assets.AcquireLease();
        var plugins = Path.GetFullPath(Path.Combine(_root, FilePaths.PluginDir));
        var release = new DllRelease("Chiv2-Community", "UnchainedPlugin", "1.0.0",
            "https://example.test/plugin.dll", Convert.ToHexString(SHA256.HashData([1, 2, 3])).ToLowerInvariant(), 3);
        var handler = new GatedDllHandler(release, outcome);
        using var http = new HttpClient(handler);
        DllManager dll = null!;
        dll = new DllManager(plugins, Path.Combine(_root, "dll-state.json"), http,
            () => LaunchDependencies.SelectedPaks(manager),
            () => ["https://registry.test/dll_db"], assets.DllCache);
        await dll.RefreshAsync();
        var settings = Mock.Of<IUnmanagedPakSettings>(s => s.AlwaysKeepUnmanagedPaks && s.AutomaticallyDownloadPakDependencies);
        var installer = new Chivalry2ModsInstaller(manager, _dialogue.Object, dll);
        var pending = PrepareSaved();
        async Task<Option<LaunchOptions>> PrepareSaved() {
            var inputs = await LaunchInputs.FromSavedAsync(manager, dll, settings, _dialogue.Object,
                Options(suffix) with { CheckForDependencyUpdates = true });
            return await installer.PrepareLaunch(inputs);
        }
        try {
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(Owned(manager));
            Assert.Single(Directory.GetFiles(Paks, "*.pak"));
            Assert.False(Directory.Exists(assets.Paks));
            handler.Finish.SetResult();
            Assert.Equal(outcome == "success", (await pending).IsSome);
            if (outcome == "success") {
                Assert.Equal(new[] { ReleaseCoordinates.FromRelease(common), ReleaseCoordinates.FromRelease(_other) }.Order(),
                    Owned(manager).Select(pak => pak.Coordinates).Order());
                AssertDurable(manager);
                var injection = dll.OpenForInjection();
                try {
                    var file = Assert.Single(injection);
                    Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(file.Path));
                    Assert.StartsWith(OperatingSystem.IsLinux() ? assets.DllCache : plugins, file.Path);
                }
                finally { foreach (var file in injection) file.Dispose(); }
            }
            else {
                Assert.Empty(Owned(manager));
                Assert.False(Directory.Exists(plugins));
            }
            AssertUnknown();
        }
        finally {
            handler.Finish.TrySetResult();
            try { await pending; } catch { }
        }
    }

    private sealed class GatedDllHandler(DllRelease release, string outcome) : HttpMessageHandler {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            if (request.RequestUri!.AbsolutePath.EndsWith("/plugin_list_index.txt"))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };
            if (request.RequestUri.AbsolutePath.EndsWith("/index.json"))
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    RequestMessage = request,
                    Content = new StringContent(JsonSerializer.Serialize(new[] { release }))
                };
            Entered.SetResult();
            await Finish.Task.WaitAsync(cancellationToken);
            if (outcome == "error") throw new HttpRequestException("DLL download failed.");
            if (outcome == "cancel") throw new TaskCanceledException("DLL download cancelled.");
            if (outcome == "throw-cancel") throw new OperationCanceledException("DLL download cancelled.");
            return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent([1, 2, 3]) };
        }
    }

    [Fact]
    public async Task SigningPreservesUnknownSignaturesAndFailsClosed() {
        var directory = Path.Combine(_root, "signing");
        Directory.CreateDirectory(directory);
        var orphan = Path.Combine(directory, "UserBackup.sig");
        File.WriteAllText(orphan, "unknown signature");
        var paks = new PakDir(directory, []);
        var preparer = SigPreparer.Create(paks, _dialogue.Object);
        Assert.True((await preparer.PrepareLaunch(LanguageExt.Unit.Default)).IsSome);
        Assert.Equal("unknown signature", File.ReadAllText(orphan));
        File.WriteAllText(Path.Combine(directory, "unknown.pak"), "payload");
        Assert.True((await preparer.PrepareLaunch(LanguageExt.Unit.Default)).IsNone);
        Assert.Equal("unknown signature", File.ReadAllText(orphan));
        Assert.False(File.Exists(Path.Combine(directory, "unknown.sig")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Courtyard")]
    [InlineData("Court_yard_1")]
    [InlineData("Court-yard")]
    public async Task ExistingSignedInstallationOwnershipSurvivesLaunchDisableRestartAndCleanup(string? suffix) {
        // This is an existing v1 installation/config, not an empty profile manager.
        var coordinate = ReleaseCoordinates.FromRelease(_selected);
        var legacy = new ManagedPak(coordinate, "legacy-selected.pak", 7);
        File.Copy(Path.Combine(_root, "payload.pak"), Path.Combine(Paks, legacy.PakFileName));
        File.WriteAllText(Path.Combine(Paks, "legacy-selected.sig"), "base signature");
        var existing = new ModManager(_registry, new PakDir(Paks, [legacy]), [coordinate]);
        new ModManagerCodec(_registry).SerializeFile(Config, existing);
        var manager = Startup();
        Assert.Equal(legacy, Assert.Single(Owned(manager)));
        using var heldCliProfile = new ProfileAssetPaths(suffix ?? "unchained", _root).AcquireLease();
        Assert.True(await Prepare(manager, suffix));
        Assert.Equal(Paks, manager.PakDir.DirPath);
        Assert.False(File.Exists(Path.Combine(Paks, legacy.PakFileName)));
        Assert.False(File.Exists(Path.Combine(Paks, "legacy-selected.sig")));
        Assert.Equal(2, Owned(manager).Length);
        AssertDurable(manager);
        Assert.True(await Prepare(manager, suffix));
        Assert.Equal(3, Directory.GetFiles(Paks, "*.pak").Length);
        manager.DisableModRelease(coordinate);
        manager = Startup();
        Assert.Empty(manager.EnabledModReleaseCoordinates);
        Assert.True(await Prepare(manager, suffix));
        Assert.Empty(Owned(manager));
        AssertDurable(manager);
        Assert.Empty(Owned(Startup()));
        AssertUnknown();
        Assert.Single(Directory.GetFiles(Paks, "*.pak"));
        Assert.Equal(2, Directory.GetFiles(Paks, "*.sig").Length); // base and unknown
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Server")]
    public async Task MutableSelectionAndUnknownSignatureCollisionUseActualPersistentManager(string? suffix) {
        File.WriteAllText(Path.Combine(Paks, "Selected_1_P.sig"), "reserved signature");
        var manager = Startup();
        await manager.UpdateModsList();
        manager.EnableModRelease(ReleaseCoordinates.FromRelease(_selected));
        Assert.True(await Prepare(manager, suffix));
        var owned = Owned(manager);
        Assert.Equal("Selected (1)_1_P.pak", Assert.Single(owned,
            p => p.Coordinates == ReleaseCoordinates.FromRelease(_selected)).PakFileName);
        AssertDurable(manager);
        manager.DisableModRelease(ReleaseCoordinates.FromRelease(_selected));
        manager.EnableModRelease(ReleaseCoordinates.FromRelease(_other));
        Assert.True(await Prepare(manager, suffix));
        Assert.Equal(ReleaseCoordinates.FromRelease(_other), Assert.Single(Owned(manager)).Coordinates);
        AssertDurable(manager);
        Assert.Equal("reserved signature", File.ReadAllText(Path.Combine(Paks, "Selected_1_P.sig")));
        AssertUnknown();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedConfigPublicationCancelsWithoutOrphanAndRetrySurvivesRestart(bool failAfterPayload) {
        var manager = Startup();
        await manager.UpdateModsList();
        manager.EnableModRelease(ReleaseCoordinates.FromRelease(_other));
        var before = File.ReadAllBytes(Config);
        File.Delete(Config);
        Directory.CreateDirectory(Config); // File.Move cannot replace a directory on either OS.
        if (failAfterPayload) {
            Directory.Delete(Config);
            File.WriteAllBytes(Config, before);
        }
        if (!failAfterPayload) {
            Assert.False(await Prepare(manager, null));
            Assert.Empty(Owned(manager));
            Assert.Single(Directory.GetFiles(Paks, "*.pak"));
        }
        else {
            // A failed final checkpoint retains intent, not confirmed ownership.
            var original = Config + ".before";
            var request = new ModInstallRequest(ReleaseCoordinates.FromRelease(_other),
                path => {
                    File.Move(Config, original);
                    Directory.CreateDirectory(Config);
                    var bytes = File.ReadAllBytes(Path.Combine(_root, "payload.pak"));
                    return new FileWriter(path, new MemoryStream(bytes), bytes.Length);
                }, _other.ReleaseHash);
            var failure = await Record.ExceptionAsync(async () => {
                await foreach (var _ in manager.PakDir.InstallModSet([request], Option<AccumulatedMemoryProgress>.None)) { }
            });
            Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString() ?? "No failure");
            Assert.Single(Owned(manager));
            Assert.Empty(Owned(new ModManagerCodec(_registry).Deserialize(File.ReadAllText(original)).Result!));
            Assert.Contains("PendingPublications", File.ReadAllText(original));
            // Restore the last successful disk publication, as a repaired mount would.
            Directory.Delete(Config);
            File.Move(original, Config);
        }
        if (Directory.Exists(Config)) {
            Directory.Delete(Config);
            File.WriteAllBytes(Config, before);
        }
        manager = Startup();
        if (failAfterPayload) {
            Assert.False(await Prepare(manager, null)); // AlwaysKeep is not recovery authorization.
            _dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel",
                It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(UserDialogueChoice.Yes);
        }
        Assert.True(await Prepare(manager, null));
        Assert.Single(Owned(manager));
        Assert.Equal(2, Directory.GetFiles(Paks, "*.pak").Length);
        manager.DisableModRelease(ReleaseCoordinates.FromRelease(_other));
        manager = Startup();
        Assert.True(await Prepare(manager, null));
        Assert.Empty(Owned(manager));
        AssertUnknown();
    }

    [Fact]
    public async Task VanillaUnsignsInstallationWithoutTouchingCliProfileOrPayloads() {
        var profile = new ProfileAssetPaths("unchained", _root);
        Directory.CreateDirectory(profile.Paks);
        var unknown = Path.Combine(profile.Paks, "unknown.sig");
        File.WriteAllText(unknown, "profile signature");
        using var held = profile.AcquireLease();
        Assert.True((await NoSigPreparer.CreateForInstallation(_root, _dialogue.Object)
            .PrepareLaunch(LanguageExt.Unit.Default)).IsSome);
        Assert.False(File.Exists(Path.Combine(Paks, "user.sig")));
        Assert.Equal("unknown payload", File.ReadAllText(Path.Combine(Paks, "user.pak")));
        Assert.Equal("profile signature", File.ReadAllText(unknown));
    }

    public void Dispose() => Directory.Delete(_root, true);
}