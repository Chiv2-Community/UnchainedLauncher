using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.Config.Games;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public static class InstallationPakPreparer {
    public static async Task<bool> PrepareAsync(string installation, IEnumerable<Release> releases, IUserDialogueSpawner dialogue,
        Func<string, Task<string>> nativePath, CancellationToken token) {
        var directory = Path.GetFullPath(Path.Combine(installation, FilePaths.PakDir));
        LegacyOwnershipMigration.RejectUnconvertedEvidence(directory);
        var paths = PakScanCache.GetPakPaths(directory, GameScanOptions.Chivalry2);
        if (paths.Length == 0) return true;
        var config = Path.Combine(installation, FilePaths.ModManagerConfigPath);
        var choices = Path.Combine(installation, FilePaths.ModCachePath, "cli_installation_pak_keep.json");
        SavedPakMigration.RejectLinks(config);
        SavedPakMigration.RejectLinks(choices);
        var metadata = File.Exists(config)
            ? JsonNode.Parse(File.ReadAllText(config))?["PakDir"]?.Deserialize<PakDirMetadata>() : null;
        if (metadata != null) {
            if (string.IsNullOrWhiteSpace(metadata.DirPath) || metadata.ManagedPaks == null)
                throw new InvalidDataException($"Invalid installation pak inventory: {config}");
            var configured = await nativePath(metadata.DirPath);
            if (configured.Length == 0 || !SavedPakMigration.SameDirectory(
                Path.GetFullPath(configured, Path.GetFullPath(installation)), directory)) metadata = null;
        }
        var managed = metadata?.ManagedPaks.ToArray() ?? [];
        var pending = metadata?.PendingPublications?.ToArray() ?? [];
        LegacyOwnershipMigration.Validate(directory, [.. managed, .. pending], allowDuplicateCoordinates: true);
        var inventory = new PakInventory(directory, managed, metadata?.KeptFiles);
        var kept = PakInventory.ValidateChoices(File.Exists(choices)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(choices))
                ?? throw new InvalidDataException($"Invalid Keep decisions: {choices}") : new Dictionary<string, string>());
        var hashes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Order(StringComparer.OrdinalIgnoreCase)) {
            SavedPakMigration.RejectLinks(path);
            using var stream = File.OpenRead(path);
            hashes.Add(path, Convert.ToHexString(await SHA512.HashDataAsync(stream, token)));
        }
        var files = PakInventory.Build(directory, releases.ToArray(), managed, pending, inventory, hashes).Files;
        var unknown = files.Where(f => f.Unmanaged && !f.KeepApproved &&
            !string.Equals(kept.GetValueOrDefault(Path.GetFileName(f.Path)), f.Hash, StringComparison.OrdinalIgnoreCase)).ToArray();
        var keep = false;
        if (unknown.Length > 0) {
            var answer = dialogue.DisplayUpdateMessage("Unmanaged installation paks", directory,
                "Keep", "Ignore", "Cancel", unknown.Select(f => new DependencyUpdate(Path.GetFileName(f.Path), null,
                    f.Release?.Version.ToString() ?? "Unknown", "", f.Replaced ? "Managed file has changed" : "Unmanaged")));
            if (answer is not (UserDialogueChoice.Yes or UserDialogueChoice.No)) return false;
            keep = answer == UserDialogueChoice.Yes;
        }
        var approved = keep ? files : files.Except(unknown).ToArray();
        foreach (var file in approved) {
            token.ThrowIfCancellationRequested();
            SavedPakMigration.RejectLinks(file.Path);
            using var stream = File.OpenRead(file.Path);
            var current = Convert.ToHexString(await SHA512.HashDataAsync(stream, token));
            if (!current.Equals(file.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Pak changed during preparation: {file.Path}");
        }
        if (keep) {
            foreach (var file in unknown) kept[Path.GetFileName(file.Path)] = file.Hash!;
            AtomicFile.WriteAllText(choices, JsonSerializer.Serialize(kept));
        }
        var template = Path.Combine(directory, "pakchunk0-WindowsNoEditor.sig");
        byte[]? signature = null;
        foreach (var file in approved) {
            token.ThrowIfCancellationRequested();
            var target = Path.ChangeExtension(file.Path, ".sig");
            SavedPakMigration.RejectLinks(target);
            if (File.Exists(target)) continue;
            SavedPakMigration.RejectLinks(template);
            signature ??= await File.ReadAllBytesAsync(template, token);
            AtomicFile.TryCreateAllBytes(target, signature);
        }
        return true;
    }
}