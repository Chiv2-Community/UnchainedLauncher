using StructuredINI;
using System.Globalization;
using System.Security.Cryptography;
using UnchainedLauncher.Core.INIModels.Game;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.INIModels;

public sealed record IniFilePreparation(string Name, IniDocument? Patch = null, byte[]? Content = null, string? CacheDirectory = null);
public sealed record IniRotation(IReadOnlyList<string> Maps, int StartIndex, bool RestoreSavedIndex);
public sealed record IniPreparationOptions(string Directory, IReadOnlyList<IniFilePreparation> Files, IniRotation? Rotation = null,
    bool IsConfigRoot = true);

public static class IniPreparation {
    public static void MoveProfile(string source, string destination) {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (source.Equals(destination, comparison)) return;
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException($"INI profile destination already exists; both profiles were preserved: {destination}");
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.Move(source, destination);
    }

    private const string GameModeSection = "/Script/TBL.TBLGameMode";
    [INISection(GameModeSection)]
    private sealed record SavedRotation(int MapListIndex = -1);

    public static IniPreparationOptions ServerDefaults(string directory) {
        var writer = new StructuredINIWriter();
        if (!writer.BufferWrite(new TBLTitleScreen()) || !writer.BufferWrite(new TBLGameInstance()))
            throw new InvalidDataException("Could not serialize server startup defaults.");
        return new(directory, [new("Game.ini", writer.ToDocument())]);
    }

    public static IniPreparationOptions FromModel(string directory, Chivalry2INI model) {
        IniFilePreparation File(string name, object value) {
            var writer = new StructuredINIWriter();
            if (!writer.BufferWrite(value)) throw new InvalidDataException($"Could not serialize {name}.");
            return new(name, writer.ToDocument());
        }
        return new(directory, [File("Engine.ini", model.Engine), File("Game.ini", model.Game),
            File("GameUserSettings.ini", model.GameUserSettings)]);
    }

    public static LaunchOptions Prepare(LaunchOptions options, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var plans = options.IniPreparations.Select(ResolveRotation).ToArray();
        // Resolve every saved index before any publication.
        foreach (var plan in plans) Apply(plan, cancellationToken);
        var rotation = plans.LastOrDefault(plan => plan.Rotation != null)?.Rotation;
        return rotation == null ? options : options with {
            ServerLaunchOptions = options.ServerLaunchOptions.Map(server => server with { Map = rotation.Maps[rotation.StartIndex] }),
            IniPreparations = plans
        };
    }

    private static IniPreparationOptions ResolveRotation(IniPreparationOptions plan) {
        if (plan.Rotation is not { } rotation) return plan;
        var index = rotation.StartIndex;
        var path = Path.Combine(plan.Directory, "Game.ini");
        if (rotation.RestoreSavedIndex && File.Exists(path)) {
            try {
                var saved = new StructuredINIParser().Deserialize<SavedRotation>(File.ReadAllText(path)).MapListIndex;
                if (saved != -1) index = saved;
            }
            catch (Exception error) when (error is FormatException or OverflowException) {
                throw new ArgumentException("Saved Game.ini MapListIndex must be an integer; set starting-map to override it.", error);
            }
        }
        if (index < 0 || index >= rotation.Maps.Count)
            throw new ArgumentException("Saved Game.ini MapListIndex is outside map-rotation; set starting-map to select a valid slot.");
        var files = plan.Files.Select(file => {
            if (!file.Name.Equals("Game.ini", StringComparison.OrdinalIgnoreCase) || file.Patch == null) return file;
            var sections = file.Patch.Sections.Select(section => section.Name.Equals(GameModeSection, StringComparison.OrdinalIgnoreCase)
                ? section with {
                    Lines = section.Lines.Where(line => !line.TrimStart().StartsWith("MapListIndex=", StringComparison.OrdinalIgnoreCase))
                    .Append("MapListIndex=" + index.ToString(CultureInfo.InvariantCulture)).ToArray()
                } : section).ToArray();
            return file with { Patch = file.Patch with { Sections = sections } };
        }).ToArray();
        return plan with { Files = files, Rotation = rotation with { StartIndex = index } };
    }

    public static void Apply(IniPreparationOptions plan, CancellationToken cancellationToken = default) {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in plan.Files)
            if (string.IsNullOrWhiteSpace(file.Name) || file.Name.IndexOfAny(['/', '\\', ':', '\0']) >= 0
                || file.Name is "." or ".." || !names.Add(file.Name)
                || (file.Patch == null) == (file.Content == null)
                || file.Patch != null && !file.Name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Configuration destinations must be unique bare filenames with one patch or content snapshot.");
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.Files.Count == 0) return;
        Directory.CreateDirectory(plan.Directory);
        var staged = new List<(string Temporary, string Destination)>();
        try {
            foreach (var file in plan.Files) {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = Path.Combine(plan.Directory, file.Name);
                if (Directory.Exists(destination)) throw new IOException($"INI destination is a directory: {destination}");
                var temporary = Path.Combine(plan.Directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
                staged.Add((temporary, destination));
                var linked = false;
                if (file.Content != null) linked = StageContent(file, temporary, plan.IsConfigRoot);
                else {
                    if (File.Exists(destination)) File.Copy(destination, temporary);
                    if (!StructuredINIWriter.FromDocument(file.Patch!).WriteOut(temporary, plan.IsConfigRoot))
                        throw new IOException($"Could not prepare {destination}; launch cancelled.");
                }
                if (!linked) {
                    using var stream = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.None);
                    stream.Flush(flushToDisk: true);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (temporary, destination) in staged)
                if (plan.IsConfigRoot || !File.Exists(destination)
                    || !File.ReadAllBytes(destination).SequenceEqual(File.ReadAllBytes(temporary)))
                    File.Move(temporary, destination, overwrite: true);
        }
        finally {
            foreach (var (temporary, _) in staged) File.Delete(temporary);
        }
    }

    private static bool StageContent(IniFilePreparation file, string temporary, bool isConfigRoot) {
        if (file.CacheDirectory == null) {
            File.WriteAllBytes(temporary, file.Content!);
            return false;
        }
        var cached = EnsureCached(file.CacheDirectory, file.Content!);
        // Writable root configs must never share immutable cache bytes.
        if (!isConfigRoot && AssetCacheFiles.TryCreateHardLink(temporary, cached)) return true;
        File.WriteAllBytes(temporary, file.Content!);
        return false;
    }

    private static string EnsureCached(string directory, byte[] content) {
        var cached = Path.Combine(directory, Convert.ToHexStringLower(SHA256.HashData(content)));
        if (!File.Exists(cached)) {
            Directory.CreateDirectory(directory);
            var staged = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
            try {
                using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    output.Write(content);
                    output.Flush(flushToDisk: true);
                }
                try {
                    AssetCacheFiles.MoveNew(staged, cached);
                    return cached;
                }
                catch (IOException) when (File.Exists(cached)) { /* Validate the concurrent winner below. */ }
            }
            finally { File.Delete(staged); }
        }
        if (!File.ReadAllBytes(cached).AsSpan().SequenceEqual(content))
            throw new IOException("INI cache content mismatch.");
        return cached;
    }
}
