using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public sealed partial class DllLaunchPreparer {
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };

    /// <summary>Prepares explicit targets without reading or changing saved GUI selections.</summary>
    public static async Task<DllManager> PrepareTargetsAsync(LaunchOptions options, AggregateModRegistry registry,
        IModManager mods, string directory, CancellationToken cancellationToken = default,
        HttpClient? client = null, string? cacheDirectory = null) {
        directory = Path.GetFullPath(directory);
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = await DllCatalog.ReadAsync(registry, cancellationToken);
        if (catalog.Errors.Count != 0) throw new InvalidOperationException("DLL registry loading failed: " + string.Join("; ", catalog.Errors));
        var server = options.ServerLaunchOptions.IsSome;
        var requested = options.EnabledDlls;
        if (!requested.Any(root => (root.Org + "/" + root.ModuleName).Equals(DllManager.DefaultPluginId, StringComparison.OrdinalIgnoreCase)))
            requested = [new("Chiv2-Community", "UnchainedPlugin", "latest"), .. requested];
        var releases = DllTargetPlanner.Resolve(catalog.Packages.SelectMany(package => package.Releases).ToArray(),
            requested, server, options.AllowUnstablePluginReleases);
        if (releases.Any(r => r.Info?.RequiredMods.Count > 0)) {
            var fetched = await mods.UpdateModsList();
            if (fetched.HasErrors) throw new InvalidOperationException("Pak registry loading failed while resolving DLL dependencies.");
        }
        var selectedPaks = PakLaunchPlan.Create(mods, cancellationToken: cancellationToken).Releases;
        var paksToEnable = DllTargetPlanner.ResolvePaks(releases, selectedPaks, mods.Mods.SelectMany(mod => mod.Releases).ToArray());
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