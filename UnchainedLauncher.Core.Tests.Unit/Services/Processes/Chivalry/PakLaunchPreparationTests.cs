using LanguageExt;
using LanguageExt.Common;
using Moq;
using System.Diagnostics;
using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using ManagedPakDirectory = UnchainedLauncher.Core.Services.Mods.PakDir;

namespace UnchainedLauncher.Core.Tests.Unit.Services.Processes.Chivalry;

[Collection("Pak installation files")]
public sealed class PakLaunchPreparationTests : IDisposable {
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pak-launch-" + Guid.NewGuid().ToString("N"));
    private readonly ReleaseCoordinates _coords = new("Chiv2-Community", "Unchained-Mods", "v0.1.0");
    private const string Preferred = "Unchained-Mods_0_P.pak";
    private const string Installed = "Unchained-Mods (1)_0_P.pak";
    private sealed class ImmediateContext : SynchronizationContext {
        public override void Post(SendOrPostCallback callback, object? state) {
            var previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            finally { SetSynchronizationContext(previous); }
        }
    }

    public PakLaunchPreparationTests() {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "pakchunk0-WindowsNoEditor.sig"), "signature");
        Directory.CreateDirectory(UnchainedLauncher.Core.Utilities.FilePaths.PakDir);
        File.WriteAllText(Path.Combine(UnchainedLauncher.Core.Utilities.FilePaths.PakDir, "pakchunk0-WindowsNoEditor.sig"), "signature");
    }

    private ModManager Manager(ManagedPakDirectory pakDir, string installedName = Installed) {
        var info = new ModInfo("https://github.com/Chiv2-Community/Unchained-Mods", "Unchained-Mods", "test", null, null, [], [], []);
        var hash = Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(Path.Combine(_dir, installedName)))).ToLowerInvariant();
        var release = new Release(_coords.Version, hash, "https://example.test/mod.pak", DateTime.UtcNow,
            info, new AssetCollections([], [], [], [], []), null);
        return new ModManager(Mock.Of<IModRegistry>(), pakDir, [_coords], [new Mod(info, [release])]);
    }

    private static LaunchOptions Options() => new([], Option<string>.None, "", false, false,
        Option<string>.None, Option<ServerLaunchOptions>.None);

    private sealed class Capture : IProcessLauncher {
        public string Executable => "test.exe";
        public int Calls { get; private set; }
        public Action? VerifyPrepared { get; set; }
        public Either<LaunchFailed, Process> Launch(string workingDirectory, string args) {
            Calls++;
            VerifyPrepared?.Invoke();
            return Prelude.Left(new LaunchFailed(Executable, args, Error.New("test boundary")));
        }
    }

    [Fact]
    public async Task OccupiedUnmanagedNameStaysUntouchedAcrossRepeatedPreparations() {
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        File.WriteAllText(Path.Combine(_dir, Preferred), "unmanaged bytes");
        File.WriteAllText(Path.Combine(_dir, Installed), "registered bytes");
        File.WriteAllText(Path.ChangeExtension(Path.Combine(_dir, Preferred), ".sig"), "user signature");
        var pakDir = new ManagedPakDirectory(_dir, [new ManagedPak(_coords, Installed, 0)]);
        var dialogue = new Mock<IUserDialogueSpawner>();
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<UnchainedLauncher.Core.Utilities.MemoryProgress>())).Returns(() => { });
        IChivalry2LaunchPreparer<LaunchOptions> installer = new Chivalry2ModsInstaller(Manager(pakDir), dialogue.Object);
        var preparer = installer.Sub(SigPreparer.Create(pakDir, dialogue.Object));
        var capture = new Capture { VerifyPrepared = () => Assert.True(File.Exists(Path.ChangeExtension(Path.Combine(_dir, Installed), ".sig"))) };
        var launcher = new UnchainedChivalry2Launcher(preparer, capture, _dir, new NullInjector());
        await launcher.Launch(Options());
        await launcher.Launch(Options());
        Assert.Equal(2, capture.Calls);
        Assert.Equal("unmanaged bytes", File.ReadAllText(Path.Combine(_dir, Preferred)));
        Assert.Equal("user signature", File.ReadAllText(Path.ChangeExtension(Path.Combine(_dir, Preferred), ".sig")));
        Assert.Equal("registered bytes", File.ReadAllText(Path.Combine(_dir, Installed)));
        dialogue.Verify(d => d.DisplayMessage(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPakMoveCancelsLaunchAndClosesProgress(bool vanilla) {
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        File.WriteAllText(Path.Combine(_dir, Installed), "registered bytes");
        Directory.CreateDirectory(Path.Combine(_dir, Preferred)); // Deterministic destination failure.
        var pakDir = new ManagedPakDirectory(_dir, [new ManagedPak(_coords, Installed, 0)]);
        var closed = false;
        var dialogue = new Mock<IUserDialogueSpawner>();
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<UnchainedLauncher.Core.Utilities.MemoryProgress>())).Returns(() => closed = true);
        IChivalry2LaunchPreparer<LaunchOptions> preparer = new Chivalry2ModsInstaller(Manager(pakDir), dialogue.Object);
        var capture = new Capture();
        IChivalry2Launcher launcher = vanilla
            ? new Chivalry2Launcher(preparer, capture, _dir)
            : new UnchainedChivalry2Launcher(preparer, capture, _dir, new NullInjector());
        Assert.True((await launcher.Launch(Options())).IsLeft);
        Assert.Equal(0, capture.Calls);
        Assert.True(closed);
        dialogue.Verify(d => d.DisplayMessage(It.Is<string>(text => text.Contains("Launch cancelled"))), Times.Once);
        dialogue.Verify(d => d.DisplayYesNoMessage(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Equal("registered bytes", File.ReadAllText(Path.Combine(_dir, Installed)));
    }

    [Fact]
    public async Task ObsoleteCollisionPrefixMoveFailureCancelsLaunchAndClosesProgress() {
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        const string stale = "qz__-__Unchained-Mods (1).pak";
        File.WriteAllText(Path.Combine(_dir, stale), "registered bytes");
        File.WriteAllText(Path.Combine(_dir, Preferred), "unmanaged bytes");
        Directory.CreateDirectory(Path.Combine(_dir, Installed));
        var pakDir = new ManagedPakDirectory(_dir, [new ManagedPak(_coords, stale, 0)]);
        var closed = false;
        var dialogue = new Mock<IUserDialogueSpawner>();
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<UnchainedLauncher.Core.Utilities.MemoryProgress>())).Returns(() => closed = true);
        var capture = new Capture();
        var launcher = new UnchainedChivalry2Launcher(new Chivalry2ModsInstaller(Manager(pakDir, stale), dialogue.Object), capture, _dir, new NullInjector());
        Assert.True((await launcher.Launch(Options())).IsLeft);
        Assert.Equal(0, capture.Calls);
        Assert.True(closed);
        Assert.Equal(stale, Assert.Single(pakDir.ManagedPaks).PakFileName);
        Assert.Equal("registered bytes", File.ReadAllText(Path.Combine(_dir, stale)));
        Assert.Equal("unmanaged bytes", File.ReadAllText(Path.Combine(_dir, Preferred)));
        dialogue.Verify(d => d.DisplayMessage(It.Is<string>(text => text.Contains("Launch cancelled"))), Times.Once);
        dialogue.Verify(d => d.DisplayYesNoMessage(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task FailedPakRemovalBlocksLaunchAndPreservesPak() {
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        File.WriteAllText(Path.Combine(_dir, Installed), "registered bytes");
        File.WriteAllText(Path.Combine(_dir, Preferred), "unmanaged bytes");
        var stale = new ReleaseCoordinates("org", "stale", "v1.0.0");
        File.WriteAllText(Path.Combine(_dir, "stale.pak"), "stale bytes");
        Directory.CreateDirectory(Path.Combine(_dir, "stale.sig"));
        var pakDir = new ManagedPakDirectory(_dir, [new ManagedPak(_coords, Installed, 0), new ManagedPak(stale, "stale.pak", 1)]);
        var dialogue = new Mock<IUserDialogueSpawner>();
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<UnchainedLauncher.Core.Utilities.MemoryProgress>())).Returns(() => { });
        var capture = new Capture();
        var launcher = new UnchainedChivalry2Launcher(new Chivalry2ModsInstaller(Manager(pakDir), dialogue.Object), capture, _dir, new NullInjector());
        Assert.True((await launcher.Launch(Options())).IsLeft);
        Assert.Equal(0, capture.Calls);
        Assert.Equal("stale bytes", File.ReadAllText(Path.Combine(_dir, "stale.pak")));
        dialogue.Verify(d => d.DisplayMessage(It.Is<string>(text => text.Contains("Launch cancelled"))), Times.Once);
    }

    [Fact]
    public async Task LaunchWaitsForEveryStageAndPassesPreparedOptions() {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<Option<LaunchOptions>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IChivalry2LaunchPreparer<LaunchOptions> first = Chivalry2LaunchPreparer.Create<LaunchOptions>(async _ => {
            started.SetResult();
            return await finish.Task;
        });
        var stages = 0;
        var prepared = Options() with { LaunchArgs = "-prepared" };
        var chain = first.AndThen(opts => { Assert.Same(prepared, opts); stages++; return Task.FromResult(Prelude.Some(opts)); });
        var capture = new Capture { VerifyPrepared = () => Assert.Equal(1, stages) };
        var launcher = new UnchainedChivalry2Launcher(chain, capture, _dir, new NullInjector());
        var launch = launcher.Launch(Options());
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(0, capture.Calls);
        Assert.Equal(0, stages);
        finish.SetResult(Prelude.Some(prepared));
        await launch.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, capture.Calls);
    }

    [Theory]
    [InlineData(1, "There were errors while installing releases:\n failure 1\nLaunch cancelled. Resolve the pak setup errors before launching.")]
    [InlineData(2, "There were errors while installing releases:\n failure 1\n\nfailure 2\nLaunch cancelled. Resolve the pak setup errors before launching.")]
    public async Task InstallationErrorsKeepDiagnosticOrderAndCancelLaunch(int count, string expected) {
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        var errors = Enumerable.Range(1, count).Select(index => Error.New($"failure {index}")).ToArray();
        async IAsyncEnumerable<Either<Error, ManagedPak>> Results() {
            await Task.CompletedTask;
            foreach (var error in errors) yield return Prelude.Left(error);
        }
        var pakDir = new Mock<IPakDir>();
        pakDir.Setup(p => p.RecoverReleases(It.IsAny<IReadOnlyList<Release>>(), It.IsAny<IEnumerable<Release>>(), It.IsAny<IUserDialogueSpawner>(),
            It.IsAny<ICollection<Release>>(), It.IsAny<bool>(), It.IsAny<Func<IReadOnlyList<Release>, IReadOnlyList<Release>>>()))
            .Returns((IReadOnlyList<Release> requested, IEnumerable<Release> known, IUserDialogueSpawner dialogue,
                ICollection<Release> adopted, bool keep, Func<IReadOnlyList<Release>, IReadOnlyList<Release>> resolve) => {
                    resolve(requested);
                    return Task.FromResult(true);
                });
        pakDir.Setup(p => p.InstallModSet(It.IsAny<IEnumerable<ModInstallRequest>>(),
            It.IsAny<Option<UnchainedLauncher.Core.Utilities.AccumulatedMemoryProgress>>())).Returns(Results);
        var manager = new ModManager(Mock.Of<IModRegistry>(), pakDir.Object, [], []);
        var closed = false;
        var dialogue = new Mock<IUserDialogueSpawner>();
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<UnchainedLauncher.Core.Utilities.MemoryProgress>())).Returns(() => closed = true);
        var capture = new Capture();
        var launcher = new UnchainedChivalry2Launcher(new Chivalry2ModsInstaller(manager, dialogue.Object), capture, _dir, new NullInjector());
        Assert.True((await launcher.Launch(Options())).IsLeft);
        Assert.Equal(0, capture.Calls);
        Assert.True(closed);
        dialogue.Verify(d => d.DisplayMessage(expected), Times.Once);
        dialogue.Verify(d => d.DisplayYesNoMessage(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    public void Dispose() => Directory.Delete(_dir, true);
}