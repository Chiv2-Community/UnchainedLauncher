using CommandLine;
using System.Text.RegularExpressions;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;
using static LanguageExt.Prelude;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.JsonModels;
using UnchainedLauncher.Core.Services.Processes;

namespace UnchainedLauncher.CLI.Commands;

internal abstract class RegistryVerb {
    [Option("add-registry", HelpText = "Additional github:owner/repo, local:directory, or config:file registry.")] public IEnumerable<string> Registries { get; set; } = [];
}

internal abstract class LaunchVerb : RegistryVerb {
    [Option(YamlLaunchSelector.Option, HelpText = "Launch YAML overrides launch options.")] public string? ConfigPath { get; set; }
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
        var server = this as ServerVerb;
        return CliLaunchOptions.Create(Directory.GetCurrentDirectory(), GamePath, InstallationTypeYamlConverter.Parse(Platform), SavedDirSuffix,
            Backend, !NoPluginUpdate, AllowUnstablePlugin, new(ProtonPath, CompatDataPath, SteamPath, HelperPath), Registries, Mods, Dlls,
            gameArgs, UnsafeLoadAllDlls, server?.BuildServerOptions(), server?.NoSpawnConsole ?? false);
    }
}