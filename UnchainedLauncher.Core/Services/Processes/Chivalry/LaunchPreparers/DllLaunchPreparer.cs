using LanguageExt;
using log4net;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers {
    public sealed class DllLaunchPreparer(DllManager manager, IUserDialogueSpawner dialogue) : IChivalry2LaunchPreparer<LaunchOptions> {
        /// <summary>Prepares explicit options plus the required UnchainedPlugin default, without saved GUI selections.</summary>
        public static IChivalry2LaunchPreparer<LaunchOptions> ForTargets(
            AggregateModRegistry registry, IModManager mods, string directory,
            CancellationToken cancellationToken = default, HttpClient? client = null, string? cacheDirectory = null) =>
            Chivalry2LaunchPreparer.Create<LaunchOptions>(async options => options with {
                PreparedDlls = await TargetedDllPlanner.PrepareAsync(options, registry, mods, directory,
                    cancellationToken, client, cacheDirectory)
            });

        public async Task<Option<LaunchOptions>> PrepareLaunch(LaunchOptions options) {
            try {
                var server = options.ServerLaunchOptions.IsSome;
                if (options.CheckForDependencyUpdates) {
                    try { await manager.RefreshAsync(); }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
                        LogManager.GetLogger(typeof(DllLaunchPreparer)).Warn("DLL refresh unavailable; retaining cached approvals.", ex);
                    }
                    foreach (var (current, latest) in manager.GetUpdateCandidates(server, options.AllowUnstablePluginReleases)) {
                        var update = new DependencyUpdate(latest.EffectiveFileName, current.Version, latest.Version,
                            latest.GithubReleaseUrl, latest.Info?.Description ?? "Native plugin");
                        if (dialogue.DisplayUpdateMessage("Update plugin", $"Would you like to update {latest.Info?.Name ?? latest.Id}?",
                            "yes", "no", null, update) == UserDialogueChoice.Yes)
                            manager.SetEnabled(latest, true);
                    }
                }
                await manager.PrepareAsync(server: server, allowDownloads: options.CheckForDependencyUpdates);
                return options;
            }
            catch (Exception ex) {
                LogManager.GetLogger(typeof(DllLaunchPreparer)).Error("DLL validation failed", ex);
                dialogue.DisplayMessage($"DLL validation failed: {ex.Message}");
                return LanguageExt.Prelude.None;
            }
        }
    }
}