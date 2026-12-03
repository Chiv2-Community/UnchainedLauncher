using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.UnrealModScanner.JsonModels;

namespace UnchainedLauncher.Core.Tests.Unit.Services;

public class DependencyResolverTests {
    [Fact]
    public void UnmanagedDevelopmentModeSkipsOnlyAbsentPakToPakEdges() {
        var root = Pak("root", paks: [Dep("unmanaged", "^1.0.0")], dlls: [Dep("plugin", "^1.0.0")]);
        var plugin = Dll("plugin");
        var result = DependencyResolver.Resolve([root], [plugin], [Pin("root")], [],
            new(AutomaticallyEnablePakDependencies: false, AllowUnmanagedPakDependencies: true));
        Assert.Same(root, Assert.Single(result.Paks));
        Assert.Same(plugin, Assert.Single(result.Dlls));
        var requiredPak = plugin with { Info = plugin.Info! with { ModDependencies = [Dep("unmanaged", "^1.0.0")] } };
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([root], [requiredPak], [Pin("root")], [],
            new(AutomaticallyEnablePakDependencies: false, AllowUnmanagedPakDependencies: true)));
    }

    [Fact]
    public void UnmanagedDevelopmentModeStillRejectsConflictingManagedPakPins() {
        var root = Pak("root", paks: [Dep("dependency", "^2.0.0")]);
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([root, Pak("dependency")], [],
            [Pin("root"), Pin("dependency")], [], new(AllowUnmanagedPakDependencies: true)));
    }

    [Fact]
    public void EmptySelectionsDoNotImplicitlyEnableDefaults() {
        var result = DependencyResolver.Resolve([Pak("pak")], [Dll("dll")], [], [], new());
        Assert.Empty(result.Paks);
        Assert.Empty(result.Dlls);
    }

    [Fact]
    public void ResolvesPakToDllToPakToDllInOneGraph() {
        var first = Pak("first", dlls: [Dep("plugin", ">=1.0.0")]);
        var plugin = Dll("plugin", paks: [Dep("second", ">=1.0.0")]);
        var second = Pak("second", dlls: [Dep("leaf", ">=1.0.0")]);
        var leaf = Dll("leaf");
        var result = DependencyResolver.Resolve([first, second], [plugin, leaf],
            [Pin("first")], [], new());
        Assert.True(new[] { first, second }.ToHashSet().SetEquals(result.Paks));
        Assert.True(new[] { plugin, leaf }.ToHashSet().SetEquals(result.Dlls));
    }

    [Fact]
    public void MixedCycleResolvesWithoutRepeatedExpansion() {
        var pak = Pak("pak", dlls: [Dep("plugin", ">=1.0.0")]);
        var dll = Dll("plugin", paks: [Dep("pak", ">=1.0.0")]);
        var result = DependencyResolver.Resolve([pak], [dll], [Pin("pak")], [], new());
        Assert.Same(pak, Assert.Single(result.Paks));
        Assert.Same(dll, Assert.Single(result.Dlls));
    }

    [Fact]
    public void LaterDllRootCanReselectPakAndDiscardAbandonedDllDependencies() {
        var older = Pak("pak");
        var newer = Pak("pak", "2.0.0", dlls: [Dep("abandoned", ">=1.0.0")]);
        var first = Dll("first", paks: [Dep("pak", ">=1.0.0")]);
        var second = Dll("second", paks: [Dep("pak", "<2.0.0")]);
        var abandoned = Dll("abandoned");
        var result = DependencyResolver.Resolve([older, newer], [first, second, abandoned], [],
            [Pin("first"), Pin("second")], new());
        Assert.Same(older, Assert.Single(result.Paks));
        Assert.Equal(new[] { first, second }, result.Dlls);
    }

    [Fact]
    public void LaterPakRootCanReselectDllAndDiscardAbandonedPakDependencies() {
        var older = Dll("plugin");
        var newer = Dll("plugin", "2.0.0", paks: [Dep("abandoned", ">=1.0.0")]);
        var first = Pak("first", dlls: [Dep("plugin", ">=1.0.0")]);
        var second = Pak("second", dlls: [Dep("plugin", "<2.0.0")]);
        var abandoned = Pak("abandoned");
        var result = DependencyResolver.Resolve([first, second, abandoned], [older, newer],
            [Pin("first"), Pin("second")], [], new());
        Assert.Same(older, Assert.Single(result.Dlls));
        Assert.Equal(new[] { first, second }, result.Paks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PinsOfBothKindsAreHonoredRegardlessOfRootOrder(bool reverse) {
        var older = Pak("pak");
        var newer = Pak("pak", "2.0.0");
        var plugin = Dll("plugin", paks: [Dep("pak", ">=1.0.0")]);
        var other = Dll("other");
        ReleaseCoordinates[] roots = [Pin("plugin"), Pin("other")];
        if (reverse) Array.Reverse(roots);
        var result = DependencyResolver.Resolve([older, newer], [plugin, other], [Pin("pak", "v1.0.0")], roots, new());
        Assert.Same(older, Assert.Single(result.Paks));
        Assert.Contains(plugin, result.Dlls);
        Assert.Contains(other, result.Dlls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameRepositoryCanSupplyBothPackageKinds(bool conflict) {
        var pak = Pak("same", dlls: [Dep("same", conflict ? ">=2.0.0" : ">=1.0.0")]);
        var dll = Dll("same");
        if (conflict)
            Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [dll], [Pin("same")], [], new()));
        else {
            var result = DependencyResolver.Resolve([pak], [dll], [Pin("same")], [], new());
            Assert.Same(pak, Assert.Single(result.Paks));
            Assert.Same(dll, Assert.Single(result.Dlls));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledAutomaticEnablingRequiresExplicitDependencySelections(bool dllDependency) {
        var pak = Pak("pak", dlls: dllDependency ? [Dep("plugin", ">=1.0.0")] : []);
        var dll = Dll("plugin", paks: dllDependency ? [] : [Dep("pak", ">=1.0.0")]);
        var settings = new DependencyResolutionSettings(AutomaticallyEnablePakDependencies: false,
            AutomaticallyEnableDllDependencies: false);
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [dll],
            dllDependency ? [Pin("pak")] : [], dllDependency ? [] : [Pin("plugin")], settings));
        var result = DependencyResolver.Resolve([pak], [dll], [Pin("pak")], [Pin("plugin")], settings);
        Assert.Single(result.Paks);
        Assert.Single(result.Dlls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledAutomaticDownloadsAllowVerifiedLocalDependenciesOnly(bool dllDependency) {
        var pak = Pak("pak", dlls: dllDependency ? [Dep("plugin", ">=1.0.0")] : []);
        var dll = Dll("plugin", paks: dllDependency ? [] : [Dep("pak", ">=1.0.0")]);
        var settings = new DependencyResolutionSettings(AutomaticallyDownloadPakDependencies: false,
            AutomaticallyDownloadDllDependencies: false);
        ReleaseCoordinates[] pakRoots = dllDependency ? [Pin("pak")] : [];
        ReleaseCoordinates[] dllRoots = dllDependency ? [] : [Pin("plugin")];
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [dll], pakRoots, dllRoots, settings));
        var result = DependencyResolver.Resolve([pak], [dll], pakRoots, dllRoots, settings,
            available: new([Pin("pak", "v1.0.0")], [Pin("plugin", "v1.0.0")]));
        Assert.Single(result.Paks);
        Assert.Single(result.Dlls);
    }

    [Fact]
    public void ExactPinsRetainTagIdentityAndCanExplicitlySelectPrereleases() {
        var dll = Dll("plugin", "2.0.0-rc.1");
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([], [dll], [],
            [Pin("plugin", dll.Version)], new()));
        Assert.Same(dll, Assert.Single(DependencyResolver.Resolve([], [dll], [],
            [Pin("plugin", dll.Tag!)], new()).Dlls));
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([], [dll], [],
            [Pin("plugin", dll.Tag!), Pin("plugin", "v1.0.0")], new()));
    }

    [Fact]
    public void DownloadPolicyCanChooseAnOlderLocallyAvailableDependency() {
        var pak = Pak("pak", dlls: [Dep("plugin", ">=1.0.0")]);
        var older = Dll("plugin");
        var newer = Dll("plugin", "2.0.0");
        var result = DependencyResolver.Resolve([pak], [older, newer], [Pin("pak")], [],
            new(AutomaticallyDownloadDllDependencies: false),
            available: new([], [Pin("plugin", older.Tag!)]));
        Assert.Same(older, Assert.Single(result.Dlls));
    }

    [Fact]
    public void SameKindCycleCanBacktrackToAnAcyclicRelease() {
        var older = Dll("plugin");
        var cyclic = Dll("plugin", "2.0.0", dlls: [Dep("plugin", ">=1.0.0")]);
        Assert.Same(older, Assert.Single(DependencyResolver.Resolve([], [older, cyclic], [],
            [Pin("plugin")], new()).Dlls));
    }

    [Fact]
    public void PrereleaseAndTargetPoliciesApplyAcrossKinds() {
        var pak = Pak("pak", dlls: [Dep("plugin", ">=1.0.0")]);
        var unstable = Dll("plugin", "2.0.0-rc.1");
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [unstable], [Pin("pak")], [], new()));
        Assert.Same(unstable, Assert.Single(DependencyResolver.Resolve([pak], [unstable], [Pin("pak")], [],
            new(AllowUnstableDlls: true)).Dlls));
        var server = Dll("plugin") with { Info = Dll("plugin").Info! with { Target = "server" } };
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [server], [Pin("pak")], [], new()));
        Assert.Single(DependencyResolver.Resolve([pak], [server], [Pin("pak")], [], new(), server: true).Dlls);
    }

    [Fact]
    public void PakPrereleasesRequirePermissionUnlessExplicitlyPinned() {
        var pak = Pak("pak", "2.0.0-rc.1");
        var dll = Dll("plugin", paks: [Dep("pak", ">=1.0.0")]);
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [dll], [], [Pin("plugin")], new()));
        Assert.Same(pak, Assert.Single(DependencyResolver.Resolve([pak], [dll], [], [Pin("plugin")],
            new(AllowUnstablePaks: true)).Paks));
        Assert.Same(pak, Assert.Single(DependencyResolver.Resolve([pak], [dll], [Pin("pak", pak.Tag)],
            [Pin("plugin")], new()).Paks));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SameKindCyclesAreRejected(bool dllCycle) {
        var pak = Pak("pak", paks: [Dep("pak", ">=1.0.0")]);
        var dll = Dll("plugin", dlls: [Dep("plugin", ">=1.0.0")]);
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.Resolve([pak], [dll],
            dllCycle ? [] : [Pin("pak")], dllCycle ? [Pin("plugin")] : [], new()));
    }

    [Fact]
    public void CancellationIsHonoredBeforeResolving() {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => DependencyResolver.Resolve([], [], [], [], new(),
            cancellationToken: cancelled.Token));
    }

    private static ReleaseCoordinates Pin(string name, string version = "latest") => new("org", name, version);
    private static Dependency Dep(string name, string version) => new("https://github.com/org/" + name, version);
    private static Release Pak(string name, string version = "1.0.0", Dependency[]? paks = null, Dependency[]? dlls = null) =>
        new("v" + version, "hash", name + ".pak", DateTime.UnixEpoch,
            new ModInfo("https://github.com/org/" + name, name, "test", null, null, [], [],
                ModDependencies: paks?.ToList(), PluginDependencies: dlls?.ToList()),
            new AssetCollections([], [], [], [], []), null);
    private static DllRelease Dll(string name, string version = "1.0.0", Dependency[]? paks = null, Dependency[]? dlls = null) =>
        new("org", name, version, "https://example.test/plugin.dll", new string('a', 64), 3,
            new PluginInfo(name, "test", []) {
                RepoUrl = "https://github.com/org/" + name,
                Target = "shared",
                ModDependencies = paks,
                PluginDependencies = dlls
            }, "v" + version);
}