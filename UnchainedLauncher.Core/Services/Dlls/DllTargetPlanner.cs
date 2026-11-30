using Semver;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Dlls;

/// <summary>Plans explicit DLL targets without changing selections or files.</summary>
public static class DllTargetPlanner {
    public static IReadOnlyList<DllRelease> Resolve(IReadOnlyList<DllRelease> catalog,
        IEnumerable<ReleaseCoordinates> requested, bool server, bool allowUnstable) {
        var selected = new Dictionary<string, DllRelease>(StringComparer.OrdinalIgnoreCase);
        var roots = requested.ToList();
        var pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(root => root.Version != "latest")) {
            var id = root.Org + "/" + root.ModuleName;
            if (pins.TryGetValue(id, out var pin) && pin != root.Version)
                throw new InvalidOperationException($"Conflicting DLL requirements: {id}");
            pins[id] = root.Version;
        }
        if (!Search(roots.Select(root => (root.Org + "/" + root.ModuleName, root.Version, true, Array.Empty<string>())).ToArray(), out var error))
            throw new InvalidOperationException(error);
        var ordered = new List<DllRelease>();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots) Emit(root.Org + "/" + root.ModuleName);
        return ordered;

        bool Search(IReadOnlyList<(string Id, string Requirement, bool Exact, string[] Path)> pending, out string? failure) {
            failure = null;
            if (pending.Count == 0) return true;
            var (id, requirement, exact, path) = pending[0];
            if (path.Contains(id, StringComparer.OrdinalIgnoreCase)) {
                failure = $"Cyclic DLL dependency: {id}";
                return false;
            }
            var package = catalog.Where(release => release.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (package.Length == 0) {
                failure = $"DLL package not found: {id}";
                return false;
            }
            bool Accept(DllRelease r) => exact ? requirement == "latest" || (r.Tag ?? r.Version) == requirement
                : PluginInfo.MatchesVersion(r.Version, requirement);
            if (selected.TryGetValue(id, out var previous)) {
                if (Accept(previous)) return Search(pending.Skip(1).ToArray(), out failure);
                failure = $"Conflicting DLL requirements: {id}";
                return false;
            }
            var pinned = pins.TryGetValue(id, out var tag);
            var candidates = package.Where(Accept).Where(release => !pinned || (release.Tag ?? release.Version) == tag)
                .Where(release => release.Info == null || release.Info.Target == "shared" || release.Info.Target == (server ? "server" : "client"));
            if (!pinned) candidates = candidates.Where(r => allowUnstable || SemVersion.Parse(r.Version, SemVersionStyles.Strict).IsRelease);
            failure = $"DLL release not found for launch target: {id}:{requirement}";
            foreach (var release in candidates.OrderByDescending(r => SemVersion.Parse(r.Version, SemVersionStyles.Strict)).ThenByDescending(r => r.ReleaseDate)) {
                selected.Add(id, release);
                // Keep later roots in the search so their constraints can reselect earlier dependencies.
                List<(string Id, string Requirement, bool Exact, string[] Path)> next = [];
                foreach (var dependency in release.Info?.RequiredPlugins ?? []) {
                    var dep = ModIdentifier.FromDependency(dependency);
                    next.Add((dep.Org + "/" + dep.ModuleName, dependency.Version, false, [.. path, id]));
                }
                next.AddRange(pending.Skip(1));
                if (Search(next, out failure)) return true;
                selected.Remove(id);
            }
            return false;
        }

        void Emit(string id) {
            if (!emitted.Add(id)) return;
            var release = selected[id];
            foreach (var dependency in release.Info?.RequiredPlugins ?? []) {
                var dep = ModIdentifier.FromDependency(dependency);
                Emit(dep.Org + "/" + dep.ModuleName);
            }
            ordered.Add(release);
        }
    }

    /// <summary>Returns required pak selections; does not enable or install them.</summary>
    public static IReadOnlyList<Release> ResolvePaks(IReadOnlyList<DllRelease> plugins,
        IReadOnlyList<Release> selected, IReadOnlyList<Release> available) {
        var result = new List<Release>();
        foreach (var requirements in plugins.SelectMany(r => r.Info?.RequiredMods ?? [])
                     .GroupBy(d => d.RepoUrl, StringComparer.OrdinalIgnoreCase)) {
            var id = ModIdentifier.FromDependency(requirements.First());
            bool Accept(Release release) => release.Version is { } version &&
                requirements.All(dependency => PluginInfo.MatchesVersion(version.ToString(), dependency.Version));
            var existing = selected.Where(r =>
                r.Info.RepoUrl.Equals(requirements.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (existing.Length != 0) {
                if (existing.Any(r => !Accept(r)))
                    throw new InvalidOperationException("DLL pak dependency conflicts with selected mods.");
                continue;
            }
            var release = available.Where(r => r.Info.RepoUrl.Equals(requirements.Key, StringComparison.OrdinalIgnoreCase))
                .Where(Accept).OrderByDescending(r => r.Version).FirstOrDefault()
                ?? throw new InvalidOperationException($"DLL pak dependency unavailable: {id.Org}/{id.ModuleName}");
            result.Add(release);
        }
        return result;
    }
}