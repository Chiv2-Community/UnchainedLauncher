using System.Runtime.CompilerServices;
using System.Text.Json;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Mods;

/// <summary>A cached pak projection of the shared dependency resolver's result.</summary>
public sealed class PakLaunchPlan {
    public IReadOnlyList<Release> Releases { get; }
    private PakLaunchPlan(IEnumerable<Release> releases) => Releases = Array.AsReadOnly(releases.ToArray());
    private sealed record CacheEntry(Release[] Metadata, string Key, PakLaunchPlan Plan);
    private sealed class Cached { public CacheEntry? Value; }
    private static readonly ConditionalWeakTable<IModManager, Cached> Cache = new();

    public static PakLaunchPlan Create(IModManager manager, bool includeDependencies = true,
        IReadOnlyList<Release>? roots = null, CancellationToken cancellationToken = default,
        DllManager? plugins = null, bool server = false) {
        cancellationToken.ThrowIfCancellationRequested();
        roots ??= manager.EnabledModReleaseCoordinates.Select(coordinate =>
            manager.GetRelease(coordinate).IfNone(() => throw new ArgumentException($"Selected mod release was not found: {coordinate}"))).ToArray();
        var metadata = manager.Mods.SelectMany(mod => mod.Releases).ToArray();
        var identities = metadata.Concat(roots.OrderBy(release => ReleaseCoordinates.FromRelease(release).ToString(), StringComparer.Ordinal)).ToArray();
        var dlls = plugins?.Releases ?? [];
        var selectedDlls = dlls.Where(release => plugins!.IsEnabled(release))
            .Where(release => release.Info?.Target is null or "shared" || release.Info.Target == (server ? "server" : "client"))
            .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray();
        var key = JsonSerializer.Serialize(new {
            includeDependencies,
            server,
            Roots = roots.Select(ReleaseCoordinates.FromRelease).OrderBy(c => c.ToString(), StringComparer.Ordinal),
            Metadata = identities.Select(release => new {
                Coordinates = ReleaseCoordinates.FromRelease(release),
                Mods = release.Info.EffectiveModDependencies,
                Plugins = release.Info.EffectivePluginDependencies
            }),
            Dlls = dlls,
            SelectedDlls = selectedDlls
        });
        var cached = Cache.GetOrCreateValue(manager);
        var previous = cached.Value;
        if (previous != null && previous.Key == key && previous.Metadata.SequenceEqual(identities, ReferenceEqualityComparer.Instance))
            return previous.Plan;
        foreach (var group in roots.GroupBy(ModIdentifier.FromRelease)) {
            if (group.Select(release => release.Tag).Distinct().Count() != 1)
                throw new ArgumentException("Dependency resolution selected conflicting versions of a mod.");
        }
        IReadOnlyList<Release> resolved;
        if (includeDependencies) {
            var requested = roots.Select(ReleaseCoordinates.FromRelease).ToList();
            var common = manager.GetLatestRelease(CommonMods.UnchainedMods);
            if (common.IsSome) {
                var coordinate = ReleaseCoordinates.FromRelease(common.IfNone(() => throw new InvalidOperationException()));
                if (requested.Any(root => root.Matches(CommonMods.UnchainedMods) && root.Version != coordinate.Version))
                    throw new ArgumentException("Dependency resolution selected conflicting versions of Unchained-Mods.");
                if (!requested.Any(root => root.Matches(CommonMods.UnchainedMods))) requested.Add(coordinate);
            }
            requested = requested.OrderBy(root => root.Matches(CommonMods.UnchainedMods) ? "" : root.ToString(), StringComparer.Ordinal).ToList();
            var rootCoordinates = roots.Select(ReleaseCoordinates.FromRelease).ToHashSet();
            var current = metadata.Where(release => !rootCoordinates.Contains(ReleaseCoordinates.FromRelease(release))).Concat(roots).ToArray();
            resolved = DependencyResolver.Resolve(current, dlls, requested, selectedDlls,
                new(AutomaticallyEnableDllDependencies: false), server, cancellationToken: cancellationToken).Paks;
        }
        else {
            // Legacy GUI development mode deliberately leaves absent pak dependencies
            // to unmanaged files. It installs only the explicit roots; it is not resolution.
            var selected = roots.DistinctBy(ModIdentifier.FromRelease).ToDictionary(ModIdentifier.FromRelease);
            var ordered = new List<Release>();
            var visited = new HashSet<ModIdentifier>();
            var visiting = new HashSet<ModIdentifier>();
            foreach (var id in selected.Keys.OrderBy(id => id.ToString(), StringComparer.Ordinal)) Visit(id);
            resolved = ordered;

            void Visit(ModIdentifier id) {
                cancellationToken.ThrowIfCancellationRequested();
                if (visited.Contains(id)) return;
                if (!visiting.Add(id)) throw new InvalidOperationException($"Mod dependencies contain a cycle: {id}");
                var release = selected[id];
                foreach (var dependency in release.Info.EffectiveModDependencies) {
                    var dependencyId = ModIdentifier.FromDependency(dependency);
                    if (!selected.TryGetValue(dependencyId, out var target)) continue;
                    if (dependency.Version != "*" && (target.Version == null ||
                        !PluginInfo.MatchesVersion(target.Version.ToString(), dependency.Version)))
                        throw new InvalidOperationException($"Incompatible pak dependency: {dependencyId}");
                    Visit(dependencyId);
                }
                visiting.Remove(id);
                visited.Add(id);
                ordered.Add(release);
            }
        }
        var plan = new PakLaunchPlan(resolved);
        cached.Value = new CacheEntry(identities, key, plan);
        return plan;
    }
}