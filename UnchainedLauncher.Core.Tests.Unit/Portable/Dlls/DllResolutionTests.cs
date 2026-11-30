using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;
using LanguageExt;
using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;
using Xunit;
using DllManager = UnchainedLauncher.Core.Services.Dlls.DllLaunchSession;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class DllResolutionTests {
    [Fact]
    public void CatalogLatestUsesSemanticStableVersionThenDateFallbackWithoutCopyingReleases() {
        var stable = Release("org/plugin", "v2.0.0") with { ReleaseDate = DateTimeOffset.MinValue };
        var lower = Release("org/plugin", "v1.0.0") with { ReleaseDate = DateTimeOffset.MaxValue };
        var unstable = Release("org/plugin", "v3.0.0-rc.1") with { ReleaseDate = DateTimeOffset.MaxValue };
        Assert.Same(stable, Package(lower, unstable, stable).LatestRelease);
        var oldUnstable = Release("org/plugin", "v4.0.0-rc.1") with { ReleaseDate = DateTimeOffset.MinValue };
        Assert.Same(unstable, Package(oldUnstable, unstable).LatestRelease);
    }

    [Fact]
    public void CanonicalSelectionKeepsExactTagsSeparateFromNormalizedVersions() {
        var release = Release("Chiv2-Community/UnchainedPlugin", "v1.0.0");
        Assert.Throws<InvalidOperationException>(() => DllManager.Resolve([Package(release)],
            [new(release.Organization, release.Name, "1.0.0")], false, false));
        Assert.Same(release, Assert.Single(DllManager.Resolve([Package(release)],
            [new(release.Organization, release.Name, "v1.0.0")], false, false)));
        var untagged = release with { Tag = null };
        Assert.Same(untagged, Assert.Single(DllManager.Resolve([Package(untagged)],
            [new(release.Organization, release.Name, "1.0.0")], false, false)));
    }

    [Theory]
    [InlineData("^1.0.0", true)]
    [InlineData(">=v1.0.0,<2.0.0", true)]
    [InlineData("==1.0.0", true)]
    [InlineData("!=1.0.0", false)]
    [InlineData("v1.0.0", true)]
    [InlineData(">=2.0.0", false)]
    public void RegistryVersionRequirementsAreEnforced(string requirement, bool matches) =>
        Assert.Equal(matches, DllManager.Satisfies(Release("org/test"), requirement));

    [Fact]
    public void DependenciesAreOrderedBeforeDependentsAndExplicitPinsAreHonored() {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var dependency = Release("org/dependency");
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", "^1.0.0")]);
        var newer = plugin with { Tag = "v2.0.0", Version = "2.0.0" };
        var resolved = DllManager.Resolve([Package(core), Package(dependency), Package(plugin, newer)],
            [new ReleaseCoordinates("org", "plugin", "v1.0.0")], false, false);
        Assert.Equal(new[] { core, dependency, plugin }, resolved);
    }

    [Fact]
    public void WrongTargetsMissingDependenciesAndCyclesFailClosed() {
        var core = Release("Chiv2-Community/UnchainedPlugin", target: "server");
        Assert.Throws<InvalidOperationException>(() => DllManager.Resolve([Package(core)], [], false, false));
        core = core with { Info = core.Info! with { Target = "shared", PluginDependencies = [new Dependency("https://github.com/org/missing", "1.0.0")] } };
        Assert.Throws<InvalidOperationException>(() => DllManager.Resolve([Package(core)], [], false, false));
        var dependency = Release("org/missing", dependencies: [new Dependency("https://github.com/Chiv2-Community/UnchainedPlugin", "1.0.0")]);
        Assert.Throws<InvalidOperationException>(() => DllManager.Resolve([Package(core), Package(dependency)], [], false, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DependencyPinsAreHonoredInEitherRequestOrder(bool dependencyFirst) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var older = Release("org/dependency");
        var newer = older with { Tag = "v2.0.0", Version = "2.0.0" };
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", ">=1.0.0")]);
        ReleaseCoordinates[] roots = [new("org", "plugin", plugin.Tag!), new("ORG", "Dependency", older.Tag!)];
        if (dependencyFirst) Array.Reverse(roots);
        var resolved = DllManager.Resolve([Package(core), Package(older, newer), Package(plugin)], roots, false, false);
        Assert.Equal(new[] { core, older, plugin }, resolved);
    }

    [Theory]
    [InlineData(false, "v2.0.0", "shared", ">=1.0.0", false, false)]
    [InlineData(true, "v2.0.0", "shared", ">=1.0.0", false, false)]
    [InlineData(false, "latest", "shared", ">=1.0.0", false, true)]
    [InlineData(true, "latest", "shared", ">=1.0.0", false, true)]
    [InlineData(false, "v1.0.0", "shared", ">=2.0.0", false, false)]
    [InlineData(true, "v1.0.0", "shared", ">=2.0.0", false, false)]
    [InlineData(false, "v1.0.0", "server", ">=1.0.0", false, false)]
    [InlineData(true, "v1.0.0", "server", ">=1.0.0", false, false)]
    [InlineData(false, "v1.0.0", "server", ">=1.0.0", true, true)]
    [InlineData(true, "v1.0.0", "server", ">=1.0.0", true, true)]
    public void IndexedPinsStillEnforceConflictsRequirementsAndTargets(bool reverse, string otherPin,
        string target, string requirement, bool server, bool succeeds) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var older = Release("org/dependency", target: target);
        var newer = older with { Tag = "v2.0.0", Version = "2.0.0", Info = older.Info! with { Target = "shared" } };
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", requirement)]);
        ReleaseCoordinates[] roots = [new("org", "plugin", plugin.Tag!), new("org", "dependency", older.Tag!), new("org", "dependency", otherPin)];
        if (reverse) Array.Reverse(roots);
        DllCatalogEntry[] packages = [Package(core), Package(older, newer), Package(plugin)];
        if (succeeds) Assert.Equal(new[] { core, older, plugin }, DllManager.Resolve(packages, roots, server, false));
        else Assert.Throws<InvalidOperationException>(() => DllManager.Resolve(packages, roots, server, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitPrereleaseDependencyPinIsHonoredInEitherRequestOrder(bool reverse) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var dependency = Release("org/dependency", "v1.0.0-rc.1");
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", "==1.0.0-rc.1")]);
        ReleaseCoordinates[] roots = [new("org", "plugin", plugin.Tag!), new("org", "dependency", dependency.Tag!)];
        if (reverse) Array.Reverse(roots);
        Assert.Equal(new[] { core, dependency, plugin }, DllManager.Resolve(
            [Package(core), Package(dependency), Package(plugin)], roots, false, false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AutomaticDependencyPrereleasesStillRequirePermission(bool allowUnstable, bool requestLatest) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var dependency = Release("org/dependency", "v1.0.0-rc.1");
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", "==1.0.0-rc.1")]);
        List<ReleaseCoordinates> roots = [new("org", "plugin", plugin.Tag!)];
        if (requestLatest) roots.Add(new("org", "dependency", "latest"));
        DllCatalogEntry[] packages = [Package(core), Package(dependency), Package(plugin)];
        if (allowUnstable) Assert.Equal(new[] { core, dependency, plugin }, DllManager.Resolve(packages, roots, false, true));
        else Assert.Throws<InvalidOperationException>(() => DllManager.Resolve(packages, roots, false, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndexedPinsDoNotBypassDependencyCycleDetection(bool reverse) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var dependency = Release("org/dependency", dependencies: [new Dependency("https://github.com/org/plugin", ">=1.0.0")]);
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", ">=1.0.0")]);
        ReleaseCoordinates[] roots = [new("org", "plugin", plugin.Tag!), new("org", "dependency", dependency.Tag!)];
        if (reverse) Array.Reverse(roots);
        var error = Assert.Throws<InvalidOperationException>(() => DllManager.Resolve(
            [Package(core), Package(dependency), Package(plugin)], roots, false, false));
        Assert.StartsWith("Cyclic DLL dependency:", error.Message);
    }

    [Fact]
    public void ConflictingPinsAndUnapprovedAutomaticPrereleasesAreRejected() {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var newer = core with { Tag = "v2.0.0", Version = "2.0.0" };
        Assert.Throws<InvalidOperationException>(() => DllManager.Resolve([Package(core, newer)],
            [new ReleaseCoordinates("Chiv2-Community", "UnchainedPlugin", core.Tag!),
             new ReleaseCoordinates("Chiv2-Community", "UnchainedPlugin", newer.Tag!)], false, false));
        var prerelease = core with { Tag = "v3.0.0-rc.1", Version = "3.0.0-rc.1" };
        Assert.Throws<InvalidOperationException>(() => DllManager.Resolve([Package(prerelease)], [], false, false));
        Assert.Equal(prerelease, Assert.Single(DllManager.Resolve([Package(prerelease)], [], false, true)));
        Assert.Equal(prerelease, Assert.Single(DllManager.Resolve([Package(prerelease)],
            [new ReleaseCoordinates("Chiv2-Community", "UnchainedPlugin", prerelease.Tag!)], false, false)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SharedDependenciesUseAllRootRequirements(bool reverse, bool conflict) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var older = Release("org/dependency");
        var newer = older with { Tag = "v2.0.0", Version = "2.0.0" };
        var first = Release("org/first", dependencies: [new Dependency("https://github.com/org/dependency", conflict ? ">=2.0.0" : ">=1.0.0")]);
        var second = Release("org/second", dependencies: [new Dependency("https://github.com/org/dependency", "<2.0.0")]);
        ReleaseCoordinates[] roots = [new("org", "first", first.Tag!), new("org", "second", second.Tag!)];
        if (reverse) Array.Reverse(roots);
        DllCatalogEntry[] packages = [Package(core), Package(older, newer), Package(first), Package(second)];
        if (conflict) {
            var error = Assert.Throws<InvalidOperationException>(() => DllManager.Resolve(packages, roots, false, false));
            Assert.Equal("Conflicting DLL requirements: org/dependency", error.Message);
        }
        else Assert.Equal(reverse ? new[] { core, older, second, first } : new[] { core, older, first, second },
            DllManager.Resolve(packages, roots, false, false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ReselectionReplacesTransitiveRequirementsAndDropsAbandonedDependencies(bool reverse, bool constrainDependency) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var leaf = Release("org/leaf");
        var newerLeaf = leaf with { Tag = "v2.0.0", Version = "2.0.0" };
        var abandoned = Release("org/abandoned");
        var older = Release("org/dependency", dependencies: [new Dependency("https://github.com/org/leaf", "<2.0.0")]);
        var newer = older with {
            Tag = "v2.0.0",
            Version = "2.0.0",
            Info = older.Info! with {
                PluginDependencies = [
            new Dependency("https://github.com/org/leaf", ">=2.0.0"), new Dependency("https://github.com/org/abandoned", ">=1.0.0") ]
            }
        };
        var first = Release("org/first", dependencies: [new Dependency("https://github.com/org/dependency", ">=1.0.0")]);
        var second = Release("org/second", dependencies: constrainDependency
            ? [new Dependency("https://github.com/org/dependency", "<2.0.0"), new Dependency("https://github.com/org/leaf", "<2.0.0")]
            : [new Dependency("https://github.com/org/leaf", "<2.0.0")]);
        ReleaseCoordinates[] roots = [new("org", "first", first.Tag!), new("org", "second", second.Tag!)];
        if (reverse) Array.Reverse(roots);
        var expected = !reverse ? new[] { core, leaf, older, first, second }
            : constrainDependency ? new[] { core, leaf, older, second, first } : new[] { core, leaf, second, older, first };
        Assert.Equal(expected,
            DllManager.Resolve([Package(core), Package(older, newer), Package(leaf, newerLeaf), Package(abandoned), Package(first), Package(second)],
                roots, false, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LatestSharedDependencyUsesHighestCompatibleRelease(bool reverse) {
        var core = Release("Chiv2-Community/UnchainedPlugin");
        var oldest = Release("org/dependency");
        var compatible = oldest with { Tag = "v1.5.0", Version = "1.5.0" };
        var newest = oldest with { Tag = "v2.0.0", Version = "2.0.0" };
        var plugin = Release("org/plugin", dependencies: [new Dependency("https://github.com/org/dependency", "<2.0.0")]);
        ReleaseCoordinates[] roots = [new("org", "dependency", "latest"), new("org", "plugin", plugin.Tag!)];
        if (reverse) Array.Reverse(roots);
        Assert.Equal(new[] { core, compatible, plugin }, DllManager.Resolve(
            [Package(core), Package(oldest, newest, compatible), Package(plugin)], roots, false, false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnavailableDependenciesKeepSpecificErrors(bool missingPackage) {
        var core = Release("Chiv2-Community/UnchainedPlugin", dependencies: [new Dependency("https://github.com/org/dependency", ">=2.0.0")]);
        DllCatalogEntry[] packages = missingPackage ? [Package(core)] : [Package(core), Package(Release("org/dependency"))];
        var error = Assert.Throws<InvalidOperationException>(() => DllManager.Resolve(packages, [], false, false));
        Assert.Equal(missingPackage ? "DLL package not found: org/dependency"
            : "DLL release not found for launch target: org/dependency:>=2.0.0", error.Message);
    }

    [Theory]
    [InlineData("../x.dll")]
    [InlineData("..\\x.dll")]
    [InlineData("C:x.dll")]
    [InlineData("x?.dll")]
    [InlineData("x.exe")]
    public void UnsafeRegistryFileNamesAreRejected(string name) =>
        Assert.Throws<InvalidOperationException>(() => DllManager.SafeFileName(name));

}