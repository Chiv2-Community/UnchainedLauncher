using System.Text.Json;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.CLI.Terminal;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Profiles;

[Collection("Installation directory")]
public class ProfileInventoryTests : IDisposable {
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "inventory-tests-" + Guid.NewGuid().ToString("N"));

    public ProfileInventoryTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("client", "keep", false)]
    [InlineData("server", "keep", false)]
    [InlineData("client", "keep", true)]
    [InlineData("server", "keep", true)]
    [InlineData("client", "remove", false)]
    [InlineData("server", "remove", true)]
    [InlineData("client", "cancel", false)]
    [InlineData("server", "cancel", true)]
    public async Task LaunchUsesConsoleConsentAndRemembersOnlyProfileFileDecisions(string command, string choice, bool recognized) {
        await InInstallation(async (source, common, _, _) => {
            var request = Parsed.Launch([command, "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "Consent"]);
            request.Shared.Assets = new ProfileAssetPaths("Consent", _root);
            var registry = new AggregateModRegistry(source);
            var manager = CliLauncher.CreateModManager(request, registry);
            var path = Path.Combine(manager.PakDir.DirPath, "manual.pak");
            File.WriteAllText(path, "manual payload");
            var signature = Path.ChangeExtension(path, ".sig");
            File.WriteAllText(signature, "manual signature");
            var hash = FileHelpers.Sha512(path).IfLeft(error => throw new Exception(error.Message));
            if (recognized) {
                var release = new Release("v1.2.3", hash, "manual.pak", DateTime.UnixEpoch,
                    new("https://github.com/org/Manual", "Manual", "", null, null, [], [], []), new([], [], [], [], []), null);
                await source.AddRelease(release, path);
            }
            Assert.False((await manager.UpdateModsList()).HasErrors);
            using var output = new StringWriter();
            var dialogue = new ConsoleDialogue(new StringReader(choice), output, () => true);
            var installer = new Chivalry2ModsInstaller(manager, dialogue);
            Assert.Equal(choice != "cancel", (await installer.PrepareLaunch(request.ToLaunchOptions())).IsSome);
            Assert.Contains("[K]eep/[R]emove/[C]ancel", output.ToString());
            Assert.Equal(choice != "remove", File.Exists(path));
            Assert.Equal(choice != "remove", File.Exists(signature));
            if (choice != "cancel") {
                var restarted = CliLauncher.CreateModManager(request, registry);
                Assert.Empty(restarted.EnabledModReleaseCoordinates);
                Assert.Empty(restarted.Mods);
                var paks = Assert.IsType<PakDir>(restarted.PakDir);
                Assert.Equal(ReleaseCoordinates.FromRelease(common), Assert.Single(paks.ManagedPaks).Coordinates);
                if (choice == "keep") Assert.Equal(hash, paks.Inventory.KeptFiles["manual.pak"], ignoreCase: true);
                else Assert.Empty(paks.Inventory.KeptFiles);
                Assert.False((await restarted.UpdateModsList()).HasErrors);
                using var repeatOutput = new StringWriter();
                var headless = new ConsoleDialogue(new StringReader(""), repeatOutput, () => false);
                Assert.True((await new Chivalry2ModsInstaller(restarted, headless).PrepareLaunch(request.ToLaunchOptions())).IsSome);
                Assert.DoesNotContain("[K]eep/[R]emove/[C]ancel", repeatOutput.ToString());
                Assert.DoesNotContain("Recovery cancelled", repeatOutput.ToString());
                Assert.Equal(choice == "keep", File.Exists(path));
            }
            using var inventory = JsonDocument.Parse(File.ReadAllText(request.InstancePaths.PakInventory));
            Assert.False(inventory.RootElement.TryGetProperty("CachedMods", out var cached));
            Assert.False(inventory.RootElement.TryGetProperty("EnabledModReleases", out var selected));
        });
    }

    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public async Task LegacyManagerSnapshotIsBackedUpAndRewrittenWithoutRestoringSelectionsOrCatalog(string command) {
        await InInstallation((source, _, extra, _) => {
            var request = Parsed.Launch([command, "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "Legacy"]);
            request.Shared.Assets = new ProfileAssetPaths("Legacy", _root);
            var paks = request.InstancePaths.CreatePakDir(_root);
            var path = Path.Combine(paks.DirPath, "owned.pak");
            File.WriteAllText(path, "owned payload");
            var hash = FileHelpers.Sha512(path).IfLeft(error => throw new Exception(error.Message));
            var record = new ManagedPak(ReleaseCoordinates.FromRelease(extra), "owned.pak", 0);
            var registry = new AggregateModRegistry(source);
            var stored = new ModManager(registry, new PakDir(paks.DirPath, [record], paks.DefaultSigPath, paks.CachePath,
                isolated: true, keptFiles: new Dictionary<string, string> { ["owned.pak"] = hash }),
                [record.Coordinates], [new(extra.Info, [extra])]);
            new ModManagerCodec(registry).SerializeFile(request.InstancePaths.PakInventory, stored);
            var original = File.ReadAllBytes(request.InstancePaths.PakInventory);
            var restored = CliLauncher.CreateModManager(request, registry);
            Assert.Empty(restored.EnabledModReleaseCoordinates);
            Assert.Empty(restored.Mods);
            var inventory = Assert.IsType<PakDir>(restored.PakDir);
            Assert.Equal(record, Assert.Single(inventory.ManagedPaks));
            Assert.Equal(hash, inventory.Inventory.KeptFiles["owned.pak"]);
            using var saved = JsonDocument.Parse(File.ReadAllText(request.InstancePaths.PakInventory));
            Assert.False(saved.RootElement.TryGetProperty("Kind", out var kind));
            Assert.Single(saved.RootElement.GetProperty("ManagedPaks").EnumerateArray());
            Assert.Contains(Directory.GetFiles(LegacyOwnershipMigration.BackupRoot(request.InstancePaths.PakInventory),
                "mod_manager_config.json", SearchOption.AllDirectories), file => File.ReadAllBytes(file).SequenceEqual(original));
            Assert.Equal(record, Assert.Single(((PakDir)CliLauncher.CreateModManager(request, registry).PakDir).ManagedPaks));
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("client", false)]
    [InlineData("server", false)]
    [InlineData("client", true)]
    [InlineData("server", true)]
    public async Task KeepDecisionsReloadFromUnifiedProfileInventoryWithoutBorrowingGameOrPeerState(string command, bool legacy) {
        await InInstallation((source, _, _, _) => {
            var request = Parsed.Launch([command, "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "Unified"]);
            request.Shared.Assets = new ProfileAssetPaths("Unified", _root);
            var paks = request.Shared.Assets.CreatePakDir(_root);
            var path = Path.Combine(paks.DirPath, "user.pak");
            File.WriteAllText(path, "profile payload");
            var hash = FileHelpers.Sha512(path).IfLeft(error => throw new Exception(error.Message));
            var choices = new Dictionary<string, string> { ["user.pak"] = hash };
            var registry = new AggregateModRegistry(source);
            var legacyPath = Path.Combine(paks.DirPath, ".unchained", "kept-unmanaged-paks.json");
            var gameChoices = Path.Combine(_root, FilePaths.PakDir, ".unchained", "kept-unmanaged-paks.json");
            Directory.CreateDirectory(Path.GetDirectoryName(gameChoices)!);
            File.WriteAllText(gameChoices, JsonSerializer.Serialize(new Dictionary<string, string> { ["user.pak"] = new string('a', 128) }));
            var gameEvidence = File.ReadAllBytes(gameChoices);
            if (legacy) {
                Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
                File.WriteAllText(legacyPath, JsonSerializer.Serialize(choices));
            }
            else {
                var stored = new ModManager(registry, new PakDir(paks.DirPath, [], paks.DefaultSigPath, paks.CachePath,
                    isolated: true, keptFiles: choices), []);
                new ModManagerPersistence(stored, request.InstancePaths.PakInventory).Save();
            }
            for (var i = 0; i < 2; i++) {
                var restored = CliLauncher.CreateModManager(request, registry);
                Assert.Equal(hash, ((PakDir)restored.PakDir).Inventory.KeptFiles["user.pak"]);
                Assert.Empty(restored.EnabledModReleaseCoordinates);
                Assert.Empty(((PakDir)restored.PakDir).ManagedPaks);
            }
            Assert.False(File.Exists(legacyPath));
            Assert.Equal(gameEvidence, File.ReadAllBytes(gameChoices));
            var peer = Parsed.Launch([command, "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "Peer"]);
            peer.Shared.Assets = new ProfileAssetPaths("Peer", _root);
            Assert.Empty(((PakDir)CliLauncher.CreateModManager(peer, registry).PakDir).Inventory.KeptFiles);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ServerInstancesInstallDifferentPakSetsWithoutChangingBaseOrPeerFiles() {
        await InInstallation(async (source, common, extra, _) => {
            var registry = new AggregateModRegistry(source);
            var first = Assert.IsType<ServerOptions>(Parsed.Launch([
                "server", "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "One"]));
            var second = Assert.IsType<ServerOptions>(Parsed.Launch([
                "server", "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "Two",
                "--mod", $"{extra.Info.Organization}/{extra.Info.RepoName}:{extra.Tag}"]));
            var baseFiles = Directory.GetFiles(Path.GetFullPath(FilePaths.PakDir))
                .ToDictionary(path => path, File.ReadAllBytes);
            first.Shared.Assets = new ProfileAssetPaths(first.Shared.SavedDirSuffix, _root);
            second.Shared.Assets = new ProfileAssetPaths(second.Shared.SavedDirSuffix, _root);
            var firstManager = CliLauncher.CreateModManager(first, registry);
            await Prepare(firstManager, first.ToLaunchOptions());
            var firstFiles = Directory.GetFiles(first.InstancePaths.Paks).ToDictionary(path => path, File.ReadAllBytes);
            var secondManager = CliLauncher.CreateModManager(second, registry);
            await Prepare(secondManager, second.ToLaunchOptions());

            Assert.Single(((PakDir)firstManager.PakDir).ManagedPaks);
            Assert.Equal(2, ((PakDir)secondManager.PakDir).ManagedPaks.Count());
            Assert.NotEqual(first.InstancePaths.Paks, second.InstancePaths.Paks);
            Assert.Equal(baseFiles.Keys.Order(), Directory.GetFiles(Path.GetFullPath(FilePaths.PakDir)).Order());
            foreach (var (path, bytes) in baseFiles.Concat(firstFiles)) Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.True(File.Exists(first.InstancePaths.PakInventory));
            Assert.True(File.Exists(second.InstancePaths.PakInventory));
            Assert.False(File.Exists(Path.Combine(first.InstancePaths.Paks, FilePaths.ManagedPakInventoryFileName)));
            Assert.False(File.Exists(Path.Combine(second.InstancePaths.Paks, FilePaths.ManagedPakInventoryFileName)));

            // Inventory retains the external signature template when reloaded.
            var restored = CliLauncher.CreateModManager(first, registry);
            var restoredPaks = Assert.IsType<PakDir>(restored.PakDir);
            Assert.Equal(Path.Combine(Path.GetFullPath(FilePaths.PakDir), "pakchunk0-WindowsNoEditor.sig"),
                Path.GetFullPath(restoredPaks.DefaultSigPath!));
            var managed = Assert.Single(restoredPaks.ManagedPaks);
            File.Delete(Path.ChangeExtension(Path.Combine(restoredPaks.DirPath, managed.PakFileName), ".sig"));
            Assert.True((await restoredPaks.SignAll()).IsRight);
        });
    }

    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public async Task RealProfileReloadsOnlyInventoryAndUsesCurrentRequestSelection(string command) {
        await InInstallation(async (source, common, extra, _) => {
            var registry = new AggregateModRegistry(source);
            CliLaunchOptions Request(bool selected) {
                var arguments = new List<string> { command, "--chivalry2-path", _root, "--platform", "Steam", "--saved-dir-suffix", "Reload" };
                if (selected) arguments.AddRange(["--mod", $"{extra.Info.Organization}/{extra.Info.RepoName}:{extra.Tag}"]);
                var request = Parsed.Launch(arguments.ToArray());
                request.Shared.Assets = new ProfileAssetPaths("Reload", _root);
                return request;
            }
            var first = Request(true);
            using var lease = first.InstancePaths.AcquireLease();
            var manager = CliLauncher.CreateModManager(first, registry);
            await Prepare(manager, first.ToLaunchOptions());
            var owned = ((PakDir)manager.PakDir).ManagedPaks.ToArray();
            Assert.Equal(2, owned.Length);
            var next = Request(false);
            var restored = CliLauncher.CreateModManager(next, registry);
            Assert.Equal(owned, ((PakDir)restored.PakDir).ManagedPaks);
            Assert.Empty(restored.Mods);
            Assert.Empty(restored.EnabledModReleaseCoordinates);
            using var snapshot = JsonDocument.Parse(File.ReadAllText(next.InstancePaths.PakInventory));
            Assert.False(snapshot.RootElement.TryGetProperty("CachedMods", out var cached));
            Assert.False(snapshot.RootElement.TryGetProperty("EnabledModReleases", out var selections));
            await Prepare(restored, next.ToLaunchOptions());
            Assert.Equal(ReleaseCoordinates.FromRelease(common), Assert.Single(((PakDir)restored.PakDir).ManagedPaks).Coordinates);
            Assert.Single(Directory.GetFiles(next.InstancePaths.Paks, "*.pak"));
            Assert.Single(Directory.GetFiles(next.InstancePaths.Paks, "*.sig"));
            Assert.False(File.Exists(Path.Combine(next.InstancePaths.Paks, FilePaths.ManagedPakInventoryFileName)));
        });
    }

    private static async Task Prepare(ModManager manager, LaunchOptions launch) {
        Assert.False((await manager.UpdateModsList()).HasErrors);
        var dialogue = new ConsoleDialogue();
        Assert.True((await new Chivalry2ModsInstaller(manager, dialogue).PrepareLaunch(launch)).IsSome);
        Assert.True((await SigPreparer.Create(manager.PakDir, dialogue).PrepareLaunch(LanguageExt.Unit.Default)).IsSome);
    }

    private async Task InInstallation(Func<LocalModRegistry, Release, Release, LaunchOptions, Task> action) {
        var request = Parsed.Launch(["server", "--chivalry2-path", _root, "--platform", "Steam"]);
        await CliLauncher.InInstallationDirectoryAsync(request, async () => {
            Directory.CreateDirectory(FilePaths.PakDir);
            File.WriteAllText(Path.Combine(FilePaths.PakDir, "pakchunk0-WindowsNoEditor.pak"), "base payload");
            File.WriteAllText(Path.Combine(FilePaths.PakDir, "pakchunk0-WindowsNoEditor.sig"), "base signature");
            File.WriteAllText(Path.Combine(FilePaths.PakDir, "user.pak"), "user payload");
            var source = Path.Combine(_root, "payload.pak");
            File.WriteAllText(source, "managed payload");
            var hash = FileHelpers.Sha512(source).Match(Right: h => h, Left: e => throw new Exception(e.Message));
            Release Release(string org, string mod) => new("v1.0.0", hash, "test.pak", DateTime.UtcNow,
                new ModInfo($"https://github.com/{org}/{mod}", mod, "test", null, null, [], [], []),
                new AssetCollections([], [], [], [], []), null);
            var common = Release("Chiv2-Community", "Unchained-Mods");
            var extra = Release("org", "GuiOnlyMod");
            var registry = new LocalModRegistry(Path.Combine(_root, "registry"));
            await registry.AddRelease(common, source);
            await registry.AddRelease(extra, source);
            await action(registry, common, extra, request.ToLaunchOptions());
            foreach (var path in Directory.EnumerateFiles(registry.RegistryPath, "*.pak", SearchOption.AllDirectories)) {
                using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            }
            return 0;
        });
    }
}