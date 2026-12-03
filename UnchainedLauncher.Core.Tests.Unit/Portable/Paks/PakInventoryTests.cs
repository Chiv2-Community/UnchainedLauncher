using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.Config.Games;
using UnchainedLauncher.UnrealModScanner.PakScanning.Config;
using UnrealModScanner.Models;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public sealed class PakInventoryTests : IDisposable {
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("pak-inventory-");
    public void Dispose() => root.Delete(recursive: true);
    private string Paks => Path.Combine(root.FullName, "TBL", "Content", "Paks");
    private string Config => Path.Combine(root.FullName, "manager.json");
    private static string Hash(string path) => Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(path)));
    private string Write(string name, string contents = "payload") {
        Directory.CreateDirectory(Paks);
        var path = Path.Combine(Paks, name);
        File.WriteAllText(path, contents);
        return path;
    }
    private static Release Release(string name, string hash, string tag = "v1.0.0") =>
        new(tag, hash, name + ".pak", DateTime.UnixEpoch,
            new("https://github.com/org/" + name, name, "", null, null, [], [], []), new([], [], [], [], []), null);
    private ModManager Manager(PakDir paks, params Release[] releases) => new(new AggregateModRegistry(), paks, [],
        releases.Select(release => new Mod(release.Info, [release])));
    private static string Choices(string directory) => Path.Combine(directory, ".unchained", "kept-unmanaged-paks.json");
    private static void LegacyChoices(string directory, IReadOnlyDictionary<string, string> choices) {
        Directory.CreateDirectory(Path.GetDirectoryName(Choices(directory))!);
        File.WriteAllText(Choices(directory), JsonSerializer.Serialize(choices));
    }

    [Fact]
    public async Task OneSnapshotCombinesOwnershipRecognitionConsentAndCachedAssetsWithoutEnablingAnything() {
        var ownedPath = Write("owned.pak", "owned");
        var knownPath = Write("recognized.pak", "owned");
        var unknownPath = Write("unknown.pak", "unknown");
        var owned = Release("owned", Hash(ownedPath));
        var alternate = Release("alternate", owned.ReleaseHash, "v2.0.0");
        var paks = new PakDir(Paks, [new(ReleaseCoordinates.FromRelease(owned), "owned.pak", 0)]);
        paks.Inventory.ReplaceKeptFiles(new Dictionary<string, string> { ["unknown.pak"] = Hash(unknownPath) });
        var manager = Manager(paks, owned, alternate);
        var snapshot = await PakInventory.ReadAsync(paks, [owned, alternate]);
        var files = snapshot.Files.ToDictionary(file => Path.GetFileName(file.Path));
        Assert.Same(owned, files["owned.pak"].Release);
        Assert.True(files["owned.pak"].Managed);
        Assert.False(files["owned.pak"].Unmanaged);
        Assert.Same(alternate, files["recognized.pak"].Release);
        Assert.True(files["recognized.pak"].Unmanaged);
        Assert.False(files["recognized.pak"].NeedsScan);
        Assert.True(files["unknown.pak"].KeepApproved);
        Assert.True(files["unknown.pak"].NeedsScan);
        using (var cache = new PakReadCache(Paks)) {
            var recovery = await paks.Inventory.ReadForRecoveryAsync([owned, alternate], cache);
            Assert.Equal(snapshot.Files.Select(file => (file.Path, file.Hash, file.Release, file.Managed, file.KeepApproved)),
                recovery.Select(file => (file.Path, file.Hash, file.Release, file.Managed, file.KeepApproved)));
        }
        await PakScanCache.ScanAsync(Paks, GameScanOptions.Chivalry2, hashes => {
            var result = new ModScanResult();
            result.Paks["unknown.pak"] = new PakScanResult { PakPath = unknownPath, PakHash = hashes[unknownPath] };
            return Task.FromResult(result);
        }, registeredHashes: snapshot.RegisteredHashes);
        var refreshed = await PakInventory.ReadAsync(paks, [owned, alternate]);
        Assert.False(refreshed.Files.Single(file => file.Path == unknownPath).NeedsScan);
        Assert.Empty(manager.EnabledModReleaseCoordinates);
        Assert.Single(paks.ManagedPaks);
        Assert.Equal("owned", File.ReadAllText(knownPath));
    }

    [Fact]
    public async Task ChangedBytesInvalidateRecognitionAndKeepApprovalWithoutDiscardingOwnership() {
        var path = Write("owned.pak", "original");
        var release = Release("owned", Hash(path));
        var record = new ManagedPak(ReleaseCoordinates.FromRelease(release), "owned.pak", 0);
        var paks = new PakDir(Paks, [record], keptFiles: new Dictionary<string, string> { ["owned.pak"] = release.ReleaseHash });
        File.WriteAllText(path, "replacement bytes");
        var file = Assert.Single((await PakInventory.ReadAsync(paks, [release])).Files);
        Assert.Same(record, file.Ownership);
        Assert.True(file.Managed);
        Assert.True(file.Replaced);
        Assert.True(file.Unmanaged);
        Assert.False(file.KeepApproved);
        Assert.Null(file.Release);
        Assert.True(file.NeedsScan);
        Assert.Single(paks.ManagedPaks);
        Assert.Equal(release.ReleaseHash, paks.Inventory.KeptFiles["owned.pak"]);
    }

    [Fact]
    public async Task OwnedRecoveryScopeDoesNotReadUnrelatedProfileFiles() {
        var ownedPath = Write("owned.pak", "owned");
        var unrelated = Write("unrelated.pak", "unrelated");
        var release = Release("owned", Hash(ownedPath));
        var record = new ManagedPak(ReleaseCoordinates.FromRelease(release), "owned.pak", 0);
        var paks = new PakDir(Paks, [record], isolated: true);
        using var cache = new PakReadCache(Paks, readHash: async stream => {
            Assert.Equal(ownedPath, ((FileStream)stream).Name);
            return await SHA512.HashDataAsync(stream);
        });
        Assert.Equal(ownedPath, Assert.Single(await paks.Inventory.ReadForRecoveryAsync([release], cache, [record])).Path);
        Assert.Equal("unrelated", File.ReadAllText(unrelated));
    }

    [Fact]
    public async Task PendingPublicationKeepsItsExactAttributionWhenRegistryHashesAreShared() {
        var path = Write("pending.pak");
        var exact = Release("exact", Hash(path));
        var latest = Release("other", exact.ReleaseHash, "v2.0.0");
        var paks = new PakDir(Paks, []);
        var pending = new ManagedPak(ReleaseCoordinates.FromRelease(exact), "pending.pak", 0);
        paks.PendingPublications.Add(pending);
        var file = Assert.Single((await PakInventory.ReadAsync(paks, [latest, exact])).Files);
        Assert.Same(pending, file.Pending);
        Assert.Same(exact, file.Release);
        Assert.False(file.Managed);
        Assert.False(file.KeepApproved);
        Assert.Empty(paks.ManagedPaks);
    }

    [Fact]
    public void LegacyKeepDecisionsMoveIntoCanonicalInventoryAndCannotOverrideItLater() {
        var path = Write("unknown.pak");
        LegacyChoices(Paks, new Dictionary<string, string> { ["unknown.pak"] = Hash(path) });
        var evidence = File.ReadAllBytes(Choices(Paks));
        var loaded = LegacyOwnershipMigration.Load(Config, new AggregateModRegistry(), installationPakDirectory: Paks).Manager;
        Assert.Equal(Hash(path), ((PakDir)loaded.PakDir).Inventory.KeptFiles["unknown.pak"]);
        Assert.False(File.Exists(Choices(Paks)));
        Assert.Contains(Directory.GetFiles(LegacyOwnershipMigration.BackupRoot(Config), "kept-unmanaged-paks.json", SearchOption.AllDirectories),
            file => File.ReadAllBytes(file).SequenceEqual(evidence));
        LegacyChoices(Paks, new Dictionary<string, string> { ["unknown.pak"] = new string('a', 128) });
        var restarted = LegacyOwnershipMigration.Load(Config, new AggregateModRegistry(), installationPakDirectory: Paks).Manager;
        Assert.Equal(Hash(path), ((PakDir)restarted.PakDir).Inventory.KeptFiles["unknown.pak"]);
    }

    [Fact]
    public void FailedCanonicalPublicationDoesNotConsumeLegacyKeepEvidence() {
        var path = Write("unknown.pak");
        LegacyChoices(Paks, new Dictionary<string, string> { ["unknown.pak"] = Hash(path) });
        var manager = Manager(new PakDir(Paks, []));
        var persistence = new ModManagerPersistence(manager, Config);
        Directory.CreateDirectory(Config);
        var failure = Record.Exception(persistence.Save);
        Assert.True(failure is IOException or UnauthorizedAccessException, failure?.ToString());
        Assert.True(File.Exists(Choices(Paks)));
        Directory.Delete(Config);
        persistence.Save();
        Assert.False(File.Exists(Choices(Paks)));
        var restarted = new ModManagerCodec(manager.ModRegistry).Deserialize(File.ReadAllText(Config)).Result!;
        Assert.Equal(Hash(path), ((PakDir)restarted.PakDir).Inventory.KeptFiles["unknown.pak"]);
    }

    [Theory]
    [InlineData("../escaped.pak", true)]
    [InlineData("unknown.pak", false)]
    public void InvalidCanonicalApprovalStopsLoadingWithoutOverwritingEvidence(string name, bool validHash) {
        Write("unknown.pak");
        var manager = Manager(new PakDir(Paks, []));
        new ModManagerPersistence(manager, Config).Save();
        var document = JsonNode.Parse(File.ReadAllText(Config))!;
        document["PakDir"]!["KeptFiles"] = JsonSerializer.SerializeToNode(
            new Dictionary<string, string> { [name] = validHash ? new string('a', 128) : "invalid" });
        File.WriteAllText(Config, document.ToJsonString());
        var before = File.ReadAllBytes(Config);
        Assert.Throws<InvalidDataException>(() =>
            LegacyOwnershipMigration.Load(Config, manager.ModRegistry, installationPakDirectory: Paks));
        Assert.Equal(before, File.ReadAllBytes(Config));
    }

    [Fact]
    public void SavedLayoutMigrationTransfersKeepApprovalWithItsPhysicalFile() {
        var source = Path.Combine(root.FullName, "TBL", "Saved", "Paks");
        Directory.CreateDirectory(source);
        var file = Path.Combine(source, "unknown.pak");
        File.WriteAllText(file, "saved payload");
        LegacyChoices(source, new Dictionary<string, string> { ["unknown.pak"] = Hash(file) });
        File.WriteAllText(Config, JsonHelpers.Serialize(new StandardModManagerMetadata([], [], new PakDirMetadata(source, []))));
        var manager = LegacyOwnershipMigration.Load(Config, new AggregateModRegistry(), installationPakDirectory: Paks).Manager;
        var paks = (PakDir)manager.PakDir;
        Assert.Equal(Hash(Path.Combine(Paks, "unknown.pak")), paks.Inventory.KeptFiles["unknown.pak"]);
        Assert.False(File.Exists(file));
        Assert.False(File.Exists(Choices(source)));
        Assert.Empty(paks.ManagedPaks);
        Assert.Empty(manager.EnabledModReleaseCoordinates);
    }
}