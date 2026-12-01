using LanguageExt;
using Moq;
using System.Security.Cryptography;
using System.Text;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

[Collection("Pak installation files")]
public class PakReleaseRecoveryTests : IDisposable {
    private sealed class ImmediateContext : SynchronizationContext {
        public override void Post(SendOrPostCallback callback, object? state) {
            var previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            finally { SetSynchronizationContext(previous); }
        }
    }
    private readonly string _dir = Path.Join("TestDirectories", nameof(PakReleaseRecoveryTests), Guid.NewGuid().ToString());
    private string Config => Path.Combine(_dir, ".mod_cache", "mod_manager_config.json");
    private void Persist(Core.Services.Mods.PakDir paks) =>
        new ModManagerPersistence(new ModManager(Mock.Of<IModRegistry>(), paks, []), Config).Save();
    private Core.Services.Mods.PakDir Reload() =>
        (Core.Services.Mods.PakDir)new ModManagerCodec(Mock.Of<IModRegistry>()).Deserialize(File.ReadAllText(Config)).Result!.PakDir;
    public PakReleaseRecoveryTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static Release Release(string tag) => new(tag,
        Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(tag))), "Mod1.pak", DateTime.UtcNow,
        new ModInfo("https://github.com/Org/Mod1", "Mod1", "", null, null, [], [], []), null!, null);

    private string Write(string name, string content) {
        var path = Path.Join(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static Mock<IUserDialogueSpawner> Dialogue(UserDialogueChoice choice) {
        var dialogue = new Mock<IUserDialogueSpawner>(MockBehavior.Strict);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Yes", "No", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Returns(choice);
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Returns(choice);
        dialogue.Setup(d => d.DisplayMessage(It.IsAny<string>()));
        return dialogue;
    }

    [Fact]
    public async Task ConfirmationAndManagedRecoveryReuseHashWithoutReopeningPak() {
        var wanted = Release("v1.0.0");
        var path = Write("q__-__Mod1.pak", wanted.Tag);
        FileStream? exclusive = null;
        var dialogue = Dialogue(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Callback(() => exclusive = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            .Returns(UserDialogueChoice.Yes);
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        try {
            Assert.True(await paks.RecoverReleases([wanted], [wanted], dialogue.Object));
            Assert.NotNull(exclusive);
            Assert.True(await paks.RecoverReleases([wanted], [wanted], new Mock<IUserDialogueSpawner>(MockBehavior.Strict).Object));
            Assert.Equal(ReleaseCoordinates.FromRelease(wanted), Assert.Single(paks.ManagedPaks).Coordinates);
        }
        finally {
            exclusive?.Dispose();
        }
    }

    [Theory]
    [InlineData("1.9.0|1.10.0|invalid", "1.10.0")]
    [InlineData("2.0.0-beta.2|2.0.0-beta.10|1.0.0", "2.0.0-beta.10")]
    [InlineData("2.0.0-beta.10|2.0.0|9.0", "2.0.0")]
    [InlineData("1.0.0+build.7|1.0.0-rc.1", "1.0.0+build.7")]
    [InlineData("v0.0.0|v0.0.1|0.0.1-alpha", "0.0.1")]
    [InlineData("unknown|1.2|01.2.3|1.2.3 notes", null)]
    [InlineData("", null)]
    public void BlueprintVersionUsesHighestStrictSemverPrecedence(string fields, string? expected) =>
        Assert.Equal(expected, PakBlueprintVersion.Latest(fields.Split('|')));

    [Theory]
    [InlineData(UserDialogueChoice.Yes, false)]
    [InlineData(UserDialogueChoice.Yes, true)]
    [InlineData(UserDialogueChoice.No, false)]
    [InlineData(UserDialogueChoice.Cancel, false)]
    public async Task KeepRemoveAndCancelIncludeUnmanagedDuplicatePaks(UserDialogueChoice choice, bool alwaysKeep) {
        var wanted = Release("v1.0.0");
        var path = Write("q__-__Mod1.pak", wanted.Tag);
        var duplicate = Write("q__-__Mod1 (9).pak", wanted.Tag);
        Write("q__-__Mod1.sig", "signature");
        Write("q__-__Mod1 (9).sig", "signature");
        var unrelated = Write("manual.pak", "unknown content");
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        Persist(paks);
        var dialogue = Dialogue(choice);
        dialogue.Setup(d => d.DisplayUpdateMessage("Unmanaged Mods detected", "Unmanaged Mods detected. Keep them or remove them?", "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Callback<string, string, string, string, string?, IEnumerable<DependencyUpdate>>((_, message, _, _, _, changes) => {
                Assert.Equal(3, changes.Count());
                Assert.DoesNotContain("Directory:", message);
                Assert.Contains(changes, change => change.Name == Path.GetFileName(path) && change.Reason == wanted.Info.Name);
                Assert.Contains(changes, change => change.Name == Path.GetFileName(unrelated) && change.LatestVersion == "Unknown");
                Assert.Contains(changes, change => change.Name == Path.GetFileName(duplicate));
                Assert.Empty(paks.ManagedPaks);
                Assert.True(File.Exists(duplicate));
            }).Returns(choice);

        Assert.Equal(choice != UserDialogueChoice.Cancel, await paks.RecoverReleases([wanted], [wanted], dialogue.Object, alwaysKeepUnmanagedPaks: alwaysKeep));

        Assert.Equal(choice != UserDialogueChoice.No, File.Exists(path));
        Assert.Equal(choice != UserDialogueChoice.No, File.Exists(unrelated));
        if (choice == UserDialogueChoice.Yes) {
            Assert.True(File.Exists(duplicate));
            Assert.True(File.Exists(Path.ChangeExtension(duplicate, ".sig")));
            var restarted = Reload();
            Assert.Equal(ReleaseCoordinates.FromRelease(wanted), Assert.Single(await restarted.GetManagedPaks()).Coordinates);
            Assert.True(await restarted.RecoverReleases([wanted], [wanted], new Mock<IUserDialogueSpawner>(MockBehavior.Strict).Object));
        }
        else if (choice == UserDialogueChoice.Cancel) {
            Assert.True(File.Exists(duplicate));
            Assert.Equal("signature", File.ReadAllText(Path.ChangeExtension(duplicate, ".sig")));
            Assert.Empty(await Reload().GetManagedPaks());
        }
        else {
            Assert.False(File.Exists(duplicate));
            Assert.Empty(await Reload().GetManagedPaks());
        }
        dialogue.Verify(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()), alwaysKeep ? Times.Never : Times.Once);
        dialogue.Verify(d => d.DisplayUpdateMessage("Unmanaged Mods detected", "Unmanaged Mods detected. Keep them or remove them?", "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()), alwaysKeep ? Times.Never : Times.Once);
    }

    [Theory]
    [InlineData("v1.0.0", "v2.0.0", UserDialogueChoice.Yes)]
    [InlineData("v2.0.0", "v1.0.0", UserDialogueChoice.No)]
    [InlineData("unknown", "v2.0.0", UserDialogueChoice.Cancel)]
    public async Task ReplacementConfirmationControlsLaunchAndPublishesOnlyCompletedPaks(string content, string tag, UserDialogueChoice choice) {
        var wanted = Release(tag);
        var current = Release(content);
        var path = Write(content == "unknown" ? "custom-tracked.pak" : "q__-__Mod1.pak", content);
        var paks = new Core.Services.Mods.PakDir(_dir,
            [new ManagedPak(ReleaseCoordinates.FromRelease(content == "unknown" ? wanted : current), Path.GetFileName(path), 0)]);
        var registry = new Mock<IModRegistry>(MockBehavior.Strict);
        registry.Setup(r => r.DownloadPak(ReleaseCoordinates.FromRelease(wanted), It.IsAny<string>()))
            .Returns((ReleaseCoordinates _, string output) => {
                Assert.EndsWith(".partial", output);
                Assert.False(File.Exists(path));
                var bytes = Encoding.UTF8.GetBytes(wanted.Tag);
                return Prelude.RightAsync<ModPakStreamAcquisitionFailure, FileWriter>(new FileWriter(output, new MemoryStream(bytes), bytes.Length));
            });
        var manager = new ModManager(registry.Object, paks, [ReleaseCoordinates.FromRelease(wanted)],
            [new Mod(wanted.Info, content == "unknown" ? [wanted] : [wanted, current])]);
        var dialogue = Dialogue(choice);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        var options = new LaunchOptions([], "", "", false, false, Prelude.None, Prelude.None);
        var nextStage = false;
        var pipeline = Chivalry2LaunchPreparer.Create<LaunchOptions>(value => Prelude.Some(value))
            .AndThen(new Chivalry2ModsInstaller(manager, dialogue.Object))
            .AndThen(Chivalry2LaunchPreparer.Create<LaunchOptions>(value => { nextStage = true; return Prelude.Some(value); }));

        Assert.Equal(choice == UserDialogueChoice.Yes, (await pipeline.PrepareLaunch(options)).IsSome);
        Assert.Equal(choice == UserDialogueChoice.Yes, nextStage);
        var resultingPath = choice == UserDialogueChoice.Yes
            ? Path.Join(_dir, Assert.Single(await paks.GetManagedPaks()).PakFileName) : path;
        Assert.Equal(choice == UserDialogueChoice.Yes ? wanted.Tag : content, File.ReadAllText(resultingPath));
        Assert.Empty(Directory.GetFiles(_dir, "*.partial"));
        registry.Verify(r => r.DownloadPak(It.IsAny<ReleaseCoordinates>(), It.IsAny<string>()), choice == UserDialogueChoice.Yes ? Times.Once : Times.Never);
    }

    [Theory]
    [InlineData(true, UserDialogueChoice.Yes)]
    [InlineData(true, UserDialogueChoice.No)]
    [InlineData(true, UserDialogueChoice.Cancel)]
    [InlineData(false, UserDialogueChoice.Yes)]
    public async Task ExactManagedVersionIsValidatedBeforeReusingItsCustomPath(bool corrupt, UserDialogueChoice choice) {
        var older = Release("v1.0.0");
        var wanted = Release("v2.0.0");
        var olderPath = Write("older-custom.pak", older.Tag);
        var wantedPath = Write("wanted-custom.pak", corrupt ? "CORRUPT" : wanted.Tag);
        Write("older-custom.sig", "older signature");
        Write("wanted-custom.sig", "wanted signature");
        Write("pakchunk0-WindowsNoEditor.sig", "base signature");
        var original = new[] {
            new ManagedPak(ReleaseCoordinates.FromRelease(older), Path.GetFileName(olderPath), 0),
            new ManagedPak(ReleaseCoordinates.FromRelease(wanted), Path.GetFileName(wantedPath), 1)
        };
        var paks = new Core.Services.Mods.PakDir(_dir, original);
        Persist(paks);
        var registry = new Mock<IModRegistry>(MockBehavior.Strict);
        registry.Setup(r => r.DownloadPak(ReleaseCoordinates.FromRelease(wanted), It.IsAny<string>()))
            .Returns((ReleaseCoordinates _, string output) => {
                Assert.False(File.Exists(wantedPath));
                var bytes = Encoding.UTF8.GetBytes(wanted.Tag);
                return Prelude.RightAsync<ModPakStreamAcquisitionFailure, FileWriter>(new FileWriter(output, new MemoryStream(bytes), bytes.Length));
            });
        var manager = new ModManager(registry.Object, paks, [ReleaseCoordinates.FromRelease(wanted)], [new Mod(wanted.Info, [older, wanted])]);
        var dialogue = Dialogue(choice);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        var replacements = new List<DependencyUpdate>();
        dialogue.Setup(d => d.DisplayUpdateMessage("Change installed mod files?", It.IsAny<string>(), "Yes", "No", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Callback<string, string, string, string, string?, IEnumerable<DependencyUpdate>>((_, _, _, _, _, changes) => replacements.AddRange(changes))
            .Returns(choice);
        var options = new LaunchOptions([], "", "", false, false, Prelude.None, Prelude.None);

        var previousContext = SynchronizationContext.Current;
        Option<LaunchOptions> prepared;
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        try {
            prepared = await new Chivalry2ModsInstaller(manager, dialogue.Object).PrepareLaunch(options);
        }
        finally {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        if (corrupt) Assert.Contains("wanted-custom.pak", Assert.Single(replacements).Name);
        else Assert.Empty(replacements);
        Assert.Equal(!corrupt || choice == UserDialogueChoice.Yes, prepared.IsSome);
        dialogue.Verify(d => d.DisplayUpdateMessage("Change installed mod files?", It.IsAny<string>(), "Yes", "No", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()),
            corrupt ? Times.Once : Times.Never);
        registry.Verify(r => r.DownloadPak(It.IsAny<ReleaseCoordinates>(), It.IsAny<string>()), corrupt && choice == UserDialogueChoice.Yes ? Times.Once : Times.Never);
        if (prepared.IsSome) {
            var installed = Assert.Single(await paks.GetManagedPaks());
            Assert.Equal(ReleaseCoordinates.FromRelease(wanted), installed.Coordinates);
            Assert.Equal(wanted.Tag, File.ReadAllText(Path.Join(_dir, installed.PakFileName)));
        }
        else {
            Assert.Equal(original, await Reload().GetManagedPaks());
            Assert.Equal(older.Tag, File.ReadAllText(olderPath));
            Assert.Equal("CORRUPT", File.ReadAllText(wantedPath));
            Assert.Equal("older signature", File.ReadAllText(Path.ChangeExtension(olderPath, ".sig")));
            Assert.Equal("wanted signature", File.ReadAllText(Path.ChangeExtension(wantedPath, ".sig")));
        }
        Assert.Empty(Directory.GetFiles(_dir, "*.partial"));
        Assert.False(File.Exists(Path.Join(_dir, ".unchained", "pending")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedHashIdentifiesLatestMatchingVersionRegardlessOfRegistryOrder(bool newestFirst) {
        var wanted = Release("v9.0.0");
        var older = Release("v1.0.0");
        var latest = Release("v10.0.0") with { ReleaseHash = older.ReleaseHash, ReleaseDate = older.ReleaseDate.AddDays(-1) };
        var path = Write("q__-__Mod1.pak", older.Tag);
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        var dialogue = Dialogue(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Callback<string, string, string, string, string?, IEnumerable<DependencyUpdate>>((_, _, _, _, _, changes) => {
                var change = Assert.Single(changes);
                Assert.Null(change.CurrentVersion);
                Assert.Equal(latest.Tag, change.LatestVersion);
            }).Returns(UserDialogueChoice.Yes);

        var adopted = new List<Release>();
        Assert.True(await paks.RecoverReleases([wanted], newestFirst ? [latest, older] : [older, latest], dialogue.Object, adopted));
        Assert.Equal(older.Tag, File.ReadAllText(path));
        Assert.Equal(latest, Assert.Single(adopted));
        Assert.Equal(latest.Tag, Assert.Single(await paks.GetManagedPaks()).Coordinates.Version);
        dialogue.Verify(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()), Times.Once);
    }

    [Theory]
    [InlineData(UserDialogueChoice.Yes, false)]
    [InlineData(UserDialogueChoice.Yes, true)]
    [InlineData(UserDialogueChoice.No, false)]
    [InlineData(UserDialogueChoice.Cancel, false)]
    public async Task UnmanagedDecisionEnablesDetectedVersionAndOnlyCancelStopsLaunch(UserDialogueChoice choice, bool previouslyManaged) {
        var detected = Release("v1.0.0");
        var otherVersion = Release("v2.0.0");
        Write("manual-name.pak", detected.Tag);
        if (previouslyManaged) Write("q__-__Mod1.pak", otherVersion.Tag);
        var paks = new Core.Services.Mods.PakDir(_dir, previouslyManaged
            ? [new ManagedPak(ReleaseCoordinates.FromRelease(otherVersion), "q__-__Mod1.pak", 0)] : []);
        var registry = new Mock<IModRegistry>(MockBehavior.Strict);
        var manager = new ModManager(registry.Object, paks, previouslyManaged ? [ReleaseCoordinates.FromRelease(otherVersion)] : [], [new Mod(detected.Info, [otherVersion, detected])]);
        var dialogue = Dialogue(choice);
        var messages = new List<string>();
        dialogue.Setup(d => d.DisplayMessage(It.IsAny<string>())).Callback<string>(messages.Add);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        var options = new LaunchOptions([], "", "", false, false, Prelude.None, Prelude.None);

        var previousContext = SynchronizationContext.Current;
        Option<LaunchOptions> prepared;
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        try {
            prepared = await new Chivalry2ModsInstaller(manager, dialogue.Object).PrepareLaunch(options);
        }
        finally {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
        Assert.True((choice != UserDialogueChoice.Cancel) == prepared.IsSome, string.Join("\n", messages));

        if (choice == UserDialogueChoice.Yes) {
            Assert.Equal(ReleaseCoordinates.FromRelease(detected), Assert.Single(manager.EnabledModReleaseCoordinates));
            Assert.Equal(detected.Tag, Assert.Single(await paks.GetManagedPaks()).Coordinates.Version);
            Assert.Single(Directory.GetFiles(_dir, "*.pak"));
        }
        else Assert.Empty(manager.EnabledModReleaseCoordinates);
        registry.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(UserDialogueChoice.Yes)]
    [InlineData(UserDialogueChoice.No)]
    [InlineData(UserDialogueChoice.Cancel)]
    public async Task DuplicateOfManagedPakRequiresItsOwnUnmanagedConsent(UserDialogueChoice choice) {
        var wanted = Release("v1.0.0");
        var path = Write("q__-__Mod1.pak", wanted.Tag);
        var duplicate = Write("unrelated-name.pak", wanted.Tag);
        var paks = new Core.Services.Mods.PakDir(_dir,
            [new ManagedPak(ReleaseCoordinates.FromRelease(wanted), Path.GetFileName(path), 0)]);

        var dialogue = Dialogue(choice);
        Assert.Equal(choice != UserDialogueChoice.Cancel, await paks.RecoverReleases([wanted], [wanted], dialogue.Object));

        Assert.True(File.Exists(path));
        Assert.Equal(choice != UserDialogueChoice.No, File.Exists(duplicate));
        Assert.Single(await paks.GetManagedPaks());
        dialogue.Verify(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel",
            It.Is<IEnumerable<DependencyUpdate>>(files => files.Single().Name == Path.GetFileName(duplicate))), Times.Once);
        if (choice == UserDialogueChoice.Yes)
            Assert.True(await paks.RecoverReleases([wanted], [wanted], new Mock<IUserDialogueSpawner>(MockBehavior.Strict).Object));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AdoptedRootValidatesNewManagedDependenciesBeforeInstallation(bool acceptReplacement, bool includeDependencies) {
        var dependency = Release("v1.0.0");
        var parent = Release("v2.0.0") with {
            Info = dependency.Info with {
                RepoUrl = "https://github.com/Org/Parent",
                Name = "Parent",
                Dependencies = [new Dependency(dependency.Info.RepoUrl, "*")]
            }
        };
        var parentPath = Write("parent.pak", parent.Tag);
        var dependencyPath = Write("qz__-__Mod1.pak", "CORRUPT");
        Write("parent.sig", "parent signature");
        Write("qz__-__Mod1.sig", "dependency signature");
        Write("pakchunk0-WindowsNoEditor.sig", "base signature");
        var paks = new Core.Services.Mods.PakDir(_dir,
            [new ManagedPak(ReleaseCoordinates.FromRelease(dependency), Path.GetFileName(dependencyPath), 0)]);
        Persist(paks);
        var registry = new Mock<IModRegistry>(MockBehavior.Strict);
        registry.Setup(r => r.DownloadPak(ReleaseCoordinates.FromRelease(dependency), It.IsAny<string>()))
            .Returns((ReleaseCoordinates _, string output) => {
                var bytes = Encoding.UTF8.GetBytes(dependency.Tag);
                return Prelude.RightAsync<ModPakStreamAcquisitionFailure, FileWriter>(new FileWriter(output, new MemoryStream(bytes), bytes.Length));
            });
        var manager = new ModManager(registry.Object, paks, [], [new Mod(parent.Info, [parent]), new Mod(dependency.Info, [dependency])]);
        var settings = new Mock<IUnmanagedPakSettings>();
        settings.SetupGet(s => s.AutomaticallyDownloadPakDependencies).Returns(includeDependencies);
        var dialogue = Dialogue(UserDialogueChoice.Yes);
        var messages = new List<string>();
        dialogue.Setup(d => d.DisplayMessage(It.IsAny<string>())).Callback<string>(messages.Add);
        dialogue.Setup(d => d.DisplayUpdateMessage("Change installed mod files?", It.IsAny<string>(), "Yes", "No", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
            .Returns(acceptReplacement ? UserDialogueChoice.Yes : UserDialogueChoice.No);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        var options = new LaunchOptions([], "", "", false, false, Prelude.None, Prelude.None);

        var previousContext = SynchronizationContext.Current;
        Option<LaunchOptions> prepared;
        SynchronizationContext.SetSynchronizationContext(new ImmediateContext());
        try {
            prepared = await new Chivalry2ModsInstaller(manager, dialogue.Object)
                .PrepareLaunch(LaunchInputs.WithPakSettings(options, settings.Object));
        }
        finally {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
        Assert.True(prepared.IsSome == (acceptReplacement || !includeDependencies), string.Join("\n", messages));
        dialogue.Verify(d => d.DisplayUpdateMessage("Change installed mod files?", It.IsAny<string>(), "Yes", "No", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()),
            includeDependencies ? Times.Once : Times.Never);
        registry.Verify(r => r.DownloadPak(It.IsAny<ReleaseCoordinates>(), It.IsAny<string>()), acceptReplacement ? Times.Once : Times.Never);
        if (includeDependencies && !acceptReplacement) {
            Assert.Equal("CORRUPT", File.ReadAllText(dependencyPath));
            Assert.Equal(parent.Tag, File.ReadAllText(parentPath));
            Assert.Equal("parent signature", File.ReadAllText(Path.ChangeExtension(parentPath, ".sig")));
            Assert.Equal("dependency signature", File.ReadAllText(Path.ChangeExtension(dependencyPath, ".sig")));
            Assert.Empty(manager.EnabledModReleaseCoordinates);
            Assert.False(File.Exists(Path.Join(_dir, ".unchained", "pending")));
            Assert.Single(await Reload().GetManagedPaks());
        }
        if (acceptReplacement) Assert.Equal(dependency.Tag, File.ReadAllText(Path.Join(_dir,
            (await paks.GetManagedPaks()).Single(pak => pak.Coordinates == ReleaseCoordinates.FromRelease(dependency)).PakFileName)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SharedManagedHashValidatesTheDeterministicallyRetainedSignature(bool reverseCreation, bool conflict) {
        var first = Release("v1.0.0");
        var second = first with { Info = first.Info with { RepoUrl = "https://github.com/Other/Mod1" } };
        var names = new[] { "a.pak", "long-managed.pak", "duplicate.pak" };
        foreach (var name in reverseCreation ? names.Reverse() : names) {
            Write(name, first.Tag);
            Write(Path.ChangeExtension(name, ".sig"), name == "long-managed.pak" || (conflict && name == "duplicate.pak") ? "other" : "retained");
        }
        var paks = new Core.Services.Mods.PakDir(_dir, [
            new ManagedPak(ReleaseCoordinates.FromRelease(first), names[0], 0),
            new ManagedPak(ReleaseCoordinates.FromRelease(second), names[1], 1)]);

        Assert.Equal(!conflict, await paks.RecoverReleases([], [first, second], Dialogue(UserDialogueChoice.No).Object));
        Assert.Equal(conflict, File.Exists(Path.Join(_dir, names[2])));
        Assert.Equal("retained", File.ReadAllText(Path.Join(_dir, "a.sig")));
        Assert.Equal("other", File.ReadAllText(Path.Join(_dir, "long-managed.sig")));
        Assert.Equal(2, (await paks.GetManagedPaks()).Length);
    }

    [Fact]
    public async Task BaseGamePakIsNeverAnUnmanagedCandidate() {
        var path = Write("pakchunk0-WindowsNoEditor.pak", "game content");
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.True(await paks.RecoverReleases([], [], new Mock<IUserDialogueSpawner>(MockBehavior.Strict).Object));

        Assert.Empty(await paks.GetManagedPaks());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DependencySnapshotRecoversAndReordersWithoutDownloading(bool sameModuleName) {
        var dependent = Release("v2.0.0");
        var dependency = Release("v1.0.0") with {
            Info = dependent.Info with {
                RepoUrl = sameModuleName ? "https://github.com/OtherOrg/Mod1" : "https://github.com/Org/Mod2"
            }
        };
        dependent = dependent with { Info = dependent.Info with { Dependencies = [new Dependency(dependency.Info.RepoUrl, "*")] } };
        var stems = sameModuleName ? new[] { "OtherOrg_Mod1", "Org_Mod1" } : new[] { "Mod2", "Mod1" };
        var dependencyContent = dependency.Tag;
        Write($"qy__-__{stems[0]}.pak", dependencyContent);
        Write($"qz__-__{stems[1]}.pak", dependent.Tag);
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        var registry = new Mock<IModRegistry>(MockBehavior.Strict);
        var manager = new ModManager(registry.Object, paks, [ReleaseCoordinates.FromRelease(dependent)],
            [new Mod(dependent.Info, [dependent]), new Mod(dependency.Info, [dependency])]);
        var dialogue = Dialogue(UserDialogueChoice.Yes);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        var options = new LaunchOptions([], "", "", false, false, Prelude.None, Prelude.None);

        Assert.True((await new Chivalry2ModsInstaller(manager, dialogue.Object).PrepareLaunch(options)).IsSome);

        Assert.Equal(new[] { $"{stems[0]}_0_P.pak", $"{stems[1]}_1_P.pak" },
            (await paks.GetManagedPaks()).OrderBy(pak => pak.Priority).Select(pak => pak.PakFileName));
        Assert.Equal(dependencyContent, File.ReadAllText(Path.Join(_dir, $"{stems[0]}_0_P.pak")));
        Assert.Equal(2, Directory.GetFiles(_dir, "*.pak").Length);
        registry.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ChangedCandidatesOrConflictingSignaturesPreventAllMutations(bool changeDuringPrompt, bool referenceSignatureExists) {
        var wanted = Release("v1.0.0");
        var path = Write("q__-__Mod1.pak", wanted.Tag);
        var duplicate = Write("q__-__Mod1 (9).pak", wanted.Tag);
        if (referenceSignatureExists) Write("q__-__Mod1.sig", "signature");
        Write("q__-__Mod1 (9).sig", changeDuringPrompt ? "signature" : "conflict");
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        var dialogue = Dialogue(UserDialogueChoice.Yes);
        if (changeDuringPrompt)
            dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()))
                .Callback(() => File.WriteAllText(duplicate, "changed")).Returns(UserDialogueChoice.Yes);

        Assert.False(await paks.RecoverReleases([wanted], [wanted], dialogue.Object));

        Assert.Empty(await paks.GetManagedPaks());
        Assert.Equal(wanted.Tag, File.ReadAllText(path));
        Assert.True(File.Exists(duplicate));
        Assert.False(File.Exists(Path.Join(_dir, ".unchained", "pending")));
        var reason = changeDuringPrompt ? "Pak changed during release confirmation" : "Conflicting duplicate signature";
        dialogue.Verify(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel", It.IsAny<IEnumerable<DependencyUpdate>>()), Times.Once);
        dialogue.Verify(d => d.DisplayMessage(It.Is<string>(message => message.Contains(reason))), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignatureOnlyDestinationPreservesExistingManagedPak(bool identical) {
        var wanted = Release("v1.0.0");
        var source = Write("Mod1 (9)_0_P.pak", wanted.Tag);
        Write("Mod1 (9)_0_P.sig", "signature");
        Write("Mod1_0_P.sig", identical ? "signature" : "conflict");
        var paks = new Core.Services.Mods.PakDir(_dir, [new ManagedPak(ReleaseCoordinates.FromRelease(wanted), Path.GetFileName(source), 7)]);
        var results = await paks.InstallModSet([new ModInstallRequest(ReleaseCoordinates.FromRelease(wanted), _ => throw new Exception("Unexpected download"))], Prelude.None).ToListAsync();
        Assert.True(Assert.Single(results).IsRight);
        Assert.True(File.Exists(source));
        Assert.Equal(Path.GetFileName(source), Assert.Single(await paks.GetManagedPaks()).PakFileName);
        Assert.Equal(identical ? "signature" : "conflict", File.ReadAllText(Path.Join(_dir, "Mod1_0_P.sig")));
        Assert.Equal("signature", File.ReadAllText(Path.ChangeExtension(Path.Join(_dir, Assert.Single(await paks.GetManagedPaks()).PakFileName), ".sig")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SignatureValidationStillRejectsOnlyConflictingSignatures(bool identical) {
        var source = Write("source.pak", "payload");
        Write("source.sig", "signature");
        var destination = Path.Join(_dir, "destination.pak");
        Write("destination.sig", identical ? "signature" : "conflict");

        if (identical) Core.Services.Mods.PakDir.ValidateMoveSignatures(source, destination);
        else Assert.Throws<IOException>(() => Core.Services.Mods.PakDir.ValidateMoveSignatures(source, destination));
        Assert.Equal("signature", File.ReadAllText(Path.ChangeExtension(source, ".sig")));
        Assert.Equal(identical ? "signature" : "conflict", File.ReadAllText(Path.ChangeExtension(destination, ".sig")));
    }

    [Fact]
    public async Task FailedRecoveryMutationPreservesFilesAndDurableOwnershipWithoutMarkers() {
        var wanted = Release("v1.0.0");
        var path = Write("q__-__Mod1.pak", wanted.Tag);
        var duplicate = Write("q__-__Mod1 (9).pak", wanted.Tag);
        Directory.CreateDirectory(Path.ChangeExtension(duplicate, ".sig")); // Deny signature deletion after confirmation.
        var paks = new Core.Services.Mods.PakDir(_dir, []);
        Persist(paks);

        Assert.False(await paks.RecoverReleases([wanted], [wanted], Dialogue(UserDialogueChoice.No).Object));

        Assert.False(File.Exists(Path.Join(_dir, ".unchained", "pending")));
        Assert.Equal(wanted.Tag, File.ReadAllText(path));
        Assert.Equal(wanted.Tag, File.ReadAllText(duplicate));
        Assert.Empty(await Reload().GetManagedPaks());
    }
}