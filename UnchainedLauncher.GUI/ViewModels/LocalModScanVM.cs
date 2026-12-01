using CommunityToolkit.Mvvm.ComponentModel;
using log4net;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnchainedLauncher.Core.Extensions;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.UnrealModScanner.Config.Games;
using UnchainedLauncher.UnrealModScanner.GUI.ViewModels;

namespace UnchainedLauncher.GUI.ViewModels;

public partial class LocalModScanVM : ObservableObject {
    private static readonly ILog Logger = LogManager.GetLogger(nameof(LocalModScanVM));
    private readonly IModManager manager;
    private Task refresh = Task.CompletedTask;
    private bool refreshRequested;

    public ModScanTabVM Scanner { get; }
    public string PakDirectory => manager.PakDir.DirPath;
    public bool CanScan => HasUnscannedPaks && !Scanner.IsScanning;

    [ObservableProperty]
    private bool hasUnmanagedPaks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScan))]
    private bool hasUnscannedPaks;

    [ObservableProperty]
    private int localModActorCount;

    public LocalModScanVM(IModManager manager, ModScanTabVM scanner) {
        this.manager = manager;
        Scanner = scanner;
        scanner.RegisteredPakHashes = () => new PakReleaseLookup(manager.Mods.SelectMany(mod => mod.Releases)).Hashes;
        scanner.PropertyChanged += (_, args) => {
            if (args.PropertyName != nameof(scanner.IsScanning)) return;
            OnPropertyChanged(nameof(CanScan));
            if (!scanner.IsScanning) _ = RefreshAsync();
        };
    }

    public async Task ScanAsync() {
        if (!CanScan) return;
        try { await Scanner.ScanAsync(PakDirectory); }
        finally { await RefreshAsync(); }
    }

    // Calls originate on the UI context; coalesce filesystem and scan-completion updates.
    public Task RefreshAsync() {
        refreshRequested = true;
        if (refresh.IsCompleted) refresh = RefreshCoreAsync();
        return refresh;
    }

    private async Task RefreshCoreAsync() {
        do {
            refreshRequested = false;
            try {
                var options = Scanner.LoadedConfig ?? GameScanOptions.Chivalry2;
                var registered = manager.Mods.SelectMany(mod => mod.Releases).ToArray();
                var snapshot = await PakInventory.ReadAsync(manager.PakDir, registered, options, hashFiles: registered.Length != 0);
                var local = snapshot.Files.Where(file => file.Unmanaged).ToArray();
                HasUnmanagedPaks = local.Length > 0;
                HasUnscannedPaks = local.Any(file => file.NeedsScan);
                LocalModActorCount = local.Where(file => file.Assets != null)
                    .Sum(file => file.Assets!.RelevantBlueprints()
                        .DistinctBy(actor => actor.Path.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase).Count());
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                Logger.Warn("Could not refresh local mod scan status.", error);
                // Keep the action available rather than treating an unreadable pak as scanned.
                HasUnscannedPaks = HasUnmanagedPaks;
            }
        } while (refreshRequested);
    }
}
