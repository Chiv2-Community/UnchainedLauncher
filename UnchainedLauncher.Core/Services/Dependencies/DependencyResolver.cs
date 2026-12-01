using Semver;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Dependencies;

public sealed record DependencyResolutionSettings(
    bool AutomaticallyEnablePakDependencies = true,
    bool AutomaticallyEnableDllDependencies = true,
    bool AutomaticallyDownloadPakDependencies = true,
    bool AutomaticallyDownloadDllDependencies = true,
    bool AllowUnstablePaks = false,
    bool AllowUnstableDlls = false,
    bool AllowUnmanagedPakDependencies = false);

/// <summary>Registry-approved releases already available without a download.</summary>
public sealed record AvailableDependencies(
    IReadOnlyList<ReleaseCoordinates> Paks,
    IReadOnlyList<ReleaseCoordinates> Dlls);

public sealed record ResolvedDependencies(IReadOnlyList<Release> Paks, IReadOnlyList<DllRelease> Dlls);

/// <summary>Resolves both package kinds together without changing selections or files.</summary>
public static class DependencyResolver {
    public static ResolvedDependencies ResolveSelected(IReadOnlyList<Release> paks, IReadOnlyList<DllRelease> dlls,
        bool server = false, bool allowUnmanagedPakDependencies = false) =>
        Resolve(paks, dlls, paks.Select(ReleaseCoordinates.FromRelease).ToArray(),
            dlls.Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray(),
            new(AutomaticallyEnablePakDependencies: false, AutomaticallyEnableDllDependencies: false,
                AutomaticallyDownloadPakDependencies: false, AutomaticallyDownloadDllDependencies: false,
                AllowUnmanagedPakDependencies: allowUnmanagedPakDependencies), server);

    private enum Kind { Pak, Dll }
    private sealed record Candidate(Kind Kind, string Id, string Tag, SemVersion? Version,
        IReadOnlyList<Dependency> Paks, IReadOnlyList<Dependency> Dlls, Release? Pak, DllRelease? Dll) {
        public string Key => $"{Kind}:{Id}";
    }
    private sealed record Requirement(Kind Kind, string Id, string Version, bool Exact) {
        public string Key => $"{Kind}:{Id}";
    }

    public static ResolvedDependencies Resolve(
        IReadOnlyList<Release> paks, IReadOnlyList<DllRelease> dlls,
        IReadOnlyList<ReleaseCoordinates> selectedPaks, IReadOnlyList<ReleaseCoordinates> selectedDlls,
        DependencyResolutionSettings settings, bool server = false,
        AvailableDependencies? available = null, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = paks.Select(pak => new Candidate(Kind.Pak, Id(ReleaseCoordinates.FromRelease(pak)),
                pak.Tag, pak.Version, pak.Info.EffectiveModDependencies, pak.Info.EffectivePluginDependencies, pak, null))
            .Concat(dlls.Where(dll => dll.Info?.Target is null or "shared" || dll.Info.Target == (server ? "server" : "client"))
                .Select(dll => new Candidate(Kind.Dll, dll.Id, dll.Tag ?? dll.Version,
                    SemVersion.Parse(dll.Version, SemVersionStyles.Strict), dll.Info?.RequiredMods ?? [],
                    dll.Info?.RequiredPlugins ?? [], null, dll)))
            .GroupBy(candidate => candidate.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(candidate => candidate.Version)
                .ThenBy(candidate => candidate.Tag, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);
        var roots = selectedPaks.Select(coordinate => new Requirement(Kind.Pak, Id(coordinate), coordinate.Version, true))
            .Concat(selectedDlls.Select(coordinate => new Requirement(Kind.Dll, Id(coordinate), coordinate.Version, true))).ToArray();
        var requested = roots.Select(root => root.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(root => root.Version != "latest")) {
            if (pins.TryGetValue(root.Key, out var previous) && previous != root.Version)
                throw new InvalidOperationException($"Conflicting {root.Kind} pins: {root.Id}");
            pins[root.Key] = root.Version;
        }
        var localPaks = (available?.Paks ?? []).Select(coordinate => LocalKey(Id(coordinate), coordinate.Version))
            .ToHashSet(StringComparer.Ordinal);
        var localDlls = (available?.Dlls ?? []).Select(coordinate => LocalKey(Id(coordinate), coordinate.Version))
            .ToHashSet(StringComparer.Ordinal);
        var chosen = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
        ResolvedDependencies? result = null;
        if (!Search(roots, out var error)) throw new InvalidOperationException(error);
        return result!;

        bool Search(IReadOnlyList<Requirement> pending, out string? failure) {
            cancellationToken.ThrowIfCancellationRequested();
            failure = null;
            if (pending.Count == 0) {
                try {
                    result = new ResolvedDependencies(Order(Kind.Pak).Select(candidate => candidate.Pak!).ToArray(),
                        Order(Kind.Dll).Select(candidate => candidate.Dll!).ToArray());
                    return true;
                }
                catch (InvalidOperationException ex) { failure = ex.Message; return false; }
            }
            var requirement = pending[0];
            if (chosen.TryGetValue(requirement.Key, out var selected)) {
                if (Accept(selected, requirement)) return Search(pending.Skip(1).ToArray(), out failure);
                failure = $"Incompatible {requirement.Kind} dependency: {requirement.Id} {requirement.Version}";
                return false;
            }
            var explicitSelection = requested.Contains(requirement.Key);
            var autoEnable = requirement.Kind == Kind.Pak
                ? settings.AutomaticallyEnablePakDependencies : settings.AutomaticallyEnableDllDependencies;
            if (!explicitSelection && !autoEnable) {
                failure = $"Automatic enabling of {requirement.Kind} dependencies is disabled: {requirement.Id}";
                return false;
            }
            if (!catalog.TryGetValue(requirement.Key, out var candidates)) {
                failure = $"Missing {requirement.Kind} dependency for launch target: {requirement.Id}";
                return false;
            }
            var pinned = pins.TryGetValue(requirement.Key, out var pin);
            var unstable = requirement.Kind == Kind.Pak ? settings.AllowUnstablePaks : settings.AllowUnstableDlls;
            var autoDownload = requirement.Kind == Kind.Pak
                ? settings.AutomaticallyDownloadPakDependencies : settings.AutomaticallyDownloadDllDependencies;
            var local = requirement.Kind == Kind.Pak ? localPaks : localDlls;
            failure = $"No compatible {requirement.Kind} dependency: {requirement.Id} {requirement.Version}";
            foreach (var candidate in candidates.Where(candidate => Accept(candidate, requirement))
                         .Where(candidate => !pinned || candidate.Tag == pin)
                         .Where(candidate => pinned || candidate.Version?.IsRelease == true || unstable && candidate.Version != null)
                         .Where(candidate => explicitSelection || autoDownload || local.Contains(LocalKey(candidate.Id, candidate.Tag)))) {
                chosen.Add(candidate.Key, candidate);
                // Development files may satisfy unselected pak-to-pak edges, never DLL requirements.
                var next = candidate.Paks.Select(dependency => Edge(Kind.Pak, dependency))
                    .Where(edge => !settings.AllowUnmanagedPakDependencies || candidate.Kind != Kind.Pak || requested.Contains(edge.Key))
                    .Concat(candidate.Dlls.Select(dependency => Edge(Kind.Dll, dependency)))
                    .Concat(pending.Skip(1)).ToArray();
                if (Search(next, out failure)) return true;
                chosen.Remove(candidate.Key);
            }
            return false;
        }

        // Cross-kind cycles are valid: both sets are prepared before either is launched.
        // Same-kind cycles cannot supply a dependency-first install/load order.
        IReadOnlyList<Candidate> Order(Kind kind) {
            var ordered = new List<Candidate>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots.Where(root => root.Kind == kind)) Visit(root.Key);
            foreach (var candidate in chosen.Values.Where(candidate => candidate.Kind == kind)) Visit(candidate.Key);
            return ordered;

            void Visit(string key) {
                cancellationToken.ThrowIfCancellationRequested();
                if (visited.Contains(key)) return;
                if (!visiting.Add(key)) throw new InvalidOperationException($"{kind} dependencies contain a cycle: {key}");
                var candidate = chosen[key];
                foreach (var dependency in kind == Kind.Pak ? candidate.Paks : candidate.Dlls) {
                    var dependencyKey = Edge(kind, dependency).Key;
                    if (chosen.ContainsKey(dependencyKey)) Visit(dependencyKey);
                }
                visiting.Remove(key);
                visited.Add(key);
                ordered.Add(candidate);
            }
        }
    }

    private static string Id(ReleaseCoordinates coordinate) => coordinate.Org + "/" + coordinate.ModuleName;
    private static string LocalKey(string id, string tag) => id.ToUpperInvariant() + ":" + tag;
    private static Requirement Edge(Kind kind, Dependency dependency) =>
        new(kind, dependency.Organization + "/" + dependency.RepoName, dependency.Version, false);
    private static bool Accept(Candidate candidate, Requirement requirement) => requirement.Exact
        ? requirement.Version == "latest" || candidate.Tag == requirement.Version
        : requirement.Version == "*" || candidate.Version != null &&
            PluginInfo.MatchesVersion(candidate.Version.ToString(), requirement.Version);
}