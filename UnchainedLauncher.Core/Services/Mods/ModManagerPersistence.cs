using log4net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Mods;

public sealed class ModManagerPersistence {
    private static readonly ILog Log = LogManager.GetLogger(typeof(ModManagerPersistence));
    private readonly ModManager _manager;
    private readonly ModManagerCodec _codec;
    private readonly string _path;
    private readonly object _gate = new();

    public ModManagerPersistence(ModManager manager, string path, Action<Exception>? reportSelectionSaveFailure = null) {
        _manager = manager;
        _codec = new ModManagerCodec(manager.ModRegistry);
        _path = Path.GetFullPath(path);
        if (manager.PakDir is not PakDir { Isolated: true }) {
            manager.ModEnabled += (_, _) => SaveSelection();
            manager.ModDisabled += _ => SaveSelection();
        }
        if (manager.PakDir is PakDir paks) {
            paks.Persistence = this;
            paks.MigrationBackupRoot = LegacyOwnershipMigration.BackupRoot(path);
            paks.OwnershipChanged += (_, _) => Save();
        }

        void SaveSelection() {
            try { Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Log.Error("Failed to save mod selection. Saving can be retried.", ex);
                reportSelectionSaveFailure?.Invoke(ex);
            }
        }
    }

    internal string SnapshotHash => OwnershipHash(_codec.Serialize(_manager));

    // Edit only the installation inventory; the CLI does not own GUI selection or catalog fields.
    internal static async Task<(PakDir Paks, Action Save)> OpenInstallationInventory(string installation,
        Func<string, Task<string>> nativePath) {
        var directory = Path.GetFullPath(Path.Combine(installation, FilePaths.PakDir));
        var config = Path.Combine(installation, FilePaths.ModManagerConfigPath);
        LegacyOwnershipMigration.RejectUnconvertedEvidence(directory);
        SavedPakMigration.RejectLinks(config);
        var original = File.Exists(config) ? File.ReadAllText(config) : null;
        var document = original == null
            ? new JsonObject { ["Kind"] = "StandardModManager", ["EnabledModReleases"] = new JsonArray() }
            : JsonNode.Parse(original) as JsonObject ?? throw new InvalidDataException($"Invalid manager config: {config}");
        if ((string?)document["Kind"] != "StandardModManager" || document["EnabledModReleases"] is not JsonArray)
            throw new InvalidDataException($"Invalid manager config: {config}");
        var node = document["PakDir"]?.AsObject() ?? new JsonObject();
        var metadata = node.Count == 0 ? new PakDirMetadata(FilePaths.PakDir, [])
            : node.Deserialize<PakDirMetadata>() ?? throw new InvalidDataException($"Invalid pak inventory: {config}");
        if (string.IsNullOrWhiteSpace(metadata.DirPath) || metadata.ManagedPaks == null || metadata.Isolated)
            throw new InvalidDataException($"Invalid installation pak inventory: {config}");
        var configured = await nativePath(metadata.DirPath);
        var persistedPath = metadata.DirPath;
        if (configured.Length == 0 && !metadata.ManagedPaks.Any() && metadata.PendingPublications?.Any() != true
            && metadata.KeptFiles?.Any() != true && !metadata.Isolated && metadata.DefaultSigPath == null
            && metadata.CachePath == null && metadata.DirPath.Replace('\\', '/').EndsWith("/" + FilePaths.PakDir, StringComparison.OrdinalIgnoreCase))
            persistedPath = FilePaths.PakDir; // Empty inventory from an unmapped Wine drive. Use a portable installation-relative path.
        else if (configured.Length == 0 || !SavedPakMigration.SameDirectory(Path.GetFullPath(configured, installation), directory))
            throw new InvalidDataException($"Cannot attribute installation inventory to {directory}: {metadata.DirPath}");
        LegacyOwnershipMigration.Validate(directory, [.. metadata.ManagedPaks, .. metadata.PendingPublications ?? []], true);
        var template = metadata.DefaultSigPath == null ? null : await nativePath(metadata.DefaultSigPath);
        if (template == "") throw new InvalidDataException($"Unmapped signature template: {metadata.DefaultSigPath}");
        var paks = new PakDir(directory, metadata.ManagedPaks, template, keptFiles: metadata.KeptFiles);
        paks.PendingPublications.AddRange(metadata.PendingPublications ?? []);
        return (paks, () => {
            if (metadata.ManagedPaks.SequenceEqual(paks.ManagedPaks)
                && (metadata.PendingPublications ?? []).SequenceEqual(paks.PendingPublications)
                && (metadata.KeptFiles?.Count ?? 0) == paks.Inventory.KeptFiles.Count
                && (metadata.KeptFiles ?? new Dictionary<string, string>()).All(pair => paks.Inventory.IsKept(pair.Key, pair.Value)))
                return;
            if ((File.Exists(config) ? File.ReadAllText(config) : null) != original)
                throw new IOException($"Installation inventory changed during preparation: {config}");
            node["DirPath"] = persistedPath;
            node["ManagedPaks"] = JsonSerializer.SerializeToNode(paks.ManagedPaks);
            node["KeptFiles"] = JsonSerializer.SerializeToNode(paks.Inventory.KeptFiles);
            node["PendingPublications"] = JsonSerializer.SerializeToNode(paks.PendingPublications);
            if (document["PakDir"] == null) document["PakDir"] = node;
            AtomicFile.WriteAllText(config, document.ToJsonString());
        }
        );
    }

    private string Serialize() => _manager.PakDir is PakDir { Isolated: true } paks
        ? JsonHelpers.Serialize(ModManagerCodec.ToPakMetadata(paks))
        : _codec.Serialize(_manager);

    internal static string OwnershipHash(string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonNode.Parse(json)!["PakDir"]!.ToJsonString())));

    public void Save() {
        lock (_gate) {
            AtomicFile.WriteAllText(_path, Serialize());
            if (_manager.PakDir is PakDir paks)
                paks.Inventory.RetireLegacyChoices(LegacyOwnershipMigration.BackupRoot(_path));
        }
    }
}