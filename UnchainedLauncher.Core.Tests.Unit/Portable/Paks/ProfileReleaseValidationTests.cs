using LanguageExt;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.JsonModels;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public class ProfileReleaseValidationTests : IDisposable {
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "cli-tests-" + Guid.NewGuid().ToString("N"));

    public ProfileReleaseValidationTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static Mod Mod(string org, string id, string tag, params Dependency[] dependencies) {
        var info = new ModInfo($"https://github.com/{org}/{id}", id, "test", null, null, [], [], dependencies.ToList());
        var release = new Release(tag, "hash", "test.pak", DateTime.UtcNow, info,
            new AssetCollections([], [], [], [], []), null);
        return new Mod(info, [release]);
    }

    private static Mod Common() => Mod("Chiv2-Community", "Unchained-Mods", "v1.0.0");

    private ModManager Manager(ReleaseCoordinates[] requested, params Mod[] mods) =>
        new(new AggregateModRegistry(), new PakDir(_directory, []), requested, mods);

    private static IReadOnlyList<Release> Resolve(IModManager manager, IReadOnlyList<ReleaseCoordinates> requested) =>
        DependencyResolver.Resolve(manager.Mods.SelectMany(mod => mod.Releases).ToArray(), [],
            [ReleaseCoordinates.FromRelease(manager.GetLatestRelease(CommonMods.UnchainedMods).IfNone(() => throw new InvalidOperationException())), .. requested],
            [], new()).Paks;

    [Fact]
    public void ValidRequestedReleaseAndCommonDependencyPass() {
        var coordinate = new ReleaseCoordinates("org", "mod", "v1.2.3");
        var manager = Manager([coordinate], Common(), Mod("org", "mod", "v1.2.3"));
        Chivalry2ModsInstaller.ValidateReleases(manager, [coordinate]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingRequestedReleaseFailsInsteadOfSilentlyIgnoringIt(bool requireCommon) {
        var coordinate = new ReleaseCoordinates("org", "mod", "v1.2.3");
        var manager = Manager([coordinate], Common(), Mod("org", "mod", "v2.0.0"));
        Assert.Throws<ArgumentException>(() => Chivalry2ModsInstaller.ValidateReleases(manager, [coordinate], requireCommon));
    }

    [Fact]
    public void MissingCommonReleaseFails() {
        Assert.Throws<InvalidOperationException>(() => Chivalry2ModsInstaller.ValidateReleases(Manager([]), []));
    }

    [Fact]
    public void MissingDependencyFailsInsteadOfSilentlyDroppingIt() {
        var coordinate = new ReleaseCoordinates("org", "mod", "v1.0.0");
        var manager = Manager([coordinate], Common(), Mod("org", "mod", "v1.0.0",
            new Dependency("https://github.com/org/missing", "*")));
        Assert.Throws<InvalidOperationException>(() => Resolve(manager, [coordinate]));
    }

    [Fact]
    public void ConflictBetweenPinnedCommonAndLatestAutomaticCommonFails() {
        var common = Common();
        var older = Mod("Chiv2-Community", "Unchained-Mods", "v0.9.0").Releases.Single();
        common.Releases.Add(older);
        var coordinate = ReleaseCoordinates.FromRelease(older);
        var manager = Manager([coordinate], common);
        Assert.Throws<ArgumentException>(() => Chivalry2ModsInstaller.ValidateReleases(manager, [coordinate]));
    }

    [Fact]
    public void PinnedReleaseDependencyMustActuallyBeInTheInstallSet() {
        var older = Mod("org", "mod", "v1.0.0", new Dependency("https://github.com/org/old-dependency", "*"));
        older.Releases.Add(Mod("org", "mod", "v2.0.0").Releases.Single());
        var coordinate = new ReleaseCoordinates("org", "mod", "v1.0.0");
        var manager = Manager([coordinate], Common(), older, Mod("org", "old-dependency", "v1.0.0"));
        Chivalry2ModsInstaller.ValidateReleases(manager, [coordinate]);
        var plan = PakLaunchPlan.Create(manager);
        Assert.Equal(["Unchained-Mods", "old-dependency", "mod"], plan.Releases.Select(release => release.Info.RepoName));
        Assert.Equal("v1.0.0", plan.Releases.Last().Tag);
    }

    [Theory]
    [InlineData("cycle")]
    [InlineData("self")]
    [InlineData("out-of-order")]
    [InlineData("valid")]
    public void PinnedReleaseEdgesMustPrecedeDependentsDespiteDifferentLatestMetadata(string graph) {
        var a = Mod("org", "a", "v1.0.0");
        var b = Mod("org", "b", "v1.0.0");
        a.Releases.Add(Mod("org", "a", "v2.0.0").Releases.Single());
        b.Releases.Add(Mod("org", "b", "v2.0.0").Releases.Single());
        ReleaseCoordinates[] requested = [new("org", "a", "v1.0.0"), new("org", "b", "v1.0.0")];
        var manager = Manager(requested, Common(), a, b);
        var sorted = manager.SortByDependencies(manager.GetEnabledAndDependencyReleases()).ToArray();
        var pinned = sorted.Where(release => release.Info.Organization == "org").ToArray();
        // Hash-set iteration is unspecified; construct an edge relative to the actual latest-metadata order.
        void Depends(Release dependent, Release dependency) => dependent.Info.Dependencies!.Add(new Dependency(dependency.Info.RepoUrl, "*"));
        if (graph == "self") Depends(pinned[0], pinned[0]);
        else if (graph == "valid") Depends(pinned[1], pinned[0]);
        else {
            Depends(pinned[0], pinned[1]);
            if (graph == "cycle") Depends(pinned[1], pinned[0]);
        }
        Assert.Equal(sorted, manager.SortByDependencies(manager.GetEnabledAndDependencyReleases()).ToArray());
        File.WriteAllText(Path.Combine(_directory, "unknown.pak"), "untouched");
        if (graph is "valid" or "out-of-order") {
            Chivalry2ModsInstaller.ValidateReleases(manager, requested);
            var plan = PakLaunchPlan.Create(manager);
            var preceding = new System.Collections.Generic.HashSet<ModIdentifier>();
            foreach (var release in plan.Releases) {
                Assert.All(release.Info.EffectiveModDependencies, dependency => Assert.Contains(ModIdentifier.FromDependency(dependency), preceding));
                preceding.Add(ModIdentifier.FromRelease(release));
            }
            Assert.Equal(3, plan.Releases.Count);
        }
        else Assert.Throws<InvalidOperationException>(() => Resolve(manager, requested));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(_directory, "unknown.pak")));
        Assert.Single(Directory.GetFiles(_directory));
        Assert.Empty(Assert.IsType<PakDir>(manager.PakDir).ManagedPaks);
    }

    [Fact]
    public async Task CoreModPreparationAndInventoryRoundTripWorkInAConsoleHost() {
        await Task.Run(async () => {
            Assert.Null(SynchronizationContext.Current);
            var paks = Path.Combine(_directory, "paks");
            Directory.CreateDirectory(paks);
            File.WriteAllText(Path.Combine(paks, "pakchunk0-WindowsNoEditor.sig"), "test vanilla signature");
            var source = Path.Combine(_directory, "source.pak");
            File.WriteAllText(source, "test pak payload");
            var registry = new LocalModRegistry(Path.Combine(_directory, "registry"));
            var release = Common().Releases.Single() with {
                ReleaseHash = FileHelpers.Sha512(source).Match(Right: hash => hash, Left: error => throw new Exception(error.Message))
            };
            await registry.AddRelease(release, source);
            var manager = new ModManager(registry, new PakDir(paks, []), []);
            Assert.False((await manager.UpdateModsList()).HasErrors);
            var options = TestLaunch.Server;
            var dialogue = new InventoryDialogue();
            Assert.True((await new Chivalry2ModsInstaller(manager, dialogue).PrepareLaunch(options)).IsSome);
            var registryPak = Path.Combine(registry.RegistryPath, release.Info.Organization, release.Info.RepoName,
                release.Tag, release.PakFileName);
            using (File.Open(registryPak, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Assert.True((await SigPreparer.Create(manager.PakDir, dialogue).PrepareLaunch(LanguageExt.Unit.Default)).IsSome);
            var installed = Assert.Single(((PakDir)manager.PakDir).ManagedPaks);
            Assert.Equal("test pak payload", File.ReadAllText(Path.Combine(paks, installed.PakFileName)));
            Assert.True(File.Exists(Path.ChangeExtension(Path.Combine(paks, installed.PakFileName), ".sig")));

            var codec = new ModManagerCodec(registry);
            var restored = codec.Deserialize(codec.Serialize(manager));
            Assert.True(restored.Success);
            Assert.True((await new Chivalry2ModsInstaller(restored.Result!, dialogue).PrepareLaunch(options)).IsSome);
            Assert.Single(((PakDir)restored.Result!.PakDir).ManagedPaks);
        });
    }

}