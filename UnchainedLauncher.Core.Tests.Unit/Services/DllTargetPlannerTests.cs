using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.UnrealModScanner.JsonModels;

namespace UnchainedLauncher.Core.Tests.Unit.Services;

public class DllTargetPlannerTests {
    [Fact]
    public void EmptyTargetsDoNotImplicitlyEnableTheDefaultPlugin() =>
        Assert.Empty(DllTargetPlanner.Resolve([Plugin("core")], [], false, false));

    [Fact]
    public void ExactPinsRetainTagIdentityAndCanExplicitlySelectPrereleases() {
        var release = Plugin("root", "2.0.0-rc.1");
        Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.Resolve([release],
            [new("org", "root", release.Version)], false, false));
        Assert.Same(release, Assert.Single(DllTargetPlanner.Resolve([release],
            [new("org", "root", release.Tag!)], false, false)));
        Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.Resolve([release],
            [new("org", "root", release.Tag!), new("ORG", "Root", "v1.0.0")], false, false));
    }

    [Fact]
    public void LaterRootsCanReselectDependenciesAndDiscardAbandonedEdges() {
        var older = Plugin("dependency");
        var leaf = Plugin("leaf");
        var newer = Plugin("dependency", "2.0.0", new Dependency("https://github.com/org/leaf", ">=1.0.0"));
        var first = Plugin("first", dependencies: [new("https://github.com/org/dependency", ">=1.0.0")]);
        var second = Plugin("second", dependencies: [new("https://github.com/org/dependency", "<2.0.0")]);
        var result = DllTargetPlanner.Resolve([older, newer, leaf, first, second],
            [new("org", "first", "latest"), new("org", "second", "latest")], false, false);
        Assert.Equal(new[] { older, first, second }, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PinsAreHonoredRegardlessOfRootOrder(bool reverse) {
        var older = Plugin("dependency");
        var newer = Plugin("dependency", "2.0.0");
        var root = Plugin("root", dependencies: [new("https://github.com/org/dependency", ">=1.0.0")]);
        ReleaseCoordinates[] targets = [new("org", "root", "latest"), new("org", "dependency", "v1.0.0")];
        if (reverse) Array.Reverse(targets);
        Assert.Equal(new[] { older, root }, DllTargetPlanner.Resolve([older, newer, root], targets, false, false));
    }

    [Fact]
    public void MissingDependenciesAndCyclesAreRejected() {
        var root = Plugin("root", dependencies: [new("https://github.com/org/other", ">=1.0.0")]);
        Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.Resolve([root], [new("org", "root", "latest")], false, false));
        var other = Plugin("other", dependencies: [new("https://github.com/org/root", ">=1.0.0")]);
        Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.Resolve([root, other], [new("org", "root", "latest")], false, false));
    }

    [Fact]
    public void AutomaticPrereleasesAndWrongTargetsAreRejected() {
        var prerelease = Plugin("root", "2.0.0-rc.1");
        Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.Resolve([prerelease], [new("org", "root", "latest")], false, false));
        Assert.Same(prerelease, Assert.Single(DllTargetPlanner.Resolve([prerelease], [new("org", "root", "latest")], false, true)));
        var server = Plugin("root") with { Info = Plugin("root").Info! with { Target = "server" } };
        Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.Resolve([server], [new("org", "root", "latest")], false, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PakRequirementsAreIntersectedWithoutMutatingSelections(bool conflict) {
        var first = Plugin("first") with {
            Info = Plugin("first").Info! with {
                ModDependencies = [new("https://github.com/org/pak", conflict ? ">=2.0.0" : ">=1.0.0")]
            }
        };
        var second = Plugin("second") with {
            Info = Plugin("second").Info! with {
                ModDependencies = [new("https://github.com/org/pak", "<2.0.0")]
            }
        };
        var older = Pak("1.0.0");
        var newer = Pak("2.0.0");
        if (conflict)
            Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.ResolvePaks([first, second], [], [older, newer]));
        else {
            Assert.Same(older, Assert.Single(DllTargetPlanner.ResolvePaks([first, second], [], [older, newer])));
            Assert.Empty(DllTargetPlanner.ResolvePaks([first, second], [older], [older, newer]));
            Assert.Throws<InvalidOperationException>(() => DllTargetPlanner.ResolvePaks([first, second], [newer], [older, newer]));
        }
    }

    private static Release Pak(string version) => new("v" + version, "hash", "test.pak", DateTime.UnixEpoch,
        new ModInfo("https://github.com/org/pak", "pak", "test", null, null, [], [], []),
        new AssetCollections([], [], [], [], []), null);

    private static DllRelease Plugin(string name, string version = "1.0.0", params Dependency[] dependencies) =>
        new("org", name, version, "https://example.test/plugin.dll", new string('a', 64), 3,
            new PluginInfo(name, "test", []) {
                RepoUrl = "https://github.com/org/" + name,
                Target = "shared",
                PluginDependencies = dependencies.ToList()
            }, "v" + version);
}