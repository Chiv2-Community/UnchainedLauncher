using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public sealed class LaunchDependenciesTests : IDisposable {
    private readonly DirectoryInfo _paks = Directory.CreateTempSubdirectory("pak-plan-");
    public void Dispose() => _paks.Delete(recursive: true);

    private static Release Release(string name, string tag = "v1.0.0", params Dependency[] dependencies) =>
        new(tag, "hash", "pak", DateTime.UnixEpoch,
            new($"https://github.com/org/{name}", name, "", null, null, [], [], dependencies.ToList(), PluginDependencies: []), new([], [], [], [], []), null);

    private static Dependency Requires(string name, string range = "*") => new($"https://github.com/org/{name}", range);

    private ModManager Manager(Release[] roots, params Release[] releases) =>
        new(new AggregateModRegistry(), new PakDir(_paks.FullName, []), roots.Select(ReleaseCoordinates.FromRelease),
            releases.GroupBy(ModIdentifier.FromRelease).Select(group => new Mod(group.First().Info, group.ToList())));

    private static ResolvedDependencies Resolve(ModManager manager, bool includeDependencies = true,
        IReadOnlyList<Release>? roots = null, CancellationToken cancellationToken = default, DllManager? plugins = null) =>
        LaunchDependencies.Resolve(manager, TestLaunch.Server with {
            EnabledDlls = plugins?.GetEnabledReleases(true)
                .Select(release => new ReleaseCoordinates(release.Organization, release.Name, release.Tag ?? release.Version)).ToArray() ?? [],
            Dependencies = new(AutomaticallyEnablePakDependencies: includeDependencies,
                AllowUnmanagedPakDependencies: !includeDependencies)
        }, plugins, roots, cancellationToken);

    [Fact]
    public void IntersectingRangesBacktrackAndKeepExplicitPinsAndExactEdges() {
        var leaf1 = Release("leaf");
        var leaf2 = Release("leaf", "v2.0.0");
        var left = Release("left", "v1.0.0", Requires("leaf", ">=1.0.0"));
        var right = Release("right", "v1.0.0", Requires("leaf", "<2.0.0"));
        var latest = Release("right", "v2.0.0", Requires("absent"));
        var manager = Manager([left, right], latest, leaf2, right, left, leaf1);
        var plan = Resolve(manager);
        Assert.Equal([leaf1, left, right], plan.Paks);
        Assert.Equal(plan.Paks, Resolve(manager).Paks);
        Assert.Equal([ReleaseCoordinates.FromRelease(left), ReleaseCoordinates.FromRelease(right)], manager.EnabledModReleaseCoordinates);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("range")]
    [InlineData("pin")]
    [InlineData("cycle")]
    [InlineData("self")]
    public void InvalidGraphsFailWithoutPublishingAPartialSnapshot(string graph) {
        var leaf = Release("leaf", "v2.0.0", graph == "cycle" ? [Requires("root")] : []);
        var root = Release("root", "v1.0.0", Requires(graph == "absent" ? "absent" : graph == "self" ? "root" : "leaf",
            graph is "range" or "pin" ? "<2.0.0" : "*"));
        var manager = Manager(graph == "pin" ? [root, leaf] : [root], root, leaf);
        Assert.Throws<InvalidOperationException>(() => Resolve(manager));
        Assert.Empty(((PakDir)manager.PakDir).ManagedPaks);
        root.Info.Dependencies!.Clear();
        Assert.NotEmpty(Resolve(manager).Paks);
    }

    [Fact]
    public async Task ResolutionReadsSelectionRefreshAndInPlaceDependencyChanges() {
        var leaf = Release("leaf");
        var root = Release("root");
        var manager = Manager([root], root, leaf);
        var first = Resolve(manager);
        Assert.Equal([root], first.Paks);
        Assert.Equal(first.Paks, Resolve(manager, roots: [root]).Paks);
        root.Info.Dependencies!.Add(Requires("leaf"));
        var changed = Resolve(manager);
        Assert.Equal([leaf, root], changed.Paks);
        manager.EnableModRelease(ReleaseCoordinates.FromRelease(leaf));
        Assert.Equal(changed.Paks, Resolve(manager).Paks);
        await manager.UpdateModsList();
        Assert.Throws<ArgumentException>(() => Resolve(manager));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DependencyFirstOrderPreservesExplicitRootPriority(bool reverse) {
        var leaf = Release("leaf");
        var a = Release("a", "v1.0.0", Requires("leaf"));
        var z = Release("z", "v1.0.0", Requires("leaf"));
        var manager = Manager(reverse ? [z, a] : [a, z], reverse ? [z, a, leaf] : [leaf, a, z]);
        Assert.Equal(reverse ? [leaf, z, a] : [leaf, a, z], Resolve(manager).Paks);
    }

    [Fact]
    public void ManualDependencyPolicyAllowsAbsentDevelopmentPakButValidatesSelectedVersionsAndCycles() {
        var root = Release("root", "v1.0.0", Requires("leaf", "<2.0.0"));
        var leaf = Release("leaf", "v2.0.0");
        var manager = Manager([root], root, leaf);
        Assert.Equal([root], Resolve(manager, false).Paks);
        manager.EnableModRelease(ReleaseCoordinates.FromRelease(leaf));
        Assert.Throws<InvalidOperationException>(() => Resolve(manager, false));
        root.Info.Dependencies!.Clear();
        root.Info.Dependencies.Add(Requires("root"));
        Assert.Throws<InvalidOperationException>(() => Resolve(manager, false));
    }

    [Fact]
    public void ManualPolicyDoesNotProbeUnselectedCorruptManagedDependencies() {
        var leaf = Release("leaf");
        var root = Release("root", "v1.0.0", Requires("leaf"));
        var path = Path.Combine(_paks.FullName, "leaf.pak");
        File.WriteAllText(path, "corrupt managed bytes");
        var manager = new ModManager(new AggregateModRegistry(),
            new PakDir(_paks.FullName, [new(ReleaseCoordinates.FromRelease(leaf), "leaf.pak", 0)]),
            [ReleaseCoordinates.FromRelease(root)], [new(root.Info, [root]), new(leaf.Info, [leaf])]);
        var options = TestLaunch.Server with {
            Dependencies = new(AutomaticallyEnablePakDependencies: false, AutomaticallyDownloadPakDependencies: false,
                AllowUnmanagedPakDependencies: true)
        };
        Assert.Equal([root], LaunchDependencies.Resolve(manager, options).Paks);
        Assert.Equal("corrupt managed bytes", File.ReadAllText(path));
    }

    [Fact]
    public void RepeatedResolutionHonorsCancellation() {
        var root = Release("root");
        var manager = Manager([root], root);
        Resolve(manager);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => Resolve(manager, cancellationToken: cancellation.Token));
    }

    [Fact]
    public void DependencyKindChangesCannotReuseAnOldClosure() {
        var leaf = Release("leaf");
        var root = Release("root", "v1.0.0", Requires("leaf"));
        var manager = Manager([root], root, leaf);
        var first = Resolve(manager);
        Assert.Equal([leaf, root], first.Paks);
        root.Info.Dependencies!.Clear();
        root.Info.PluginDependencies!.Add(Requires("leaf"));
        Assert.Throws<InvalidOperationException>(() => Resolve(manager));
        using var http = new HttpClient();
        var plugin = new DllRelease("org", "leaf", "1.0.0", "https://example.test/leaf.dll",
            new string('a', 64), 3, Tag: "v1.0.0");
        var plugins = DllManager.CreateForLaunch(Path.Combine(_paks.FullName, "Plugins"),
            [plugin], [plugin], http, () => []);
        var second = Resolve(manager, plugins: plugins);
        Assert.Equal([root], second.Paks);
    }

    [Fact]
    public async Task RevokedDllSelectionCannotDisappearFromResolution() {
        var root = Release("root");
        var manager = Manager([root], root);
        using var http = new HttpClient();
        var plugin = new DllRelease("org", "plugin", "1.0.0", "https://example.test/plugin.dll", new string('a', 64), 3);
        var plugins = DllManager.CreateForLaunch(Path.Combine(_paks.FullName, "Plugins"), [plugin], [plugin], http, () => []);
        Resolve(manager, plugins: plugins);
        await plugins.RefreshAsync();
        var error = Assert.Throws<InvalidOperationException>(() => Resolve(manager, plugins: plugins));
        Assert.Contains("no longer registered", error.Message);
        Assert.Empty(((PakDir)manager.PakDir).ManagedPaks);
    }

    [Fact]
    public void ReplacementReleaseWithSameCoordinatesCannotReuseOldMetadata() {
        var root = Release("root");
        var manager = Manager([root], root);
        var first = Resolve(manager);
        var replacement = root with { ReleaseHash = "new hash" };
        var second = Resolve(manager, roots: [replacement]);
        Assert.Same(root, Assert.Single(first.Paks));
        Assert.Same(replacement, Assert.Single(second.Paks));
    }
}