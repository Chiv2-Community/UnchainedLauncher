using CommandLine;
using System.Text.RegularExpressions;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.JsonModels;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;
using static LanguageExt.Prelude;

namespace UnchainedLauncher.CLI.Commands;

internal abstract class RegistryVerb {
    [Option("add-registry", HelpText = "Additional github:owner/repo, local:directory, or config:file registry.")] public IEnumerable<string> Registries { get; set; } = [];
}

internal abstract class LaunchVerb : RegistryVerb {
    [Option("force-colored-stdout", HelpText = "Request ANSI plugin logs even when stdout is redirected.")] public bool ForceColoredStdout { get; set; }
    [Option("unsafe-very-dangerous-load-all-dlls", Hidden = true)] public bool UnsafeLoadAllDlls { get; set; }
    [Option("chivalry2-path", Required = true, HelpText = "Game installation directory.")] public string GamePath { get; set; } = "";
    [Option("platform", Required = true, HelpText = "Steam or EGS (EpicGamesStore).")] public string Platform { get; set; } = "";
    [Option("saved-dir-suffix", HelpText = "Saved profile suffix.")] public string? SavedDirSuffix { get; set; }
    [Option("server-browser-backend", HelpText = "HTTP(S) server-browser backend URL.")] public string? Backend { get; set; }
    [Option("no-plugin-update", HelpText = "Disable DLL downloads.")] public bool NoPluginUpdate { get; set; }
    [Option("allow-unstable-plugin", HelpText = "Allow prerelease plugin updates.")] public bool AllowUnstablePlugin { get; set; }
    [Option("proton-path", HelpText = "Linux: Proton executable or installation directory.")] public string? ProtonPath { get; set; }
    [Option("compat-data-path", HelpText = "Linux: Proton compat-data directory containing pfx.")] public string? CompatDataPath { get; set; }
    [Option("steam-path", HelpText = "Linux: Steam client directory.")] public string? SteamPath { get; set; }
    [Option("proton-helper", HelpText = "Linux: Windows launch helper executable.")] public string? HelperPath { get; set; }
    [Option("mod", HelpText = "Install organization/id:version (exact release tag).")] public IEnumerable<string> Mods { get; set; } = [];
    [Option("dll", HelpText = "Select a registry DLL: organization/id:version.")] public IEnumerable<string> Dlls { get; set; } = [];
    [Value(0, Hidden = true)] public IEnumerable<string> Unexpected { get; set; } = [];

    public CliLaunchOptions Build(string[] launcherArgs, string[] gameArgs) {
        if (Unexpected.Any()) throw new ArgumentException("Pass game arguments after --.");
        if (UnsafeLoadAllDlls) {
            var index = System.Array.IndexOf(launcherArgs, UnsafeDllLoading.FlagName);
            // A valueless optional argument could otherwise be mistaken for permission.
            if (index < 1 || (launcherArgs[index - 1].StartsWith('-') && !launcherArgs[index - 1].Contains('=')))
                throw new ArgumentException("Supply DLL loading permission as a standalone flag immediately after the launch verb.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(GamePath);
        var directory = Directory.GetCurrentDirectory();
        string? Absolute(string? path) => path == null ? null : Path.GetFullPath(path, directory);
        var platform = Platform.ToLowerInvariant() switch {
            "steam" => InstallationType.Steam,
            "egs" or "epicgamesstore" => InstallationType.EpicGamesStore,
            _ => throw new ArgumentException("Platform must be Steam or EGS (EpicGamesStore).")
        };
        var backend = Backend ?? "https://servers.polehammer.net";
        if (!Uri.TryCreate(backend, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("server-browser-backend must be an HTTP(S) URL.");
        var mods = Mods.Select(ParseCoordinates).Distinct().ToArray();
        if (mods.GroupBy(m => (m.Org, m.ModuleName)).Any(g => g.Count() > 1))
            throw new ArgumentException("Only one version of each mod may be selected.");
        var server = this as ServerVerb;
        if (UseColoredStdout(ForceColoredStdout, Console.IsOutputRedirected, Environment.GetEnvironmentVariable("NO_COLOR"))
            && !gameArgs.Any(arg => arg is "--force-colored-stdout" or "-force-colored-stdout"))
            gameArgs = ["--force-colored-stdout", .. gameArgs];
        var suffix = SavedDirSuffix ?? (server == null ? ProfileAssetPaths.SharedSuffix : "UnchainedCLI");
        // Server argument rendering waits for the profile's native or Wine logging path.
        var clientArgs = new List<string> { "TBL" };
        if (!gameArgs.Any(arg => arg is "--attach-stdio" or "-attach-stdio")) clientArgs.Add("--attach-stdio");
        if (!gameArgs.Any(arg => arg is "--no-spawn-console" or "-no-spawn-console")) clientArgs.Add("--no-spawn-console");
        var args = server == null ? string.Join(" ", clientArgs.Concat(gameArgs.Select(ArgumentEscaper.Escape))) : "";
        var core = new LaunchOptions(mods, Some(backend), args, CheckForDependencyUpdates: !NoPluginUpdate,
            AllowUnstablePlugin, Some(suffix), Optional(server?.BuildServerOptions())) {
            EnabledDlls = Dlls.Select(ParseCoordinates).ToArray()
        };
        var host = new SharedLaunchOptions(Path.GetFullPath(GamePath, directory), platform,
            new ProtonConfiguration(Absolute(ProtonPath), Absolute(CompatDataPath), Absolute(SteamPath), Absolute(HelperPath)),
            new RegistryOptions(Registries, directory), UnsafeLoadAllDlls, core, gameArgs);
        return server == null ? new ClientOptions(host) : new ServerOptions(host);
    }

    internal static bool UseColoredStdout(bool force, bool redirected, string? noColor) =>
        force || (!redirected && noColor == null);

    private static ReleaseCoordinates ParseCoordinates(string value) {
        var match = Regex.Match(value, @"\A([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+):([^\s:/\\]+)\z");
        if (!match.Success) throw new ArgumentException("Invalid coordinate; expected organization/id:version (exact release tag).");
        return new ReleaseCoordinates(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
    }
}