using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.UnrealModScanner.Config.Games;
using UnchainedLauncher.UnrealModScanner.PakScanning.Config;
using UnrealModScanner.Models;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public sealed class RegistryPakScanTests : IDisposable {
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("registered-pak-");
    public void Dispose() => directory.Delete(recursive: true);
    private string Write(string name, string content) {
        var path = Path.Combine(directory.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }
    private static string Hash(string path) => Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(path)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisteredHashSkipsNewAndCachedAssetScansUntilApprovalIsRemoved(bool previouslyScanned) {
        var path = Write("known.pak", "registry-approved bytes, not a parseable pak");
        var hash = Hash(path);
        var scans = 0;
        Task<ModScanResult> Scan(IReadOnlyDictionary<string, string> pending) {
            scans += pending.Count;
            var result = new ModScanResult();
            foreach (var (file, digest) in pending)
                result.Paks[Path.GetFileName(file)] = new PakScanResult { PakPath = file, PakHash = digest };
            return Task.FromResult(result);
        }
        if (previouslyScanned) await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2, Scan);
        scans = 0;
        Assert.Empty((await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2, Scan,
            registeredHashes: [hash.ToLowerInvariant()])).Paks);
        Assert.Empty((await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2, Scan,
            cachedOnly: true, registeredHashes: [hash])).Paks);
        Assert.Equal(0, scans);
        Assert.Single((await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2, Scan)).Paks);
        Assert.Equal(previouslyScanned ? 0 : 1, scans);
    }

    [Fact]
    public async Task OnlyUnrecognizedBytesReachTheScannerAndChangedKnownFilesBecomeScannable() {
        var known = Write("known.pak", "known");
        var unknown = Write("unknown.pak", "unknown");
        var vanilla = Write(GameScanOptions.Chivalry2.VanillaPakNames.First(), "vanilla");
        var hash = Hash(known);
        var seen = new List<string>();
        Task<ModScanResult> Scan(IReadOnlyDictionary<string, string> pending) {
            seen.AddRange(pending.Keys);
            return Task.FromResult(new ModScanResult());
        }
        await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2, Scan, registeredHashes: [hash]);
        Assert.Equal([unknown], seen);
        using (var cache = new PakReadCache(directory.FullName)) {
            Assert.Equal(hash, cache.CachedHash(known), ignoreCase: true);
            Assert.Null(cache.CachedHash(vanilla));
        }
        File.WriteAllText(known, "changed bytes");
        seen.Clear();
        await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2, Scan, registeredHashes: [hash]);
        Assert.Equal([known], seen);
    }

    [Fact]
    public async Task PublicScannerDoesNotMountRegistryMatchedPaks() {
        var path = Write("known.pak", "not a pak");
        Assert.Empty((await PakScanCache.ScanAsync(directory.FullName, GameScanOptions.Chivalry2,
            registeredHashes: [Hash(path)])).Paks);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task KeepingRecognizedUnmanagedPakEnablesAndPersistsExactReleaseOnlyAfterValidation(bool keep, bool valid) {
        var path = Write("dropped.pak", "registered payload");
        var release = new Release("v1.0.0", Hash(path), "mod.pak", DateTime.UnixEpoch,
            new("https://github.com/org/mod", "Registered mod", "", null, null, [], [],
                valid ? [] : [new("https://github.com/org/missing", "*")]), new([], [], [], [], []), null);
        var registry = new AggregateModRegistry();
        var manager = new ModManager(registry, new PakDir(directory.FullName, []), [], [new(release.Info, [release])]);
        var config = Path.Combine(directory.FullName, "manager.json");
        new ModManagerPersistence(manager, config).Save();
        var dialogue = new InventoryDialogue(allowRecovery: keep);
        var result = await new Chivalry2ModsInstaller(manager, dialogue).PrepareLaunch(TestLaunch.Server);
        Assert.Equal(keep && valid, result.IsSome);
        var saved = new ModManagerCodec(registry).Deserialize(File.ReadAllText(config)).Result!;
        if (keep && valid) {
            Assert.Equal(ReleaseCoordinates.FromRelease(release), Assert.Single(manager.EnabledModReleaseCoordinates));
            Assert.Equal(manager.EnabledModReleaseCoordinates, saved.EnabledModReleaseCoordinates);
            Assert.Equal(ReleaseCoordinates.FromRelease(release), Assert.Single(((PakDir)saved.PakDir).ManagedPaks).Coordinates);
        }
        else {
            Assert.Empty(manager.EnabledModReleaseCoordinates);
            Assert.Empty(saved.EnabledModReleaseCoordinates);
            Assert.Empty(((PakDir)saved.PakDir).ManagedPaks);
            Assert.Equal("registered payload", File.ReadAllText(path));
        }
    }
}