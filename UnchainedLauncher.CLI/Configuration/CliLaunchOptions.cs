using System.Text.RegularExpressions;
using UnchainedLauncher.Core.Services.Mods.Registry;
using static LanguageExt.Prelude;
using UnchainedLauncher.CLI.Commands;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.CLI.Launching.Proton;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.INIModels;
using UnchainedLauncher.Core.JsonModels;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.CLI.Configuration;

internal sealed class SharedLaunchOptions(string chivalry2Path, InstallationType platform, ProtonConfiguration proton,
    RegistryOptions registries, bool unsafeLoadAllDlls, LaunchOptions core, string[] gameArguments, ProfileAssetPaths assets) {
    public string Chivalry2Path { get; } = chivalry2Path;
    public InstallationType Platform { get; } = platform;
    public ProtonConfiguration ProtonConfiguration { get; } = proton;
    public RegistryOptions RegistryOptions { get; } = registries;
    public bool UnsafeLoadAllDlls { get; } = unsafeLoadAllDlls;
    public LaunchOptions Core { get; } = core;
    public IReadOnlyList<string> GameArguments { get; } = gameArguments;
    public string SavedDirSuffix => Core.SavedDirSuffix.IfNone("");
    internal ProfileAssetPaths Assets { get; set; } = assets;
    internal ProtonRuntime? Proton { get; set; }
}

internal abstract class CliLaunchOptions(SharedLaunchOptions shared) : LauncherCommand {
    public SharedLaunchOptions Shared { get; } = shared;
    public IReadOnlyList<string> GameArguments => Shared.GameArguments;
    public ProfileAssetPaths InstancePaths => Shared.Assets;

    internal static CliLaunchOptions Create(string directory, string gamePath, InstallationType platform, string? savedSuffix,
        string? backendUrl, bool updatePlugin, bool allowUnstablePlugin, ProtonConfiguration? proton, IEnumerable<string> registrySpecs,
        IEnumerable<string> modSpecs, IEnumerable<string> dllSpecs, string[] gameArgs, bool permission, ServerLaunchOptions? server, bool noSpawnConsole) {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamePath);
        string? Absolute(string? path) => path == null ? null : Path.GetFullPath(path, directory);
        var backend = backendUrl ?? "https://servers.polehammer.net";
        if (!Uri.TryCreate(backend, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("server-browser-backend must be an HTTP(S) URL.");
        var suffix = savedSuffix ?? (server == null ? ProfileAssetPaths.SharedSuffix : "UnchainedCLI");
        var assets = new ProfileAssetPaths(suffix);
        var mods = modSpecs.Select(ParseCoordinates).Distinct().ToArray();
        if (mods.GroupBy(m => (m.Org, m.ModuleName)).Any(g => g.Count() > 1))
            throw new ArgumentException("Only one version of each mod may be selected.");
        var args = server == null ? string.Join(" ", new[] { "TBL" }.Concat(gameArgs.Select(ArgumentEscaper.Escape))) : "";
        var core = new LaunchOptions(mods, Some(backend), args, CheckForDependencyUpdates: updatePlugin,
            allowUnstablePlugin, Some(suffix), Optional(server)) {
            EnabledDlls = dllSpecs.Select(ParseCoordinates).ToArray()
        };
        var host = new SharedLaunchOptions(Path.GetFullPath(gamePath, directory), platform,
            new ProtonConfiguration(Absolute(proton?.Path), Absolute(proton?.CompatDataPath), Absolute(proton?.SteamPath), Absolute(proton?.HelperPath)),
            new RegistryOptions(registrySpecs, directory), permission, core, gameArgs, assets);
        return server == null ? new ClientOptions(host) : new ServerOptions(host, noSpawnConsole);
    }

    internal static ReleaseCoordinates ParseCoordinates(string value) {
        if (value is null) throw new ArgumentException("Package coordinates must be strings.");
        var match = Regex.Match(value, @"\A([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+):([^\s:/\\]+)\z");
        if (!match.Success) throw new ArgumentException("Invalid coordinate; expected organization/id:version (exact release tag).");
        return new ReleaseCoordinates(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
    }

    internal override async Task<int> RunAsync(CancellationTokenSource stop) {
        await Program.PrepareAsync(this, stop.Token);
        using var lease = InstancePaths.AcquireLease();
        using var process = await CliLauncher.LaunchAsync(this, stop.Token);
        return await Program.SuperviseAsync(this, process, stop);
    }

    public virtual LaunchOptions ToLaunchOptions() => Shared.Core;
}

internal sealed class ClientOptions(SharedLaunchOptions shared) : CliLaunchOptions(shared);

internal sealed class ServerOptions(SharedLaunchOptions shared, bool noSpawnConsole) : CliLaunchOptions(shared) {
    internal IniOverrides Ini { get; set; } = new();
    internal MapRotation? Rotation { get; set; }
    internal bool RestoreSavedIndex { get; set; }
    internal string? MapProfilePath { get; set; }
    internal string? PluginLoggingPath { get; set; }
    internal IReadOnlyList<IniPreparationOptions> MapIniPreparations { get; set; } = [];

    public override LaunchOptions ToLaunchOptions() {
        var prefix = new List<string> { "TBL", "-server" };
        if (MapProfilePath is { } mapProfilePath) {
            prefix.Add("--unchained-profile-location");
            prefix.Add(ArgumentEscaper.Escape(mapProfilePath));
        }
        if (!GameArguments.Any(arg => arg is "--attach-stdio" or "-attach-stdio")) prefix.Add("--attach-stdio");
        if (!PluginLogging.HasOverride(GameArguments)) {
            prefix.Add("--log4rs-yaml");
            prefix.Add(ArgumentEscaper.Escape(PluginLoggingPath ?? InstancePaths.Logging));
        }
        if (noSpawnConsole && !GameArguments.Any(arg => arg is "--no-spawn-console" or "-no-spawn-console")) prefix.Add("--no-spawn-console");
        if (!Ini.Contains("Game", "/Script/TBL.TBLTitleScreen", "bSavedHasAgreedToTOS"))
            prefix.Add("-ini:Game:[/Script/TBL.TBLTitleScreen]:bSavedHasAgreedToTOS=True");
        if (!Ini.Contains("Game", "/Script/TBL.TBLGameInstance", "FirstLoadCompleted"))
            prefix.Add("-ini:Game:[/Script/TBL.TBLGameInstance]:FirstLoadCompleted=True");
        prefix.AddRange(Ini.RawArguments);
        var core = Shared.Core;
        var server = core.ServerLaunchOptions.Single();
        if (Rotation is { } rotation && rotation.Maps[rotation.StartIndex] != server.Map)
            server = server with { Map = rotation.Maps[rotation.StartIndex] };
        return core with {
            LaunchArgs = string.Join(" ", prefix.Concat(GameArguments.Select(ArgumentEscaper.Escape))),
            ServerLaunchOptions = server,
            IniPreparations = [Ini.ToServerPreparation(
                Path.Combine(Path.GetDirectoryName(InstancePaths.Root)!, "Config", "WindowsNoEditor"), Rotation,
                Path.Combine(InstancePaths.Root, "ini-cache"), RestoreSavedIndex), .. MapIniPreparations]
        };
    }
}
