using log4net;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Mods;

internal static class UnmanagedPakRecovery {
    private static readonly ILog Logger = LogManager.GetLogger(nameof(UnmanagedPakRecovery));
    internal static async Task<bool> Recover(PakDir paks, IEnumerable<Release> known,
        IUserDialogueSpawner dialogue, ICollection<Release> adopted, bool alwaysKeepUnmanagedPaks, PakReadCache cache,
        Func<IReadOnlyList<Release>, IReadOnlyList<Release>> preparePlan,
        Action<Action, IReadOnlyList<ManagedPak>>? stageChanges = null) {
        var managed = paks.ManagedPaks.ToList();
        bool IsPending(PakInventoryFile file) => file.Pending != null;
        var files = await paks.Inventory.ReadForRecoveryAsync(known, cache);

        var duplicates = new List<(PakInventoryFile Duplicate, PakInventoryFile Retained)>();
        var unmanaged = new List<PakInventoryFile>();
        // An intent cannot authorize duplicate cleanup, even for identical release bytes.
        unmanaged.AddRange(files.Where(file => !file.Managed && IsPending(file)));
        // A profile's unrequested files stay user-owned, including byte-identical copies.
        if (paks.Isolated) unmanaged.AddRange(files.Where(file => !file.Managed && !IsPending(file)));
        foreach (var group in files.Where(file => !paks.Isolated && !IsPending(file)).GroupBy(file => file.Hash)) {
            var ordered = group.OrderByDescending(file => file.Managed).ThenBy(file => file.Path.Length)
                .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var retained = ordered[0];
            foreach (var duplicate in ordered.Skip(1).Where(file => !file.Managed)) {
                Logger.Info($"Detected duplicate pak: {duplicate.Path}; retained: {retained.Path}; SHA-512: {duplicate.Hash}");
                duplicates.Add((duplicate, retained));
            }
            if (!retained.Managed) unmanaged.Add(retained);
        }

        var duplicatePaths = duplicates.Select(pair => pair.Duplicate.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        unmanaged.AddRange(duplicates.Select(pair => pair.Duplicate));
        var unconfirmed = unmanaged.Where(file => IsPending(file)
            || file.Release != null && !paks.Isolated && !duplicatePaths.Contains(file.Path) || !file.KeepApproved).ToList();
        var automaticKeep = alwaysKeepUnmanagedPaks && !unconfirmed.Any(IsPending);
        var updates = new List<DependencyUpdate>();
        if (!automaticKeep) {
            var uncached = unconfirmed.Where(file => file.Release == null
                && !cache.TryGetVersion(file.Path, file.Hash!, out _)).Select(file => file.Path).ToHashSet();
            var scanCount = uncached.Count;
            var progress = new MemoryProgress("Scanning pak versions");
            var closeProgress = scanCount > 0 ? dialogue.DisplayProgress(progress) : null;
            try {
                var completed = 0;
                foreach (var file in unconfirmed) {
                    var version = file.Release?.Tag;
                    if (file.Release == null) {
                        var needsScan = uncached.Contains(file.Path);
                        if (needsScan) progress.Report(100.0 * completed / scanCount,
                            $"Scanning pak {completed + 1} of {scanCount}: {Path.GetFileName(file.Path)}");
                        version = await cache.Version(file.Path, file.Hash!);
                        if (needsScan) {
                            completed++;
                            progress.Report(100.0 * completed / scanCount);
                        }
                    }
                    updates.Add(new DependencyUpdate(Path.GetFileName(file.Path), null, version ?? "Unknown",
                        file.Release?.ReleaseUrl ?? "", file.Release?.Info.Name ?? "Unrecognized pak"));
                }
            }
            finally {
                closeProgress?.Invoke();
            }
        }
        var choice = automaticKeep || unconfirmed.Count == 0 ? UserDialogueChoice.Yes : dialogue.DisplayUpdateMessage(
            "Unmanaged Mods detected", "Unmanaged Mods detected. Keep them or remove them?", "Keep", "Remove", "Cancel",
            updates);
        if (choice != UserDialogueChoice.Yes && choice != UserDialogueChoice.No) return false;
        var detected = choice == UserDialogueChoice.Yes
            ? unmanaged.Where(file => file.Release != null && !duplicatePaths.Contains(file.Path)).Select(file => file.Release!)
                .OrderByDescending(release => release.Version).DistinctBy(ModIdentifier.FromRelease).ToList()
            : [];
        var plan = preparePlan(detected);

        var adoptedPaks = new List<ManagedPak>();
        if (choice == UserDialogueChoice.Yes) {
            // CLI consent retains unrequested bytes without changing the command's roots.
            foreach (var file in unmanaged.Where(file => file.Release != null && !duplicatePaths.Contains(file.Path)
                && (!paks.Isolated || IsPending(file) || plan.Any(release =>
                    ReleaseCoordinates.FromRelease(release) == ReleaseCoordinates.FromRelease(file.Release!))))
                .OrderByDescending(file => file.Release!.Version)) {
                var release = file.Release!;
                adoptedPaks.Add(new ManagedPak(ReleaseCoordinates.FromRelease(release), Path.GetFileName(file.Path), managed.Count + adopted.Count));
                // Enable one detected version per mod; installation cleans up other managed versions.
                if (!adopted.Any(existing => ModIdentifier.FromRelease(existing) == ModIdentifier.FromRelease(release))) adopted.Add(release);
            }
        }
        void Apply() {
            // Recheck after all confirmations, before deleting files or changing ownership.
            foreach (var file in files) cache.Validate(file.Path, file.Hash!);
            foreach (var file in unmanaged.Where(IsPending)) {
                foreach (var other in files.Where(other => other.Path != file.Path && other.Hash == file.Hash)) {
                    var signature = Path.ChangeExtension(file.Path, ".sig");
                    var otherSignature = Path.ChangeExtension(other.Path, ".sig");
                    if (File.Exists(signature) != File.Exists(otherSignature)
                        || File.Exists(signature) && !File.ReadAllBytes(signature).SequenceEqual(File.ReadAllBytes(otherSignature)))
                        throw new IOException($"Conflicting duplicate signature; files were preserved: {signature}");
                }
            }
            foreach (var (duplicate, retained) in duplicates) {
                var signature = Path.ChangeExtension(duplicate.Path, ".sig");
                var retainedSignature = Path.ChangeExtension(retained.Path, ".sig");
                if (File.Exists(signature) && (!File.Exists(retainedSignature)
                    || !File.ReadAllBytes(signature).SequenceEqual(File.ReadAllBytes(retainedSignature))))
                    throw new IOException($"Conflicting duplicate signature; files were preserved: {signature}");
            }
            var removals = choice == UserDialogueChoice.No ? unconfirmed : [];
            foreach (var file in removals)
                if (Directory.Exists(Path.ChangeExtension(file.Path, ".sig")))
                    throw new IOException($"Signature destination is a directory; files were preserved: {file.Path}");
            foreach (var file in removals) {
                File.Delete(Path.ChangeExtension(file.Path, ".sig"));
                File.Delete(file.Path);
                Logger.Info($"Removed unmanaged pak: {file.Path}; SHA-512: {file.Hash}");
            }
            foreach (var pak in adoptedPaks) paks.TrackPak(pak);
            paks.Inventory.ReplaceKeptFiles(unmanaged.Where(file =>
                    !adoptedPaks.Any(pak => pak.PakFileName.Equals(Path.GetFileName(file.Path), StringComparison.OrdinalIgnoreCase))
                    && (choice == UserDialogueChoice.Yes || !unconfirmed.Contains(file)))
                .ToDictionary(file => Path.GetFileName(file.Path), file => file.Hash!, StringComparer.OrdinalIgnoreCase));
            if (paks.PendingPublications.Count > 0) {
                paks.PendingPublications.Clear();
                paks.Persistence?.Save();
            }
        }
        if (stageChanges == null) Apply();
        else stageChanges(Apply, adoptedPaks);
        return true;
    }
}