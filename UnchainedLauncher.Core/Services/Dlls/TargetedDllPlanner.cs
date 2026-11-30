using Semver;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;

namespace UnchainedLauncher.Core.Services.Dlls;

/// <summary>Resolves explicit launch targets and their dependencies into registry-approved DLLs.</summary>
public static class TargetedDllPlanner {
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static IReadOnlyList<DllRelease> Resolve(IReadOnlyList<DllCatalogEntry> packages,
        IEnumerable<ReleaseCoordinates> requested, bool server, bool allowUnstable) {
        var selected = new Dictionary<string, DllRelease>(StringComparer.OrdinalIgnoreCase);
        var roots = requested.ToList();
        // Targeted launches require UnchainedPlugin; an explicit pin overrides latest.
        // GUI launches use their persisted selection instead of this policy.
        if (!roots.Any(root => root.Org.Equals("Chiv2-Community", StringComparison.OrdinalIgnoreCase)
            && root.ModuleName.Equals("UnchainedPlugin", StringComparison.OrdinalIgnoreCase)))
            roots.Insert(0, new ReleaseCoordinates("Chiv2-Community", "UnchainedPlugin", "latest"));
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
        var emitted = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
            var package = packages.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (package == null) {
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
            var candidates = package.Releases.Where(Accept).Where(release => !pinned || (release.Tag ?? release.Version) == tag)
                .Where(release => release.Info == null || release.Info.Target == "shared" || release.Info.Target == (server ? "server" : "client"));
            if (!pinned) candidates = candidates.Where(r => allowUnstable || SemVersion.Parse(r.Version, SemVersionStyles.Strict).IsRelease);
            failure = $"DLL release not found for launch target: {id}:{requirement}";
            foreach (var release in candidates.OrderByDescending(r => SemVersion.Parse(r.Version, SemVersionStyles.Strict)).ThenByDescending(r => r.ReleaseDate)) {
                selected.Add(id, release);
                // Keep later roots in the same search so their constraints can reselect earlier dependencies.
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

    public static async Task<DllManager> PrepareAsync(LaunchOptions options, AggregateModRegistry registry,
        IModManager mods, string directory, CancellationToken cancellationToken = default,
        HttpClient? client = null, string? cacheDirectory = null) {
        directory = Path.GetFullPath(directory);
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = await DllCatalog.ReadAsync(registry, cancellationToken);
        if (catalog.Errors.Count != 0) throw new InvalidOperationException("DLL registry loading failed: " + string.Join("; ", catalog.Errors));
        var server = options.ServerLaunchOptions.IsSome;
        var releases = Resolve(catalog.Packages, options.EnabledDlls, server, options.AllowUnstablePluginReleases);
        if (releases.Any(r => r.Info?.RequiredMods.Count > 0)) {
            var fetched = await mods.UpdateModsList();
            if (fetched.HasErrors) throw new InvalidOperationException("Pak registry loading failed while resolving DLL dependencies.");
        }
        var selectedPaks = PakLaunchPlan.Create(mods, cancellationToken: cancellationToken).Releases;
        var paksToEnable = new List<Release>();
        foreach (var requirements in releases.SelectMany(r => r.Info?.RequiredMods ?? [])
                     .GroupBy(d => d.RepoUrl, StringComparer.OrdinalIgnoreCase)) {
            var id = ModIdentifier.FromDependency(requirements.First());
            bool Accept(Release release) => release.Version is { } version &&
                requirements.All(dependency => PluginInfo.MatchesVersion(version.ToString(), dependency.Version));
            var existing = selectedPaks.Where(r =>
                r.Info.RepoUrl.Equals(requirements.Key, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (existing.Length != 0) {
                if (existing.Any(r => !Accept(r)))
                    throw new InvalidOperationException("DLL pak dependency conflicts with selected mods.");
                continue;
            }
            var mod = mods.Mods.FirstOrDefault(m => m.LatestReleaseInfo.RepoUrl.Equals(requirements.Key, StringComparison.OrdinalIgnoreCase));
            var release = mod?.Releases.Where(Accept)
                .OrderByDescending(r => r.Version).FirstOrDefault()
                ?? throw new InvalidOperationException($"DLL pak dependency unavailable: {id.Org}/{id.ModuleName}");
            paksToEnable.Add(release);
        }
        foreach (var release in paksToEnable) {
            if (!mods.EnableModRelease(ReleaseCoordinates.FromRelease(release)))
                throw new InvalidOperationException("Could not enable DLL pak dependency.");
        }
        if (releases.Select(release => release.EffectiveFileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != releases.Count)
            throw new InvalidOperationException("DLL filename collision.");
        var manager = DllManager.CreateForLaunch(directory,
            catalog.Packages.SelectMany(package => package.Releases).ToArray(),
            releases, client ?? Client,
            () => PakLaunchPlan.Create(mods, cancellationToken: cancellationToken).Releases, cacheDirectory);
        try { await manager.PrepareAsync(server, options.CheckForDependencyUpdates, cancellationToken); }
        catch (InvalidDataException ex) { throw new InvalidOperationException(ex.Message, ex); }
        var files = manager.OpenForInjection(server);
        string[] paths;
        try { paths = files.Select(file => file.Path).ToArray(); }
        finally { foreach (var file in files) file.Dispose(); }
        var inventory = System.Text.Json.JsonSerializer.Serialize(releases.Select((release, i) => new {
            Repository = "https://github.com/" + release.Id,
            Tag = release.Tag ?? release.Version,
            Hash = release.Sha256,
            release.Size,
            Path = paths[i]
        }));
        var inventoryPath = Path.Combine(directory, "dll_manager.json");
        Directory.CreateDirectory(directory);
        var temporary = inventoryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            await File.WriteAllTextAsync(temporary, inventory, cancellationToken);
            File.Move(temporary, inventoryPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return manager;
    }

}