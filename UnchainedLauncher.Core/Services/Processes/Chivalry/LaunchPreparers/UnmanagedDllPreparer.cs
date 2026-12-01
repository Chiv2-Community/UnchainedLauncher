using LanguageExt;
using System.Security.Cryptography;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public sealed class UnmanagedDllPreparer(
    string directory, bool enabled, IUserDialogueSpawner dialogue, DllManager? manager = null)
    : IChivalry2LaunchPreparer<LaunchOptions> {
    private sealed record Snapshot(string Path, long Size, string Sha256);
    private IReadOnlyList<Snapshot> _approved = [];

    public bool Prepare() {
        _approved = [];
        if (!enabled || !Directory.Exists(directory)) return true;
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath).OrderBy(path => path, StringComparer.Ordinal)
            .Where(path => manager?.IsManagedFile(path) != true)
            .Select(ReadSnapshot).ToArray();
        if (files.Length == 0) return true;
        var choice = dialogue.DisplayUpdateMessage("Unmanaged DLLs detected",
            "Unsafe DLL loading is enabled. Keep and load these DLLs, or remove them?",
            "Keep", "Remove", "Cancel",
            files.Select(file => new DependencyUpdate(
                Path.GetRelativePath(directory, file.Path), null, file.Sha256, "", "Unmanaged DLL")).ToArray());
        if (choice is not (UserDialogueChoice.Yes or UserDialogueChoice.No)) return false;
        // Consent applies to these bytes, not to files discovered later.
        foreach (var file in files) {
            using var validated = Open(file);
        }
        if (choice == UserDialogueChoice.Yes) _approved = files;
        else foreach (var file in files)
                DllManager.DeleteValidated(file.Path, stream => Validate(file, stream));
        return true;
    }

    private static Snapshot ReadSnapshot(string path) {
        using var stream = File.OpenRead(path);
        return new(path, stream.Length, Convert.ToHexString(SHA256.HashData(stream)));
    }

    private static ValidatedDll Open(Snapshot file) {
        var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try {
            Validate(file, stream);
            return new(file.Path, stream, file.Size, file.Sha256);
        }
        catch { stream.Dispose(); throw; }
    }

    private static void Validate(Snapshot file, Stream stream) {
        if (stream.Length != file.Size ||
            !Convert.ToHexString(SHA256.HashData(stream)).Equals(file.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException($"Unmanaged DLL changed after consent: {file.Path}");
    }

    internal IReadOnlyList<ValidatedDll> OpenForInjection() {
        var files = new List<ValidatedDll>();
        try {
            foreach (var file in _approved) files.Add(Open(file));
            return files;
        }
        catch {
            foreach (var file in files) file.Dispose();
            throw;
        }
    }

    public Task<Option<LaunchOptions>> PrepareLaunch(LaunchOptions options) {
        try { return Task.FromResult(Prepare() ? Option<LaunchOptions>.Some(options) : Option<LaunchOptions>.None); }
        catch (Exception error) {
            dialogue.DisplayMessage($"Could not prepare unmanaged DLLs. Launch cancelled.\n{error.Message}");
            return Task.FromResult(Option<LaunchOptions>.None);
        }
    }
}