using LanguageExt;
using LanguageExt.UnsafeValueAccess;
using log4net;
using UnchainedLauncher.Core.Extensions;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Mods {

    public class ModManager : IModManager {
        private static readonly ILog Logger = LogManager.GetLogger(nameof(ModManager));

        public event ModEnabledHandler? ModEnabled;
        public event ModDisabledHandler? ModDisabled;
        public event EventHandler? MetadataRefreshed;

        public IEnumerable<ReleaseCoordinates> EnabledModReleaseCoordinates => _enabledModReleases;
        private readonly List<ReleaseCoordinates> _enabledModReleases;

        public IEnumerable<Mod> Mods => _mods;
        private readonly List<Mod> _mods;

        public bool NeedsMetadataRefresh { get; internal set; }

        public IModRegistry ModRegistry { get; }

        public IPakDir PakDir { get; }

        public ModManager(
            IModRegistry modRegistry,
            IPakDir pakDir,
            IEnumerable<ReleaseCoordinates> enabledMods,
            IEnumerable<Mod>? mods = null) {
            ModRegistry = modRegistry;
            PakDir = pakDir;
            _enabledModReleases = enabledMods.ToList();
            _mods = mods?.ToList() ?? new List<Mod>();
        }

        public bool DisableModRelease(ReleaseCoordinates release) {
            if (!_enabledModReleases.Contains(release)) return false;

            return this.GetRelease(release)
                .Match(
                    None: false,
                    Some: r => {
                        _enabledModReleases.Remove(release);
                        ModDisabled?.Invoke(r);
                        return true;
                    }
                );
        }

        public bool EnableModRelease(ReleaseCoordinates coordinates) {
            var maybeRelease = this.GetRelease(coordinates);
            if (maybeRelease.IsNone || _enabledModReleases.Contains(coordinates)) return false;

            var existing = this.GetCurrentlyEnabledReleaseForMod(coordinates);
            existing.IfSome(r => _enabledModReleases.Remove(ReleaseCoordinates.FromRelease(r)));
            var existingVersion = existing.Map(x => x.Tag).FirstOrDefault();

            _enabledModReleases.Add(coordinates);
            ModEnabled?.Invoke(maybeRelease.ValueUnsafe(), existingVersion);

            return true;
        }

        public bool EnableMod(ModIdentifier modId) =>
            this.GetLatestRelease(modId).Match(release => EnableModRelease(ReleaseCoordinates.FromRelease(release)), () => false);

        public bool DisableMod(ModIdentifier modId) =>
            this.GetCurrentlyEnabledReleaseForMod(modId).Match(release => DisableModRelease(ReleaseCoordinates.FromRelease(release)), () => false);


        public async Task<GetAllModsResult> UpdateModsList() {
            Logger.Info("Updating mods list...");
            var result = await ModRegistry.GetAllMods();
            var logLines = $"Got a total of {result.Mods.Count()} mods from {ModRegistry.Name}".Split("\n");
            logLines.ForEach(Logger.Info);

            if (result.HasErrors) {
                var errorCount = result.Errors.Count();
                Logger.Error($"Encountered {errorCount} errors while fetching mod list from registry");
                result.Errors
                    .ToList()
                    .ForEach(err => Logger.Error(err));

                // Exit early if we only encountered errors.
                if (!result.Mods.Any())
                    return result;
            }

            _mods.Clear();
            _mods.AddRange(result.Mods);
            NeedsMetadataRefresh = result.HasErrors;
            MetadataRefreshed?.Invoke(this, EventArgs.Empty);

            return result;
        }
    }
}