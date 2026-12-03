using CommunityToolkit.Mvvm.ComponentModel;
using log4net;
using System.IO;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.UnrealModScanner.Config;
using UnchainedLauncher.UnrealModScanner.Config.Games;
using UnchainedLauncher.UnrealModScanner.Export;
using UnchainedLauncher.UnrealModScanner.PakScanning.Config;
using UnchainedLauncher.UnrealModScanner.Services;
using UnchainedLauncher.UnrealModScanner.ViewModels;

namespace UnchainedLauncher.UnrealModScanner.GUI.ViewModels;

public partial class ModScanTabVM : ObservableObject {
    private static readonly ILog Logger = LogManager.GetLogger(typeof(ModScanTabVM));
    [ObservableProperty]
    private PakScanResultVM _resultsVisual = new();
    public ModScanResult? LastScanResult { get; private set; }
    public ScanOptions? LoadedConfig { get; set; }
    public string? DefaultPakDirectory { get; set; }
    public Func<IReadOnlyCollection<string>>? RegisteredPakHashes { get; set; }

    [ObservableProperty]
    private double _scanProgress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotScanning))]
    private bool _isScanning;
    public bool IsNotScanning => !IsScanning;
    private Task scanTask = Task.CompletedTask;
    private string? scanDirectory;

    public Task ScanAsync(string pakDir) => StartScan(pakDir, cachedOnly: false);

    public Task LoadCachedAsync() {
        var directory = DefaultPakDirectory;
        return directory != null && Directory.Exists(directory) ? StartScan(directory, cachedOnly: true) : Task.CompletedTask;
    }

    public async Task RefreshCachedAsync() {
        await WaitForScanAsync();
        var directory = scanDirectory ?? DefaultPakDirectory;
        if (directory == null) return;
        if (Directory.Exists(directory)) await StartScan(directory, cachedOnly: true);
        else PublishResult(new ModScanResult(), directory);
    }

    private void PublishResult(ModScanResult result, string directory) {
        var visual = new PakScanResultVM(result);
        scanDirectory = Path.GetFullPath(directory);
        LastScanResult = result;
        ResultsVisual = visual;
    }

    public async Task WaitForScanAsync() {
        // Observers wait for completion, not success; the initiating caller reports failures.
        try { await scanTask; }
        catch (Exception) { }
    }

    private Task StartScan(string pakDir, bool cachedOnly) => IsScanning ? scanTask : scanTask = ScanCoreAsync(pakDir, cachedOnly);

    private async Task ScanCoreAsync(string pakDir, bool cachedOnly) {
        IsScanning = true;
        ScanProgress = 0;
        try {
            var progress = new Progress<double>(percent => ScanProgress = percent);
            var hashes = RegisteredPakHashes?.Invoke();
            var result = await PakScanCache.ScanAsync(pakDir, LoadedConfig ?? GameScanOptions.Chivalry2, progress, cachedOnly, hashes);
            PublishResult(result, pakDir);
        }
        catch (Exception error) {
            Logger.Error($"Pak scan failed for '{pakDir}' (cachedOnly: {cachedOnly}). Previous results were retained.", error);
            throw;
        }
        finally { IsScanning = false; }
    }

    public void ExportJson(string path, bool createManifest) {
        if (LastScanResult == null) return;
        if (createManifest) ModScanJsonExporter.ExportToFile(ModManifestConverter.ProcessModScan(LastScanResult), path);
        else ModScanJsonExporter.ExportToFile(LastScanResult, path);
    }
}