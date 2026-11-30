using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

/// <summary>Prepares registered DLLs and signed paks for a profile with explicit release pins.</summary>
public static class ProfileLaunchPreparer {
    public static IChivalry2LaunchPreparer<LaunchOptions> Create(IModManager manager,
        IReadOnlyList<ReleaseCoordinates> requested, IChivalry2LaunchPreparer<LaunchOptions> dlls, IUserDialogueSpawner dialogue,
        CancellationToken token) {
        var installer = new Chivalry2ModsInstaller(manager, dialogue, preparePlan: (roots, options) => {
            CheckPins(manager, requested);
            foreach (var coordinate in requested) {
                if (!roots.Any(coordinate.Matches))
                    throw new InvalidOperationException($"Requested mod pin changed during preparation: {coordinate}");
            }
            var plan = PakLaunchPlan.Create(manager, roots: roots, cancellationToken: token);
            options.PreparedDlls!.ValidatePakPlan(plan, options.ServerLaunchOptions.IsSome);
            return plan;
        });
        var checkpoint = Chivalry2LaunchPreparer.Create<LaunchOptions>(launch => {
            token.ThrowIfCancellationRequested();
            return launch;
        });
        return checkpoint.AndThen(dlls).AndThen(checkpoint).AndThen(installer)
            .AndThen(checkpoint).Sub(SigPreparer.CreateForProfile(manager.PakDir, dialogue)).AndThen(checkpoint);
    }

    public static void ValidateReleases(IModManager manager, IEnumerable<ReleaseCoordinates> requested) {
        CheckPins(manager, requested);
        PakLaunchPlan.Create(manager);
    }

    private static void CheckPins(IModManager manager, IEnumerable<ReleaseCoordinates> requested) {
        foreach (var coordinate in requested) {
            if (manager.GetRelease(coordinate).IsNone)
                throw new ArgumentException($"Requested mod release was not found: {coordinate.Org}/{coordinate.ModuleName}:{coordinate.Version}");
        }
        if (manager.GetLatestRelease(CommonMods.UnchainedMods).IsNone)
            throw new InvalidOperationException("The registry must provide a stable Chiv2-Community/Unchained-Mods release.");
    }
}