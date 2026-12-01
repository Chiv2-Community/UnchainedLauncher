using DiscriminatedUnions;
using System.Text.Json;
using System.Text.Json.Nodes;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Mods {

    public class ModManagerCodec : Codec<ModManager> {
        public ModManagerCodec(IModRegistry registry, string? pakDirectory = null) : base(
            new Serializer<ModManager>(manager => JsonHelpers.Serialize(ToJsonType(manager))),
            new Deserializer<ModManager>(json => Decode(json, registry, pakDirectory))) { }

        private static DeserializationResult<ModManager> Decode(string json, IModRegistry registry, string? pakDirectory) {
            try {
                var document = JsonNode.Parse(json);
                var invalidated = false;
                if (document?["CachedMods"] is JsonArray cachedMods) {
                    for (var i = cachedMods.Count - 1; i >= 0; i--) {
                        // Strip V3 before deserialization: its maps are strings, not MapDto objects.
                        if (cachedMods[i] is JsonObject mod && mod.ContainsKey("latest_manifest")
                            && !mod.ContainsKey("latest_release_info")) {
                            cachedMods.RemoveAt(i);
                            invalidated = true;
                        }
                    }
                }
                return JsonHelpers.Deserialize<ModManagerMetadata>(document?.ToJsonString() ?? json)
                    .Map(metadata => {
                        var manager = ToClassType(metadata, registry, pakDirectory);
                        manager.NeedsMetadataRefresh |= invalidated;
                        return manager;
                    });
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException) {
                return new DeserializationResult<ModManager>(null, ex);
            }
        }


        public static ModManager ToClassType(ModManagerMetadata metadata, IModRegistry registry, string? pakDirectory = null) =>
            metadata switch {
                StandardModManagerMetadata m => new ModManager(
                    registry,
                    CreatePakDir(m.PakDir, pakDirectory),
                    m.EnabledModReleases,
                    // Cached V3 metadata has no V4 release info or asset inventory. Keep
                    // enabled coordinates and managed paks, but refetch unusable metadata.
                    m.CachedMods?.Where(IsUsableCache)
                ) { NeedsMetadataRefresh = m.CachedMods?.Any(mod => !IsUsableCache(mod)) ?? false },

                _ => throw new ArgumentOutOfRangeException(nameof(metadata), metadata,
                    $"Attempt to initialize unknown IModManager implementation: {metadata}")
            };

        private static bool IsUsableCache(Mod mod) =>
            mod?.LatestReleaseInfo is { RepoUrl: not null, Authors: not null, ImageUrls: not null }
            && mod.Releases != null
            && mod.Releases.All(r =>
                r?.Info is { RepoUrl: not null, Authors: not null, ImageUrls: not null }
                && r.Manifest is { Maps: not null, Blueprints: not null, Markers: not null, Replacements: not null, Arbitrary: not null });

        private static PakDir CreatePakDir(PakDirMetadata? metadata, string? installationDirectory) {
            if (metadata?.KeptFiles != null) PakInventory.ValidateChoices(metadata.KeptFiles);
            if (installationDirectory == null)
                return RestorePending(new PakDir(metadata?.DirPath ?? FilePaths.PakDir, metadata?.ManagedPaks ?? [], metadata?.DefaultSigPath,
                    metadata?.CachePath, isolated: metadata?.Isolated ?? false, keptFiles: metadata?.KeptFiles), metadata);
            var cachePath = metadata?.CachePath ?? new ProfileAssetPaths(ProfileAssetPaths.SharedSuffix).PakCache;
            var legacySaved = metadata != null && SavedPakMigration.SourceDirectories(installationDirectory, cached: metadata)
                .Any(source => SavedPakMigration.SameDirectory(source, metadata.DirPath));
            // Explicit custom directories remain custom. Never import another installation's snapshot.
            if (metadata != null && !legacySaved && !SavedPakMigration.SameDirectory(metadata.DirPath, installationDirectory))
                return RestorePending(new PakDir(metadata.DirPath, metadata.ManagedPaks, metadata.DefaultSigPath, cachePath,
                    keptFiles: metadata.KeptFiles), metadata);
            return RestorePending(new PakDir(installationDirectory, legacySaved ? [] : metadata?.ManagedPaks ?? [], metadata?.DefaultSigPath,
                cachePath, keptFiles: legacySaved ? null : metadata?.KeptFiles) {
                LegacySavedMetadata = legacySaved ? metadata : null,
                MigrateInstallationSavedPaks = true
            }, legacySaved ? null : metadata);
        }

        private static PakDir RestorePending(PakDir paks, PakDirMetadata? metadata) {
            paks.PendingPublications.AddRange(metadata?.PendingPublications ?? []);
            return paks;
        }

        public static ModManagerMetadata ToJsonType(IModManager manager) =>
            manager switch {
                ModManager m => new StandardModManagerMetadata(
                    m.EnabledModReleaseCoordinates,
                    m.Mods,
                    m.PakDir switch {
                        PakDir pd => ToPakMetadata(pd),
                        _ => null
                    }
                ),

                _ => throw new ArgumentOutOfRangeException(nameof(manager), manager,
                    $"Attempt to extract metadata from unknown IModManager implementation: {manager}")
            };

        internal static PakDirMetadata ToPakMetadata(PakDir paks) =>
            paks.LegacySavedMetadata ?? new PakDirMetadata(paks.DirPath, paks.ManagedPaks, paks.DefaultSigPath, paks.CachePath,
                paks.PendingPublications.Count == 0 ? null : paks.PendingPublications, paks.Isolated, paks.Inventory.KeptFiles);
    }

    [UnionTag(nameof(Kind))]
    [UnionCase(typeof(StandardModManagerMetadata), ModManagerMetadataKind.StandardModManager)]
    public abstract record ModManagerMetadata(string Kind);

    public record StandardModManagerMetadata(
        IEnumerable<ReleaseCoordinates> EnabledModReleases,
        IEnumerable<Mod>? CachedMods,
        PakDirMetadata? PakDir
    ) : ModManagerMetadata(ModManagerMetadataKind.StandardModManager);

    public record PakDirMetadata(string DirPath, IEnumerable<ManagedPak> ManagedPaks,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? DefaultSigPath = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? CachePath = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        IEnumerable<ManagedPak>? PendingPublications = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        bool Isolated = false,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        IReadOnlyDictionary<string, string>? KeptFiles = null);

    internal static class ModManagerMetadataKind {
        public const string StandardModManager = "StandardModManager";
    }
}