using LanguageExt;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public sealed record PreparedProfile(LaunchOptions Options, DllManager Dlls);

public static class ProfileLaunchPreparer {
    public static async Task<PreparedProfile?> PrepareAsync(LaunchOptions options, IModManager manager,
        AggregateModRegistry registry, string pluginDirectory, IUserDialogueSpawner dialogue,
        CancellationToken token = default, HttpClient? client = null, string? cacheDirectory = null) {
        token.ThrowIfCancellationRequested();
        ValidateReleases(manager, options.EnabledReleases);
        var catalog = await DllCatalog.ReadAsync(registry, token);
        if (catalog.Errors.Count != 0)
            throw new InvalidOperationException("DLL registry loading failed: " + string.Join("; ", catalog.Errors));
        var dlls = catalog.Packages.SelectMany(package => package.Releases).ToArray();
        ResolvedDependencies? resolved = null;
        var adopted = new List<Release>();
        try {
            if (manager.PakDir is PakDir paks) paks.Persistence?.Save();
            // Recovery supplies the complete root set, including explicitly adopted paks,
            // before resolution or any package download/installation.
            if (!await manager.PakDir.RecoverReleases(manager.GetEnabledModReleases().ToList(),
                manager.Mods.SelectMany(mod => mod.Releases), dialogue, adopted, false,
                roots => (resolved = DllLaunchPreparer.ResolveTargets(options, manager, dlls,
                    pluginDirectory, cacheDirectory, roots, token)).Paks)) return null;
            token.ThrowIfCancellationRequested();
            foreach (var release in adopted) manager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
            var plan = resolved ?? throw new InvalidOperationException("Profile recovery did not resolve dependencies.");
            var plugins = await DllLaunchPreparer.PrepareResolvedAsync(options, manager, dlls, plan,
                pluginDirectory, token, client, cacheDirectory);
            var explicitPaks = options.EnabledReleases.Select(coordinate => coordinate.Org + "/" + coordinate.ModuleName)
                .Concat(adopted.Select(release => release.Info.Organization + "/" + release.Info.RepoName))
                .Append(CommonMods.UnchainedMods.Org + "/" + CommonMods.UnchainedMods.ModuleName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var installer = new Chivalry2ModsInstaller(manager, dialogue);
            if (!await installer.InstallResolvedAsync(plan.Paks, release =>
                options.Dependencies.AutomaticallyDownloadPakDependencies ||
                explicitPaks.Contains(release.Info.Organization + "/" + release.Info.RepoName))) return null;
            token.ThrowIfCancellationRequested();
            if ((await SigPreparer.CreateForProfile(manager.PakDir, dialogue).PrepareLaunch(Unit.Default)).IsNone) return null;
            return new PreparedProfile(options, plugins);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            dialogue.DisplayMessage($"Could not prepare profile: {ex.Message}");
            return null;
        }
    }

    public static void ValidateReleases(IModManager manager, IEnumerable<ReleaseCoordinates> requested) {
        var selections = requested.ToArray();
        foreach (var coordinate in selections) {
            if (manager.GetRelease(coordinate).IsNone)
                throw new ArgumentException($"Requested mod release was not found: {coordinate.Org}/{coordinate.ModuleName}:{coordinate.Version}");
        }
        var common = manager.GetLatestRelease(CommonMods.UnchainedMods);
        if (common.IsNone)
            throw new InvalidOperationException("The registry must provide a stable Chiv2-Community/Unchained-Mods release.");
        var pinnedCommon = selections.FirstOrDefault(CommonMods.UnchainedMods.Matches);
        if (pinnedCommon != null && pinnedCommon.Version != common.IfNone(() => throw new InvalidOperationException()).Tag)
            throw new ArgumentException("Dependency resolution selected conflicting versions of Unchained-Mods.");
    }
}