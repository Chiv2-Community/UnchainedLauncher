using System.Text.Json;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Dlls;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class DependencyTypesTests {
    private static Release Pak(string name, params Dependency[] plugins) => new("v1.0.0", "hash", name + ".pak",
        DateTime.UnixEpoch, new ModInfo("https://github.com/Test/" + name, name, "Description", null, null, [], [],
            PluginDependencies: plugins.ToList()), null!, null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingSharedPluginFailsForEveryDependent(bool reverse) {
        var dependency = new Dependency("https://github.com/Test/Native", "^1.0.0");
        var alpha = Pak("Alpha", dependency, dependency);
        var beta = Pak("Beta", dependency);
        foreach (var paks in new[] { new[] { alpha }, new[] { beta }, reverse ? [beta, alpha] : new[] { alpha, beta } }) {
            var error = Assert.Throws<InvalidOperationException>(() => DependencyResolver.ResolveSelected(paks, []));
            Assert.Contains("Test/Native", error.Message);
        }
    }

    [Fact]
    public void CompatiblePluginsPassButPartialAndWrongVersionSelectionsFail() {
        var native = new DllRelease("Test", "Native", "1.5.0", "https://example.com/Native.dll", new string('a', 64), 1);
        var satisfied = Pak("Satisfied", new Dependency("https://github.com/Test/Native", "^1.0.0"));
        DependencyResolver.ResolveSelected([satisfied], [native]);
        var partial = Pak("Partial", satisfied.Info.EffectivePluginDependencies[0],
            new("https://github.com/Test/Other", "2.0.0"));
        var error = Assert.Throws<InvalidOperationException>(() => DependencyResolver.ResolveSelected([satisfied, partial], [native]));
        Assert.Contains("Test/Other", error.Message);
        Assert.Throws<InvalidOperationException>(() => DependencyResolver.ResolveSelected([satisfied], [native with { Version = "2.0.0" }]));
        DependencyResolver.ResolveSelected([Pak("NoPlugins")], []);
    }

    [Fact]
    public void LegacyModDependenciesAreReadAsModDependencies() {
        var json = """
            {"repo_url":"https://github.com/Test/Pak","name":"Pak","description":"Description",
             "authors":["Author"],"image_urls":[],
             "dependencies":[{"repo_url":"https://github.com/Test/OldPak","version":"1.0.0"}],
             "mod_dependencies":[{"repo_url":"https://github.com/Test/NewPak","version":"2.0.0"}],
             "plugin_dependencies":[{"repo_url":"https://github.com/Test/Native","version":"^1.0.0"}]}
            """;
        var info = JsonSerializer.Deserialize<ModInfo>(json)!;
        Assert.Equal(2, info.EffectiveModDependencies.Count);
        Assert.Equal("https://github.com/Test/Native", Assert.Single(info.EffectivePluginDependencies).RepoUrl);
        var restored = JsonSerializer.Deserialize<ModInfo>(JsonSerializer.Serialize(info))!;
        Assert.Equal(info.EffectiveModDependencies, restored.EffectiveModDependencies);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossDependenciesRequireCorrectSelectedTypesAndVersionsEvenInDevelopmentMode(bool development) {
        var dependency = new Dependency("https://github.com/Test/Native", ">=1.0.0,<2.0.0");
        var pak = Pak("Pak", dependency);
        var nativeInfo = new PluginInfo("Native", "Description", ["Author"], [],
            ModDependencies: [new("https://github.com/Test/Pak", "1.0.0")]);
        var native = new DllRelease("Test", "Native", "1.0.0", "https://example.com/Native.dll", new string('a', 64), 1, nativeInfo);
        void Resolve(Release[] paks, DllRelease[] dlls) =>
            DependencyResolver.ResolveSelected(paks, dlls, allowUnmanagedPakDependencies: development);
        Resolve([pak], [native]);
        Assert.Throws<InvalidOperationException>(() => Resolve([pak], []));
        Assert.Throws<InvalidOperationException>(() => Resolve([], [native]));
        Assert.Throws<InvalidOperationException>(() => Resolve([pak], [native with { Version = "2.0.0" }]));
        Assert.Throws<InvalidOperationException>(() => Resolve([pak with { Tag = "v2.0.0" }], [native]));
        Assert.Throws<InvalidOperationException>(() => Resolve([pak],
            [native with { Info = nativeInfo with { ModDependencies = [dependency] } }]));
    }

    [Fact]
    public void MissingPakRequirementFailsWithoutAutoSelectingAnything() {
        var first = new DllRelease("Test", "First", "1.0.0", "https://example.com/First.dll", new string('a', 64), 1,
            new PluginInfo("First", "Description", ["Author"], ModDependencies: [
                new("https://github.com/Test/Existing", "1.0.0"),
                new("https://github.com/Test/Missing", "2.0.0")]));
        var error = Assert.Throws<InvalidOperationException>(() =>
            DependencyResolver.ResolveSelected([Pak("Existing")], [first, first with { Name = "Second" }]));
        Assert.Contains("Test/Missing", error.Message);
        DependencyResolver.ResolveSelected([], [first with { Info = null }]);
    }
}