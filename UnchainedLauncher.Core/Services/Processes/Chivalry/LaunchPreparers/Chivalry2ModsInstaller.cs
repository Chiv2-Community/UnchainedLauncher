using LanguageExt;
using log4net;
using UnchainedLauncher.Core.Extensions;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers {
    using static LanguageExt.Prelude;

    public class Chivalry2ModsInstaller : IChivalry2LaunchPreparer<LaunchOptions> {
        private readonly ILog _logger = LogManager.GetLogger(typeof(Chivalry2ModsInstaller));
        private readonly IUserDialogueSpawner _userDialogueSpawner;
        private readonly IUnmanagedPakSettings? _settings;
        private readonly Func<IReadOnlyList<Release>, LaunchOptions, PakLaunchPlan>? _preparePlan;
        private IModManager _modManager { get; }

        public Chivalry2ModsInstaller(IModManager modManager, IUserDialogueSpawner dialogueSpawner, IUnmanagedPakSettings? settings = null,
            Func<IReadOnlyList<Release>, LaunchOptions, PakLaunchPlan>? preparePlan = null) {
            _modManager = modManager;
            _userDialogueSpawner = dialogueSpawner;
            _settings = settings;
            _preparePlan = preparePlan;
        }

        public async Task<Option<LaunchOptions>> PrepareLaunch(LaunchOptions options) {
            Option<LaunchOptions> result;
            try {
                // Retry a failed checkpoint before making further filesystem changes.
                if (_modManager.PakDir is PakDir paks) paks.Persistence?.Save();
                result = await PrepareLaunchCore(options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                _logger.Error("Failed to persist mod ownership.", ex);
                _userDialogueSpawner.DisplayMessage($"Could not save mod ownership. Launch cancelled; retry after resolving file permissions or disk space.\n{ex.Message}");
                result = None;
            }
            return result;
        }

        private async Task<Option<LaunchOptions>> PrepareLaunchCore(LaunchOptions options) {
            var includeDependencies = _settings?.AutomaticallyDownloadPakDependencies ?? true;
            IReadOnlyList<Release> releasesToInstall = [];
            var adopted = new List<Release>();
            if (!await _modManager.PakDir.RecoverReleases(_modManager.GetEnabledModReleases().ToList(),
                _modManager.Mods.SelectMany(mod => mod.Releases), _userDialogueSpawner, adopted, _settings?.AlwaysKeepUnmanagedPaks == true,
                roots => releasesToInstall = (_preparePlan?.Invoke(roots, options)
                    ?? PakLaunchPlan.Create(_modManager, includeDependencies, roots)).Releases)) return None;
            foreach (var release in adopted) _modManager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
            return await InstallResolvedAsync(releasesToInstall) ? Some(options) : None;
        }

        public async Task<bool> InstallResolvedAsync(IReadOnlyList<Release> releasesToInstall,
            Func<Release, bool>? allowDownload = null) {
            _logger.LogListInfo("Installing the following releases:", releasesToInstall.Select(ReleaseCoordinates.FromRelease).ToList());

            // Install mods via ModManager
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