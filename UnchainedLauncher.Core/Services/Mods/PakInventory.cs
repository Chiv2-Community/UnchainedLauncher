using log4net;
using System.Text.Json;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.UnrealModScanner.Config;
using UnchainedLauncher.UnrealModScanner.Config.Games;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using UnchainedLauncher.UnrealModScanner.Services;

namespace UnchainedLauncher.Core.Services.Mods;

public sealed record PakInventoryFile(string Path, string? Hash, ManagedPak? Ownership,
    Release? OwnedRelease, Release? Release, bool KeepApproved, ManagedPak? Pending, AssetCollections? ScannedAssets = null) {
    public bool Managed => Ownership != null;
    public bool Replaced => PakReleaseLookup.IsReplaced(OwnedRelease, Hash);
    public bool Unmanaged => !Managed || Replaced;
    public AssetCollections? Assets => Release?.Manifest ?? ScannedAssets;
    public bool NeedsScan => Assets == null;
}

public sealed record PakInventorySnapshot(IReadOnlyList<PakInventoryFile> Files, IReadOnlyCollection<string> RegisteredHashes) {
    public IReadOnlyDictionary<string, string?> Hashes =>
        Files.ToDictionary(file => file.Path, file => file.Hash, StringComparer.OrdinalIgnoreCase);
}

/// <summary>Directory-owned file state. Recognition and cached observations never grant ownership.</summary>
public sealed class PakInventory {
    private static readonly ILog Logger = LogManager.GetLogger(typeof(PakInventory));
    private readonly string directory;
    private readonly Dictionary<string, byte[]> legacyChoices = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> kept;
    internal List<ManagedPak> ManagedRecords { get; }
    internal List<ManagedPak> PendingRecords { get; } = [];
    internal bool HasLegacyChoices => legacyChoices.Count > 0;
    public IReadOnlyDictionary<string, string> KeptFiles => kept;
    internal event Action? Changed;

    internal PakInventory(string directory, IEnumerable<ManagedPak> managed, IReadOnlyDictionary<string, string>? keptFiles = null) {
        this.directory = Path.GetFullPath(directory);
        ManagedRecords = managed.ToList();
        var imported = ReadLegacyChoices(this.directory);
        kept = ValidateChoices(keptFiles ?? imported);
    }

    internal static Dictionary<string, string> ValidateChoices(IReadOnlyDictionary<string, string> choices) {
        if (choices.Any(pair => string.IsNullOrWhiteSpace(pair.Key)
            || pair.Key.IndexOfAny(['/', '\\', ':', '\0']) >= 0
            || !pair.Key.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
            || pair.Value == null || pair.Value.Length != 128 || !pair.Value.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Invalid kept-pak inventory. Files were preserved.");
        return new Dictionary<string, string>(choices, StringComparer.OrdinalIgnoreCase);
    }

    private Dictionary<string, string> ReadLegacyChoices(string source) {
        var path = Path.Combine(source, ".unchained", "kept-unmanaged-paks.json");
        if (!File.Exists(path)) return [];
        SavedPakMigration.RejectLinks(path);
        var bytes = File.ReadAllBytes(path);
        legacyChoices[path] = bytes;
        try {
            return ValidateChoices(JsonSerializer.Deserialize<Dictionary<string, string>>(bytes)
                ?? throw new JsonException("Empty kept-pak dictionary."));
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidDataException) {
            Logger.Warn($"Could not read legacy Keep choices; confirmation is required again: {path}", error);
            return [];
        }
    }

    internal bool IsKept(string name, string hash) =>
        kept.TryGetValue(name, out var approved) && hash.Equals(approved, StringComparison.OrdinalIgnoreCase);

    internal void ReplaceKeptFiles(IReadOnlyDictionary<string, string> files, bool notify = true) {
        if (files.Count == kept.Count && files.All(pair => IsKept(pair.Key, pair.Value))) return;
        kept = new Dictionary<string, string>(files, StringComparer.OrdinalIgnoreCase);
        if (notify) Changed?.Invoke();
    }

    internal void ImportSavedChoices(IEnumerable<string> sources, IReadOnlyList<string> copied) {
        foreach (var source in sources) ImportChoices(source, ReadLegacyChoices(source), copied);
    }

    internal void ImportChoices(string source, IReadOnlyDictionary<string, string> choices, IReadOnlyList<string> copied) {
        foreach (var (name, hash) in ValidateChoices(choices)) {
            if (!copied.Any(path => SavedPakMigration.SameDirectory(path, Path.Combine(source, name)))) continue;
            if (kept.TryGetValue(name, out var previous) && !previous.Equals(hash, StringComparison.OrdinalIgnoreCase))
                kept.Remove(name);
            else kept[name] = hash;
        }
    }

    // Canonical state has already been flushed. Preserve old approvals as evidence before retirement.
    internal void RetireLegacyChoices(string backupRoot) {
        foreach (var (path, bytes) in legacyChoices.ToArray()) {
            try {
                if (!File.Exists(path)) { legacyChoices.Remove(path); continue; }
                SavedPakMigration.RejectLinks(path);
                if (!File.ReadAllBytes(path).SequenceEqual(bytes)) {
                    Logger.Warn($"Legacy Keep choices changed; evidence was left untouched: {path}");
                    continue;
                }
                var backup = Path.Combine(backupRoot, Guid.NewGuid().ToString("N"));
                SavedPakMigration.RejectLinks(backup);
                Directory.CreateDirectory(backup);
                LegacyOwnershipMigration.WriteEvidence(Path.Combine(backup, "kept-unmanaged-paks.json"), bytes);
                LegacyOwnershipMigration.WriteEvidence(Path.Combine(backup, "source.txt"), System.Text.Encoding.UTF8.GetBytes(path));
                File.Delete(path);
                legacyChoices.Remove(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Logger.Warn($"Could not retire legacy Keep choices; canonical inventory remains authoritative: {path}", error);
            }
        }
    }

    public static string[] GetPaths(IPakDir paks, ScanOptions options, IEnumerable<string>? additionalPaths = null) =>
        (Directory.Exists(paks.DirPath) ? PakScanCache.GetPakPaths(paks.DirPath, options) : [])
            .Concat(additionalPaths ?? []).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static async Task<PakInventorySnapshot> ReadAsync(IPakDir paks, IEnumerable<Release> registered,
        ScanOptions? options = null, IReadOnlyList<string>? paths = null, bool hashFiles = true,
        IEnumerable<PakManifest>? scanResults = null) {
        var releases = registered.ToArray();
        var lookup = new PakReleaseLookup(releases);
        options ??= GameScanOptions.Chivalry2;
        paths ??= GetPaths(paks, options);
        if (paths.Count == 0) return new([], lookup.Hashes);
        var owned = await paks.GetManagedPaks();
        var inventory = (paks as PakDir)?.Inventory;
        var hashes = hashFiles ? await PakScanCache.GetHashesAsync(paths) : new Dictionary<string, string?>();
        var scanned = new Dictionary<string, AssetCollections>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in paths.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase)) {
            if (!Directory.Exists(group.Key)) continue;
            if (!hashFiles) {
                using var cache = new PakReadCache(group.Key!);
                foreach (var path in group) hashes[path] = cache.CachedHash(path);
            }
            var result = await PakScanCache.ScanAsync(group.Key!, options, cachedOnly: true, registeredHashes: lookup.Hashes);
            foreach (var pak in ModManifestConverter.ProcessModScan(result).Paks) {
                var path = Path.GetFullPath(pak.PakPath);
                if (hashes.TryGetValue(path, out var hash) && hash != null && hash.Equals(pak.PakHash, StringComparison.OrdinalIgnoreCase))
                    scanned[path] = pak.Inventory;
            }
        }
        foreach (var pak in scanResults ?? []) {
            var path = Path.GetFullPath(pak.PakPath);
            if (pak.PakHash != null && hashes.TryGetValue(path, out var hash)
                && pak.PakHash.Equals(hash, StringComparison.OrdinalIgnoreCase))
                scanned[path] = pak.Inventory;
        }
        return Build(paks.DirPath, releases, owned, inventory?.PendingRecords ?? [], inventory, hashes, scanned);
    }

    internal async Task<IReadOnlyList<PakInventoryFile>> ReadForRecoveryAsync(IEnumerable<Release> registered, PakReadCache cache,
        IReadOnlyCollection<ManagedPak>? ownedFiles = null) {
        var releases = registered.ToArray();
        var names = ownedFiles?.Select(pak => pak.PakFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hashes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in PakScanCache.GetPakPaths(directory, GameScanOptions.Chivalry2).Where(path =>
            names == null || names.Contains(Path.GetFileName(path))))
            hashes[path] = await cache.Hash(path);
        return Build(directory, releases, ownedFiles ?? ManagedRecords, PendingRecords, this, hashes).Files;
    }

    internal static PakInventorySnapshot Build(string directory, Release[] releases, IEnumerable<ManagedPak> ownedRecords,
        IEnumerable<ManagedPak> pendingRecords, PakInventory? inventory, IReadOnlyDictionary<string, string?> hashes,
        IReadOnlyDictionary<string, AssetCollections>? scanned = null) {
        var lookup = new PakReleaseLookup(releases);
        var matches = lookup.MatchFiles(hashes);
        var ownership = ownedRecords.ToDictionary(pak => Path.GetFullPath(Path.Combine(directory, pak.PakFileName)),
            pak => pak, StringComparer.OrdinalIgnoreCase);
        var pendingByPath = pendingRecords.ToDictionary(pak => Path.GetFullPath(Path.Combine(directory, pak.PakFileName)),
            pak => pak, StringComparer.OrdinalIgnoreCase);
        var files = hashes.Select(pair => {
            var name = Path.GetFileName(pair.Key);
            ownership.TryGetValue(pair.Key, out var owned);
            pendingByPath.TryGetValue(pair.Key, out var pending);
            var ownedRelease = owned == null ? null : releases.FirstOrDefault(owned.Coordinates.Matches);
            var preferred = pending == null ? ownedRelease : releases.FirstOrDefault(pending.Coordinates.Matches);
            var release = preferred != null && pair.Value != null && pair.Value.Equals(preferred.ReleaseHash, StringComparison.OrdinalIgnoreCase)
                ? preferred : matches.GetValueOrDefault(pair.Key);
            return new PakInventoryFile(pair.Key, pair.Value, owned, ownedRelease, release,
                pair.Value != null && inventory?.IsKept(name, pair.Value) == true, pending,
                scanned != null && scanned.TryGetValue(pair.Key, out var assets) ? assets : null);
        }).ToArray();
        return new(files, lookup.Hashes);
    }
}
