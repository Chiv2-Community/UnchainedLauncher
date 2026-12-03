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
    RegistryOptions registries, bool unsafeLoadAllDlls, LaunchOptions core, string[] gameArguments) {
    public string Chivalry2Path { get; } = chivalry2Path;
    public InstallationType Platform { get; } = platform;
    public ProtonConfiguration ProtonConfiguration { get; } = proton;
    public RegistryOptions RegistryOptions { get; } = registries;
    public bool UnsafeLoadAllDlls { get; } = unsafeLoadAllDlls;
    public LaunchOptions Core { get; } = core;
    public IReadOnlyList<string> GameArguments { get; } = gameArguments;
    public string SavedDirSuffix => Core.SavedDirSuffix.IfNone("");
    internal ProfileAssetPaths Assets { get; set; } = new(core.SavedDirSuffix.IfNone(""));
    internal ProtonRuntime? Proton { get; set; }
}

internal abstract class CliLaunchOptions(SharedLaunchOptions shared) : LauncherCommand {
    public SharedLaunchOptions Shared { get; } = shared;
    public IReadOnlyList<string> GameArguments => Shared.GameArguments;
    public ProfileAssetPaths InstancePaths => Shared.Assets;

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
    internal string? PluginLoggingPath { get; set; }

    public override LaunchOptions ToLaunchOptions() {
        var prefix = new List<string> { "TBL", "-server" };
        if (!GameArguments.Any(arg => arg is "--attach-stdio" or "-attach-stdio")) prefix.Add("--attach-stdio");
        if (!PluginLogging.HasOverride(GameArguments)) {
            prefix.Add("--log4rs-yaml");
            prefix.Add(ArgumentEscaper.Escape(PluginLoggingPath ?? InstancePaths.Logging));
        }
        if (noSpawnConsole && !GameArguments.Any(arg => arg is "--no-spawn-console" or "-no-spawn-console")) prefix.Add("--no-spawn-console");
        prefix.Add("-ini:Game:[/Script/TBL.TBLTitleScreen]:bSavedHasAgreedToTOS=True");
        prefix.Add("-ini:Game:[/Script/TBL.TBLGameInstance]:FirstLoadCompleted=True");
        return Shared.Core with {
            LaunchArgs = string.Join(" ", prefix.Concat(GameArguments.Select(ArgumentEscaper.Escape))),
            IniPreparations = [IniPreparation.ServerDefaults(
                Path.Combine(Path.GetDirectoryName(InstancePaths.Root)!, "Config", "WindowsNoEditor"))]
        };
    }
}