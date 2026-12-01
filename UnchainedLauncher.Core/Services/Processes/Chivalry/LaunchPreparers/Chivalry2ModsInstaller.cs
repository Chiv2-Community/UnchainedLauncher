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
        private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };
        private readonly ILog _logger = LogManager.GetLogger(typeof(Chivalry2ModsInstaller));
        private readonly IUserDialogueSpawner _userDialogueSpawner;
        private readonly IUnmanagedPakSettings? _settings;
        private IModManager _modManager { get; }
        private readonly string? _pluginDirectory;
        private readonly string? _dllCache;
        private readonly HttpClient? _client;
        private readonly CancellationToken _token;
        private readonly DllManager? _plugins;

        public Chivalry2ModsInstaller(IModManager modManager, IUserDialogueSpawner dialogueSpawner, IUnmanagedPakSettings? settings = null) {
            _modManager = modManager;
            _userDialogueSpawner = dialogueSpawner;
            _settings = settings;
        }

        public Chivalry2ModsInstaller(IModManager modManager, IUserDialogueSpawner dialogueSpawner,
            IUnmanagedPakSettings settings, DllManager plugins) : this(modManager, dialogueSpawner, settings) {
            _plugins = plugins;
        }

        public Chivalry2ModsInstaller(string pluginDirectory, IModManager modManager, IUserDialogueSpawner dialogueSpawner,
            CancellationToken cancellationToken = default,
            HttpClient? client = null, string? cacheDirectory = null) : this(modManager, dialogueSpawner) {
            _pluginDirectory = pluginDirectory;
            _dllCache = cacheDirectory;
            _client = client;
            _token = cancellationToken;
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

        public async Task<PreparedLaunch?> PrepareAsync(LaunchOptions options) {
            _token.ThrowIfCancellationRequested();
            DllManager? plugins = _plugins;
            ResolvedDependencies? resolved = null;
            if (plugins != null) {
                await RefreshPluginSelectionsAsync(plugins, options);
                options = options with {
                    EnabledReleases = _modManager.EnabledModReleaseCoordinates.ToArray(),
                    EnabledDlls = plugins.GetEnabledReleases(options.ServerLaunchOptions.IsSome)
                        .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray(),
                    Dependencies = options.Dependencies with {
                        AutomaticallyEnablePakDependencies = _settings!.AutomaticallyDownloadPakDependencies,
                        AutomaticallyDownloadPakDependencies = _settings.AutomaticallyDownloadPakDependencies,
                        AllowUnmanagedPakDependencies = !_settings.AutomaticallyDownloadPakDependencies
                    }
                };
            }
            if (_pluginDirectory != null) {
                var registry = _modManager.ModRegistry as AggregateModRegistry ?? new AggregateModRegistry(_modManager.ModRegistry);
                var catalog = await DllCatalog.ReadAsync(registry, _token);
                if (catalog.Errors.Count != 0)
                    throw new InvalidOperationException("DLL registry loading failed: " + string.Join("; ", catalog.Errors));
                var releases = catalog.Packages.SelectMany(package => package.Releases).ToArray();
                plugins = DllManager.CreateForLaunch(_pluginDirectory, releases, [], _client ?? Client,
                    () => DependencyResolver.Resolve(_modManager.Mods.SelectMany(mod => mod.Releases).ToArray(),
                        releases,
                        resolved!.Paks.Select(ReleaseCoordinates.FromRelease).ToArray(),
                        resolved.Dlls.Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray(),
                        options.Dependencies with {
                            AutomaticallyEnablePakDependencies = false,
                            AutomaticallyEnableDllDependencies = false
                        }, options.ServerLaunchOptions.IsSome, cancellationToken: _token).Paks, _dllCache);
            }
            if (plugins != null)
                ValidateReleases(_modManager, options.EnabledReleases, requireCommon: !options.Dependencies.AllowUnmanagedPakDependencies);
            try {
                // Retry a failed checkpoint before making further filesystem changes.
                if (_modManager.PakDir is PakDir paks) paks.Persistence?.Save();
                var includeDependencies = _settings?.AutomaticallyDownloadPakDependencies ?? true;
                IReadOnlyList<Release> releasesToInstall = [];
                var adopted = new List<Release>();
                if (!await _modManager.PakDir.RecoverReleases(_modManager.GetEnabledModReleases().ToList(),
                    _modManager.Mods.SelectMany(mod => mod.Releases), _userDialogueSpawner, adopted, _settings?.AlwaysKeepUnmanagedPaks == true,
                    roots => releasesToInstall = plugins != null
                        ? (resolved = ResolveTargets(options, plugins, roots)).Paks
                        : PakLaunchPlan.Create(_modManager, includeDependencies, roots).Releases)) return null;
                _token.ThrowIfCancellationRequested();
                foreach (var release in adopted) _modManager.EnableModRelease(ReleaseCoordinates.FromRelease(release));
                Func<Release, bool>? allowDownload = null;
                if (plugins != null) {
                    foreach (var release in releasesToInstall) {
                        var coordinate = ReleaseCoordinates.FromRelease(release);
                        if (!_modManager.EnabledModReleaseCoordinates.Contains(coordinate) && !_modManager.EnableModRelease(coordinate))
                            throw new InvalidOperationException("Could not enable resolved pak dependency.");
                    }
                    foreach (var release in resolved!.Dlls) plugins.SetEnabled(release, true);
                    var explicitDlls = options.EnabledDlls.Select(root => root.Org + "/" + root.ModuleName)
                        .Append(DllManager.DefaultPluginId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    try {
                        await plugins.PrepareAsync(options.ServerLaunchOptions.IsSome, options.CheckForDependencyUpdates, _token,
                            release => options.Dependencies.AutomaticallyDownloadDllDependencies || explicitDlls.Contains(release.Id));
                    }
                    catch (InvalidDataException ex) { throw new InvalidOperationException(ex.Message, ex); }
                    var explicitPaks = options.EnabledReleases.Select(root => root.Org + "/" + root.ModuleName)
                        .Concat(adopted.Select(release => release.Info.Organization + "/" + release.Info.RepoName))
                        .Append(CommonMods.UnchainedMods.Org + "/" + CommonMods.UnchainedMods.ModuleName)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    allowDownload = release => options.Dependencies.AutomaticallyDownloadPakDependencies ||
                        explicitPaks.Contains(release.Info.Organization + "/" + release.Info.RepoName);
                }
                if (!await InstallResolvedAsync(releasesToInstall, allowDownload)) return null;
                _token.ThrowIfCancellationRequested();
                if (plugins != null &&
                    (await SigPreparer.CreateForProfile(_modManager.PakDir, _userDialogueSpawner).PrepareLaunch(Unit.Default)).IsNone) return null;
                return new PreparedLaunch(options, plugins);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                _logger.Error("Failed to persist mod ownership.", ex);
                _userDialogueSpawner.DisplayMessage($"Could not save mod ownership. Launch cancelled; retry after resolving file permissions or disk space.\n{ex.Message}");
                return null;
            }
        }

        private async Task RefreshPluginSelectionsAsync(DllManager plugins, LaunchOptions options) {
            if (!options.CheckForDependencyUpdates) return;
            try { await plugins.RefreshAsync(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
                _logger.Warn("DLL refresh unavailable; retaining cached approvals.", ex);
            }
            foreach (var (current, latest) in plugins.GetUpdateCandidates(options.ServerLaunchOptions.IsSome, options.AllowUnstablePluginReleases)) {
                var update = new DependencyUpdate(latest.EffectiveFileName, current.Version, latest.Version,
                    latest.GithubReleaseUrl, latest.Info?.Description ?? "Native plugin");
                if (_userDialogueSpawner.DisplayUpdateMessage("Update plugin", $"Would you like to update {latest.Info?.Name ?? latest.Id}?",
                    "yes", "no", null, update) == UserDialogueChoice.Yes)
                    plugins.SetEnabled(latest, true);
            }
        }

        private ResolvedDependencies ResolveTargets(LaunchOptions options, DllManager plugins, IReadOnlyList<Release> roots) {
            var requestedPaks = roots.Select(ReleaseCoordinates.FromRelease).ToList();
            var common = _modManager.GetLatestRelease(CommonMods.UnchainedMods);
            if (!options.Dependencies.AllowUnmanagedPakDependencies && !requestedPaks.Any(CommonMods.UnchainedMods.Matches) && common.IsSome)
                requestedPaks.Insert(0, ReleaseCoordinates.FromRelease(common.IfNone(() => throw new InvalidOperationException())));
            var requestedDlls = options.EnabledDlls.ToList();
            if (_pluginDirectory != null && !requestedDlls.Any(root => (root.Org + "/" + root.ModuleName).Equals(DllManager.DefaultPluginId, StringComparison.OrdinalIgnoreCase)))
                requestedDlls.Insert(0, new("Chiv2-Community", "UnchainedPlugin", "latest"));
            var paks = _modManager.Mods.SelectMany(mod => mod.Releases).ToArray();
            var available = new AvailableDependencies(
                options.Dependencies.AutomaticallyDownloadPakDependencies ? [] :
                    paks.Where(_modManager.PakDir.IsAvailableLocally).Select(ReleaseCoordinates.FromRelease).ToArray(),
                options.Dependencies.AutomaticallyDownloadDllDependencies ? [] :
                    plugins.Releases.Where(plugins.IsAvailableLocally)
                        .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray());
            return DependencyResolver.Resolve(paks, plugins.Releases, requestedPaks, requestedDlls,
                options.Dependencies with { AllowUnstableDlls = options.AllowUnstablePluginReleases || options.Dependencies.AllowUnstableDlls },
                options.ServerLaunchOptions.IsSome, available, _token);
        }

        public static void ValidateReleases(IModManager manager, IEnumerable<ReleaseCoordinates> requested, bool requireCommon = true) {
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