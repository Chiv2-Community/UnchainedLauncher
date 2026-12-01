using UnchainedLauncher.Core.JsonModels.ModMetadata;

namespace UnchainedLauncher.Core.Services.Mods;

/// <summary>Read-only registry recognition; matching bytes do not grant ownership or enable releases.</summary>
public sealed class PakReleaseLookup {
    private readonly ILookup<string, Release> releases;
    public IReadOnlyCollection<string> Hashes { get; }

    public PakReleaseLookup(IEnumerable<Release> releases) {
        this.releases = releases.OrderByDescending(release => release.Version)
            .ThenByDescending(release => release.ReleaseDate)
            .ToLookup(release => release.ReleaseHash, StringComparer.OrdinalIgnoreCase);
        Hashes = this.releases.Select(group => group.Key).ToArray();
    }

    public IReadOnlyDictionary<string, Release> MatchFiles(IReadOnlyDictionary<string, string?>? hashes) {
        var matches = new Dictionary<string, Release>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, hash) in hashes ?? new Dictionary<string, string?>())
            if (hash != null && releases[hash].FirstOrDefault() is { } release)
                matches[path] = release;
        return matches;
    }

    // Missing metadata or unreadable bytes cannot establish that an owned file was replaced.
    public static bool IsReplaced(Release? release, string? hash) =>
        release != null && !string.IsNullOrWhiteSpace(release.ReleaseHash) && hash != null
        && !hash.Equals(release.ReleaseHash, StringComparison.OrdinalIgnoreCase);
}