using LanguageExt;
using log4net;
using UnchainedLauncher.Core.Extensions;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers {
    using static LanguageExt.Prelude;

    public sealed record PreparedLaunch(LaunchOptions Options, DllManager? Dlls);

    public class Chivalry2ModsInstaller : IChivalry2LaunchPreparer<LaunchOptions> {
        private readonly ILog _logger = LogManager.GetLogger(typeof(Chivalry2ModsInstaller));
        private readonly IUserDialogueSpawner _userDialogueSpawner;
        private readonly IModManager _modManager;
        private readonly DllManager? _plugins;
        private readonly UnmanagedDllConsent? _unmanagedDlls;

        public Chivalry2ModsInstaller(IModManager modManager, IUserDialogueSpawner dialogueSpawner, DllManager? plugins = null,
            UnmanagedDllConsent? unmanagedDlls = null) {
            _modManager = modManager;
            _userDialogueSpawner = dialogueSpawner;
            _plugins = plugins;
            _unmanagedDlls = unmanagedDlls;
        }

        public async Task<Option<LaunchOptions>> PrepareLaunch(LaunchOptions options) {
            try {
                var result = await PrepareAsync(options);
                return result == null ? None : Some(result.Options);
            }
            catch (Exception ex) {
                _logger.Error("Mod preparation failed.", ex);
                _userDialogueSpawner.DisplayMessage($"Mod preparation failed: {ex.Message}");
                return None;
            }
        }

        public static async Task<bool> RecoverInstallationAsync(string installation, IEnumerable<Release> releases,
            IUserDialogueSpawner dialogue, Func<string, Task<string>> nativePath, CancellationToken token) {
            var (paks, save) = await ModManagerPersistence.OpenInstallationInventory(installation, nativePath);
            token.ThrowIfCancellationRequested();
            if (!await paks.RecoverReleases([], releases, dialogue, resolvePlan: _ => [])) return false;
            token.ThrowIfCancellationRequested();
            save();
            return (await SigPreparer.Create(paks, dialogue).PrepareLaunch(Unit.Default)).IsSome;
        }

        public async Task<PreparedLaunch?> PrepareAsync(LaunchOptions options, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            ResolvedDependencies? resolved = null;
            if (_plugins != null || options.RequireCommonMods)
                ValidateReleases(_modManager, options.EnabledReleases, requireCommon: options.RequireCommonMods);
            try {
                // Retry a failed checkpoint before making further filesystem changes.
                if (_modManager.PakDir is PakDir paks) paks.Persistence?.Save();
                var adopted = new List<Release>();
                var recovered = await _modManager.PakDir.RecoverReleases(LaunchDependencies.SelectedPaks(_modManager),
                    _modManager.Mods.SelectMany(mod => mod.Releases), _userDialogueSpawner, adopted, options.KeepUnmanagedPaks,
                    roots => (resolved = LaunchDependencies.Resolve(_modManager, options, _plugins, roots, cancellationToken)).Paks);
                cancellationToken.ThrowIfCancellationRequested();
                if (!recovered) return null;
                if (resolved == null) throw new InvalidOperationException("Pak recovery did not resolve launch dependencies.");
                if (_unmanagedDlls != null && !_unmanagedDlls.Prepare(cancellationToken)) return null;
                foreach (var release in adopted) _modManager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
                if (_plugins != null) {
                    foreach (var release in resolved.Paks) {
                        var coordinate = ReleaseCoordinates.FromRelease(release);
                        if (!_modManager.EnabledModReleaseCoordinates.Contains(coordinate) && !_modManager.EnableModRelease(coordinate))
                            throw new InvalidOperationException("Could not enable resolved pak dependency.");
                    }
                    foreach (var release in resolved.Dlls) _plugins.SetEnabled(release, true);
                    var explicitDlls = options.EnabledDlls.Select(root => root.Org + "/" + root.ModuleName)
                        .Append(DllManager.DefaultPluginId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    try {
                        await _plugins.PrepareAsync(options.ServerLaunchOptions.IsSome, options.CheckForDependencyUpdates, cancellationToken,
                            release => options.Dependencies.AutomaticallyDownloadDllDependencies || explicitDlls.Contains(release.Id));
                    }
                    catch (InvalidDataException ex) { throw new InvalidOperationException(ex.Message, ex); }
                }
                var explicitPaks = options.EnabledReleases.Select(root => root.Org + "/" + root.ModuleName)
                    .Concat(adopted.Select(release => release.Info.Organization + "/" + release.Info.RepoName))
                    .Append(CommonMods.UnchainedMods.Org + "/" + CommonMods.UnchainedMods.ModuleName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!await InstallResolvedAsync(resolved.Paks, release => options.Dependencies.AutomaticallyDownloadPakDependencies ||
                    explicitPaks.Contains(release.Info.Organization + "/" + release.Info.RepoName))) return null;
                cancellationToken.ThrowIfCancellationRequested();
                if (_plugins != null &&
                    (await SigPreparer.Create(_modManager.PakDir, _userDialogueSpawner).PrepareLaunch(Unit.Default)).IsNone) return null;
                return new PreparedLaunch(options, _plugins);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                _logger.Error("Failed to persist mod ownership.", ex);
                _userDialogueSpawner.DisplayMessage($"Could not save mod ownership. Launch cancelled; retry after resolving file permissions or disk space.\n{ex.Message}");
                return null;
            }
        }

        private static void ValidateReleases(IModManager manager, IEnumerable<ReleaseCoordinates> requested, bool requireCommon) {
            var selections = requested.ToArray();
            foreach (var coordinate in selections) {
                if (manager.GetRelease(coordinate).IsNone)
                    throw new ArgumentException($"Requested mod release was not found: {coordinate.Org}/{coordinate.ModuleName}:{coordinate.Version}");
            }
            if (!requireCommon) return;
            var common = manager.GetLatestRelease(CommonMods.UnchainedMods);
            if (common.IsNone)
                throw new InvalidOperationException("The registry must provide a stable Chiv2-Community/Unchained-Mods release.");
            var pinnedCommon = selections.FirstOrDefault(CommonMods.UnchainedMods.Matches);
            if (pinnedCommon != null && pinnedCommon.Version != common.IfNone(() => throw new InvalidOperationException()).Tag)
                throw new ArgumentException("Dependency resolution selected conflicting versions of Unchained-Mods.");
        }

        private async Task<bool> InstallResolvedAsync(IReadOnlyList<Release> releasesToInstall,
            Func<Release, bool> allowDownload) {
            _logger.LogListInfo("Installing the following releases:", releasesToInstall.Select(ReleaseCoordinates.FromRelease).ToList());

            var progresses = new AccumulatedMemoryProgress(taskName: "Installing releases");
            var closeProgressWindow = _userDialogueSpawner.DisplayProgress(progresses);

            List<Either<LanguageExt.Common.Error, ManagedPak>> installResults;
            try {
                installResults = await _modManager.InstallMods(releasesToInstall, progresses, allowDownload).ToListAsync();
            }
            finally {
                closeProgressWindow();
            }

            var (errors, successes) =
                installResults.Partition()
                    .MapFirst(x => x.ToList())
                    .MapSecond(x => x.ToList());

            successes.ForEach(succ => _logger.Debug($"Successfully installed {succ.Coordinates.ModuleName} version {succ.Coordinates.Version}"));

            if (errors.Count != 0) {
                errors.ForEach(e => _logger.Error($"Failed to install releases: {e.Message}"));
                _userDialogueSpawner.DisplayMessage(
                    $"There were errors while installing releases:\n " +
                    $"{string.Join("\n\n", errors)}\n" +
                    "Launch cancelled. Resolve the pak setup errors before launching."
                    );
                return false;
            }

            return true;
        }
    }
}