using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching.Proton;
using UnchainedLauncher.CLI.Terminal;
using UnchainedLauncher.Core.JsonModels;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.CLI.Launching;

internal static class CliLauncher {
    public static async Task<LaunchedGame> LaunchAsync(CliLaunchOptions request, CancellationToken cancellationToken) {
        var options = request.Shared;
        var executable = Path.Combine(options.Chivalry2Path, FilePaths.GameBinPath);
        var basePakPath = Path.Combine(options.Chivalry2Path, FilePaths.PakDir);
        if (!File.Exists(executable)) throw new FileNotFoundException("Chivalry 2 shipping executable was not found. Check --chivalry2-path.", executable);
        if (!Directory.Exists(basePakPath)) throw new DirectoryNotFoundException($"Chivalry 2 Paks directory was not found: {basePakPath}");
        await PluginLogging.PrepareAsync(request, cancellationToken);

        var registry = options.RegistryOptions.CreateRegistry();

        return await InInstallationDirectoryAsync(request, async () => {
            // Ownership/cache come from this profile; selection comes only from the request.
            var manager = CreateModManager(request, registry, cancellationToken);
            Console.Error.WriteLine("Loading mod registries...");
            var fetched = await manager.UpdateModsList();
            cancellationToken.ThrowIfCancellationRequested();
            if (fetched.HasErrors) {
                foreach (var error in fetched.Errors) Console.Error.WriteLine(error.Message);
                throw new InvalidOperationException("Registry loading failed; refusing to launch with incomplete metadata.");
            }

            var launch = request.ToLaunchOptions();
            var dialogue = new ConsoleDialogue(cancellationToken);
            if (request is ClientOptions && !await Chivalry2ModsInstaller.RecoverInstallationAsync(options.Chivalry2Path,
                manager.Mods.SelectMany(mod => mod.Releases), new ConsoleDialogue(cancellationToken, basePakPath),
                path => options.Proton is { } proton && (path is [_, ':', '\\' or '/', ..] || path.StartsWith(@"\\"))
                    ? proton.InventoryPathAsync(path, cancellationToken)
                    : Task.FromResult(path.Replace('\\', Path.DirectorySeparatorChar)), cancellationToken))
                throw new InvalidOperationException("Installation pak preparation was cancelled.");
            var inputs = await LaunchInputs.FromRequestAsync(manager, launch, request.InstancePaths.Plugins,
                cancellationToken, cacheDirectory: request.InstancePaths.DllCache);
            var unmanagedDlls = new UnmanagedDllConsent(request.InstancePaths.Plugins,
                options.UnsafeLoadAllDlls, dialogue, inputs.Dlls);
            var result = await new Chivalry2ModsInstaller(manager, dialogue, inputs.Dlls, unmanagedDlls)
                .PrepareAsync(inputs.Options, cancellationToken)
                ?? throw new InvalidOperationException("Launch preparation was cancelled.");
            if (options.Platform == InstallationType.Steam) {
                var appIdPath = Path.Combine(options.Chivalry2Path, FilePaths.SteamAppIdPath);
                AtomicFile.TryCreateAllText(appIdPath, "1824220");
            }
            var prepared = await new Chivalry2IniPreparer(dialogue)
                .PrepareAsync(result.Options, cancellationToken);
            var injector = new DllInjector(result.Dlls!, unmanagedDlls);
            cancellationToken.ThrowIfCancellationRequested();
            if (options.Proton != null) {
                return await ProtonGameLauncher.LaunchAsync(request, prepared,
                    injector.GetProtonDlls(prepared.ServerLaunchOptions.IsSome), cancellationToken);
            }
            return await NativeGameLauncher.LaunchAsync(executable, options.Chivalry2Path,
                prepared, Chivalry2LaunchPreparer.Create<LaunchOptions>(options => options), injector,
                forwardConsole: true);
        });
    }

    internal static ModManager CreateModManager(CliLaunchOptions request, AggregateModRegistry registry, CancellationToken cancellationToken = default) {
        return LegacyOwnershipMigration.LoadProfile(request.InstancePaths.PakInventory, registry,
            request.InstancePaths.CreatePakDir(request.Shared.Chivalry2Path, cancellationToken: cancellationToken),
            request.Shared.Core.EnabledReleases).Manager;
    }

    // Several existing Core preparers use installation-relative paths.
    // This standalone CLI sets CWD only for preparation, then restores it.
    internal static async Task<T> InInstallationDirectoryAsync<T>(CliLaunchOptions options, Func<Task<T>> action) {
        var previousDirectory = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(options.Shared.Chivalry2Path);
        try {
            return await action();
        }
        finally {
            Directory.SetCurrentDirectory(previousDirectory);
        }
    }

}