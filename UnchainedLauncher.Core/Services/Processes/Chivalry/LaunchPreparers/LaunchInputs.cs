using log4net;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public sealed record LaunchInputs(LaunchOptions Options, DllManager Dlls) {
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly ILog Logger = LogManager.GetLogger(typeof(LaunchInputs));

    public static async Task<LaunchInputs> FromRequestAsync(IModManager mods, LaunchOptions options, string pluginDirectory,
        CancellationToken cancellationToken = default, HttpClient? client = null, string? cacheDirectory = null) {
        cancellationToken.ThrowIfCancellationRequested();
        var registry = mods.ModRegistry as AggregateModRegistry ?? new AggregateModRegistry(mods.ModRegistry);
        var catalog = await DllCatalog.ReadAsync(registry, cancellationToken);
        if (catalog.Errors.Count != 0)
            throw new InvalidOperationException("DLL registry loading failed: " + string.Join("; ", catalog.Errors));
        var selected = options.EnabledDlls.ToList();
        if (!selected.Any(root => (root.Org + "/" + root.ModuleName).Equals(DllManager.DefaultPluginId, StringComparison.OrdinalIgnoreCase)))
            selected.Insert(0, new("Chiv2-Community", "UnchainedPlugin", "latest"));
        options = options with { EnabledDlls = selected, RequireCommonMods = !options.Dependencies.AllowUnmanagedPakDependencies };
        var plugins = DllManager.CreateForLaunch(pluginDirectory, catalog.Packages.SelectMany(package => package.Releases).ToArray(),
            [], client ?? Client, () => LaunchDependencies.SelectedPaks(mods), cacheDirectory, options.Dependencies.AllowUnmanagedPakDependencies);
        return new LaunchInputs(options, plugins);
    }

    public static LaunchOptions WithPakSettings(LaunchOptions options, IUnmanagedPakSettings settings) =>
        options with {
            KeepUnmanagedPaks = settings.AlwaysKeepUnmanagedPaks,
            Dependencies = options.Dependencies with {
                AutomaticallyEnablePakDependencies = settings.AutomaticallyDownloadPakDependencies,
                AutomaticallyDownloadPakDependencies = settings.AutomaticallyDownloadPakDependencies,
                AllowUnmanagedPakDependencies = !settings.AutomaticallyDownloadPakDependencies
            }
        };

    public static async Task<LaunchOptions> FromSavedAsync(IModManager mods, DllManager plugins, IUnmanagedPakSettings settings,
        IUserDialogueSpawner dialogue, LaunchOptions options) {
        if (options.CheckForDependencyUpdates) {
            try { await plugins.RefreshAsync(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) {
                Logger.Warn("DLL refresh unavailable; retaining cached approvals.", ex);
            }
            foreach (var (current, latest) in plugins.GetUpdateCandidates(options.ServerLaunchOptions.IsSome, options.AllowUnstablePluginReleases)) {
                var update = new DependencyUpdate(latest.EffectiveFileName, current.Version, latest.Version,
                    latest.GithubReleaseUrl, latest.Info?.Description ?? "Native plugin");
                if (dialogue.DisplayUpdateMessage("Update plugin", $"Would you like to update {latest.Info?.Name ?? latest.Id}?",
                    "yes", "no", null, update) == UserDialogueChoice.Yes)
                    plugins.SetEnabled(latest, true);
            }
        }
        return WithPakSettings(options, settings) with {
            EnabledReleases = mods.EnabledModReleaseCoordinates.ToArray(),
            EnabledDlls = plugins.GetEnabledReleases(options.ServerLaunchOptions.IsSome)
                .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray(),
            RequireCommonMods = settings.AutomaticallyDownloadPakDependencies
        };
    }
}