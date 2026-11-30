using System.Diagnostics;
using System.Text.Json;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class SuspendedLaunchTests : IDisposable {
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "suspended-launch-" + Guid.NewGuid().ToString("N"));
    private static string Probe => Path.Combine(AppContext.BaseDirectory, "argument-probe", "ArgumentProbe.exe");

    public SuspendedLaunchTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("success")]
    [InlineData("false")]
    [InlineData("throw")]
    public async Task NativeMainThreadRunsOnlyAfterSuccessfulInitialization(string outcome) {
        if (!OperatingSystem.IsWindows()) return;
        var output = Path.Combine(_directory, "arguments.json");
        Process? observed = null;
        try {
            IProcessLauncher launcher = new ProcessLauncher(Probe);
            var calls = 0;
            var result = launcher.Launch(_directory, ArgumentEscaper.Escape(output) + " \"space value\"", process => {
                calls++;
                observed = Process.GetProcessById(process.Id);
                Thread.Sleep(250);
                Assert.False(File.Exists(output));
                if (outcome == "throw") throw new InvalidOperationException("test injection failure");
                return outcome == "success";
            });
            Assert.Equal(1, calls);
            Assert.NotNull(observed);
            if (outcome == "success") {
                using var process = result.Match(Left: error => throw error, Right: process => process);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.Equal(new[] { "space value" }, JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(output)));
            }
            else {
                Assert.True(result.IsLeft);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await observed!.WaitForExitAsync(timeout.Token);
                Assert.False(File.Exists(output));
            }
        }
        finally {
            if (observed is not null) {
                if (!observed.HasExited) observed.Kill(entireProcessTree: true);
                observed.Dispose();
            }
        }
    }

    [Fact]
    public void FailedCreationDoesNotInitialize() {
        IProcessLauncher launcher = new ProcessLauncher(Path.Combine(_directory, "missing.exe"));
        var called = false;
        var result = launcher.Launch(_directory, "", _ => { called = true; return true; });
        Assert.True(result.IsLeft);
        Assert.False(called);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("invalid-image")]
    public async Task PreparedDllFailuresNeverResumeTheNativeMainThread(string failure) {
        if (!OperatingSystem.IsWindows()) return;
        var release = Release("Chiv2-Community/UnchainedPlugin");
        var package = Path.Combine(_directory, "dll_db", "packages", release.Organization);
        Directory.CreateDirectory(package);
        File.WriteAllText(Path.Combine(package, release.Name + ".json"), SerializePackage(release));
        var registry = new AggregateModRegistry(new LocalModRegistry(_directory));
        var assets = new ProfileAssetPaths("BeforeResume", _directory);
        var mods = new ModManager(registry, assets.CreatePakDir(_directory), []);
        using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
        var options = TestLaunch.Server with { ServerLaunchOptions = default };
        var prepared = (await DllLaunchPreparer.ForTargets(registry, mods, assets.Plugins,
            client: http, cacheDirectory: assets.DllCache).PrepareLaunch(options)).IfNone(options);
        var manager = Assert.IsType<UnchainedLauncher.Core.Services.Dlls.DllManager>(prepared.PreparedDlls);
        var injector = new DllInjector(manager);
        var dll = Assert.Single(injector.GetProtonDlls()).Path;
        if (failure == "missing") File.Delete(dll);
        if (failure == "corrupt") File.WriteAllBytes(dll, [3, 2, 1]);
        var output = Path.Combine(_directory, "never-resumed.json");
        Directory.CreateDirectory(Path.Combine(_directory, FilePaths.BinDir));
        var launcher = new UnchainedChivalry2Launcher(
            Chivalry2LaunchPreparer.Create<LaunchOptions>(launch => launch),
            new ProcessLauncher(Probe), _directory, injector);
        var result = await launcher.TryLaunch(prepared with { LaunchArgs = ArgumentEscaper.Escape(output) });
        Assert.True(result.IsLeft);
        Assert.False(File.Exists(output));
        // Failed injection closed every validated file handle.
        if (File.Exists(dll)) {
            using var released = File.Open(dll, FileMode.Open, FileAccess.Write, FileShare.None);
        }
    }

}