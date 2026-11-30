using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public sealed partial class DllLaunchPreparer {
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static async Task<DllManager> PrepareTargetsAsync(LaunchOptions options, AggregateModRegistry registry,
        IModManager mods, string directory, CancellationToken cancellationToken = default,
        HttpClient? client = null, string? cacheDirectory = null) {
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = await DllCatalog.ReadAsync(registry, cancellationToken);
        if (catalog.Errors.Count != 0) throw new InvalidOperationException("DLL registry loading failed: " + string.Join("; ", catalog.Errors));
        var releases = catalog.Packages.SelectMany(package => package.Releases).ToArray();
        if (mods.EnabledModReleaseCoordinates.Any() || options.EnabledReleases.Any() || releases.Any(release => release.Info?.RequiredMods.Count > 0)) {
            var fetched = await mods.UpdateModsList();
            if (fetched.HasErrors) throw new InvalidOperationException("Pak registry loading failed while resolving dependencies.");
        }
        var resolved = ResolveTargets(options, mods, releases, directory, cacheDirectory, null, cancellationToken);
        return await PrepareResolvedAsync(options, mods, releases, resolved, directory, cancellationToken, client, cacheDirectory);
    }

    internal static ResolvedDependencies ResolveTargets(LaunchOptions options, IModManager mods,
        IReadOnlyList<DllRelease> dlls, string directory, string? cacheDirectory,
        IReadOnlyList<Release>? roots, CancellationToken token) {
        var requestedPaks = (roots?.Select(ReleaseCoordinates.FromRelease) ?? mods.EnabledModReleaseCoordinates).ToList();
        var common = mods.GetLatestRelease(CommonMods.UnchainedMods);
        if (!requestedPaks.Any(CommonMods.UnchainedMods.Matches) && common.IsSome)
            requestedPaks.Insert(0, ReleaseCoordinates.FromRelease(common.IfNone(() => throw new InvalidOperationException())));
        var requestedDlls = options.EnabledDlls.ToList();
        if (!requestedDlls.Any(root => (root.Org + "/" + root.ModuleName).Equals(DllManager.DefaultPluginId, StringComparison.OrdinalIgnoreCase)))
            requestedDlls.Insert(0, new("Chiv2-Community", "UnchainedPlugin", "latest"));
        var paks = mods.Mods.SelectMany(mod => mod.Releases).ToArray();
        var available = new AvailableDependencies(
            options.Dependencies.AutomaticallyDownloadPakDependencies ? [] :
                paks.Where(release => PakAvailable(mods.PakDir, release)).Select(ReleaseCoordinates.FromRelease).ToArray(),
            options.Dependencies.AutomaticallyDownloadDllDependencies ? [] :
                dlls.Where(release => DllAvailable(directory, cacheDirectory, release))
                    .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray());
        return DependencyResolver.Resolve(paks, dlls, requestedPaks, requestedDlls,
            options.Dependencies with { AllowUnstableDlls = options.AllowUnstablePluginReleases || options.Dependencies.AllowUnstableDlls },
            options.ServerLaunchOptions.IsSome, available, token);
    }

    internal static async Task<DllManager> PrepareResolvedAsync(LaunchOptions options, IModManager mods,
        IReadOnlyList<DllRelease> catalog, ResolvedDependencies resolved, string directory,
        CancellationToken token, HttpClient? client, string? cacheDirectory) {
        foreach (var release in resolved.Paks) {
            var coordinate = ReleaseCoordinates.FromRelease(release);
            if (!mods.EnabledModReleaseCoordinates.Contains(coordinate) && !mods.EnableModRelease(coordinate))
                throw new InvalidOperationException("Could not enable resolved pak dependency.");
        }
        var server = options.ServerLaunchOptions.IsSome;
        var pinnedPaks = resolved.Paks.Select(ReleaseCoordinates.FromRelease).ToArray();
        var pinnedDlls = resolved.Dlls.Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray();
        IReadOnlyList<Release> Revalidate() => DependencyResolver.Resolve(mods.Mods.SelectMany(mod => mod.Releases).ToArray(),
            catalog, pinnedPaks, pinnedDlls, options.Dependencies with {
                AutomaticallyEnablePakDependencies = false,
                AutomaticallyEnableDllDependencies = false
            }, server, cancellationToken: token).Paks;
        var manager = DllManager.CreateForLaunch(directory, catalog, resolved.Dlls, client ?? Client, Revalidate, cacheDirectory);
        var explicitDlls = options.EnabledDlls.Select(root => root.Org + "/" + root.ModuleName)
            .Append(DllManager.DefaultPluginId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try {
            await manager.PrepareAsync(server, options.CheckForDependencyUpdates, token,
                release => options.Dependencies.AutomaticallyDownloadDllDependencies || explicitDlls.Contains(release.Id));
        }
        catch (InvalidDataException ex) { throw new InvalidOperationException(ex.Message, ex); }
        var files = manager.OpenForInjection(server);
        try {
            var inventory = System.Text.Json.JsonSerializer.Serialize(resolved.Dlls.Select((release, i) => new {
                Repository = "https://github.com/" + release.Id,
                Tag = release.Tag ?? release.Version,
                Hash = release.Sha256,
                release.Size,
                Path = files[i].Path
            }));
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "dll_manager.json");
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                await File.WriteAllTextAsync(temporary, inventory, token);
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { foreach (var file in files) file.Dispose(); }
        return manager;
    }

    private static bool DllAvailable(string directory, string? cacheDirectory, DllRelease release) {
        var cache = cacheDirectory ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(directory))!, ".cache", "dlls");
        return new[] {
            Path.Combine(cache, release.Sha256, release.EffectiveFileName),
            Path.Combine(directory, "Managed", release.Organization, release.Name, release.EffectiveFileName),
            Path.Combine(directory, "Managed", release.Organization, release.Name, release.Sha256, release.EffectiveFileName),
            Path.Combine(directory, ".dll-managed", release.Sha256, release.EffectiveFileName)
        }.Any(path => Verified(path, stream => DllManager.ValidateBytes(stream, release)));
    }

    private static bool PakAvailable(IPakDir directory, Release release) {
        if (directory is not PakDir managed) return false;
        var paths = managed.ManagedPaks.Where(pak => pak.Coordinates == ReleaseCoordinates.FromRelease(release))
            .Select(pak => Path.Combine(directory.DirPath, pak.PakFileName)).ToList();
        if (directory is PakDir { CachePath: { } cache })
            paths.Add(Path.Combine(cache, release.ReleaseHash.ToLowerInvariant(), "mod.pak"));
        return paths.Any(path => Verified(path, stream => {
            if (!Convert.ToHexString(SHA512.HashData(stream)).Equals(release.ReleaseHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Pak hash mismatch.");
        }));
    }

    private static bool Verified(string path, Action<Stream> validate) {
        try { using var stream = File.OpenRead(path); validate(stream); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}