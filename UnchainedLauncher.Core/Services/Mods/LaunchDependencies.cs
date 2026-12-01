using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;

namespace UnchainedLauncher.Core.Services.Mods;

public static class LaunchDependencies {
    public static Release[] SelectedPaks(IModManager manager) =>
        manager.EnabledModReleaseCoordinates.Select(coordinate => manager.GetRelease(coordinate)
            .IfNone(() => throw new ArgumentException($"Selected mod release was not found: {coordinate}"))).ToArray();

    public static ResolvedDependencies Resolve(IModManager manager, LaunchOptions options, DllManager? plugins = null,
        IReadOnlyList<Release>? roots = null, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        roots ??= SelectedPaks(manager);
        var requested = roots.Select(ReleaseCoordinates.FromRelease).ToList();
        var common = manager.GetLatestRelease(CommonMods.UnchainedMods);
        if (!options.Dependencies.AllowUnmanagedPakDependencies && !requested.Any(CommonMods.UnchainedMods.Matches) && common.IsSome)
            requested.Insert(0, ReleaseCoordinates.FromRelease(common.IfNone(() => throw new InvalidOperationException())));
        var rootCoordinates = roots.Select(ReleaseCoordinates.FromRelease).ToHashSet();
        var paks = manager.Mods.SelectMany(mod => mod.Releases)
            .Where(release => !rootCoordinates.Contains(ReleaseCoordinates.FromRelease(release))).Concat(roots).ToArray();
        var dlls = plugins?.Releases ?? [];
        var available = new AvailableDependencies(
            !options.Dependencies.AutomaticallyEnablePakDependencies || options.Dependencies.AutomaticallyDownloadPakDependencies ? [] :
                paks.Where(manager.PakDir.IsAvailableLocally).Select(ReleaseCoordinates.FromRelease).ToArray(),
            !options.Dependencies.AutomaticallyEnableDllDependencies || options.Dependencies.AutomaticallyDownloadDllDependencies ? [] :
                dlls.Where(release => plugins!.IsAvailableLocally(release))
                    .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray());
        return DependencyResolver.Resolve(paks, dlls, requested, options.EnabledDlls,
            options.Dependencies with { AllowUnstableDlls = options.AllowUnstablePluginReleases || options.Dependencies.AllowUnstableDlls },
            options.ServerLaunchOptions.IsSome, available, cancellationToken);
    }
}