using System.Text.Json;
using UnchainedLauncher.Core.Services.Dlls;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class PluginMetadataVersionTests {
    [Theory]
    [InlineData("1.2.3")]
    [InlineData("1.2.3-rc.1+build.2")]
    public void MetadataVersionSurvivesPackageAndCachedApprovalParsing(string version) {
        var release = DllTestData.Release("Org/Plugin", "v" + version);
        release = release with { Info = release.Info! with { Version = version } };
        var parsed = DllManager.ParsePackage(DllTestData.SerializePackage(release), release.Id);
        Assert.Equal(version, Assert.Single(DllManager.ParseCachedReleases(JsonSerializer.Serialize(parsed))).Info!.Version);
    }

    [Theory]
    [InlineData("v1.2.3+one")]
    [InlineData("1.2.3+two")]
    [InlineData("1.2.3-rc.1+one")]
    public void MetadataCannotOverrideReleaseVersion(string metadataVersion) {
        var release = DllTestData.Release("Org/Plugin", "v1.2.3+one");
        release = release with { Info = release.Info! with { Version = metadataVersion } };
        Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage(DllTestData.SerializePackage(release), release.Id));
        Assert.Throws<InvalidDataException>(() => DllManager.ParseCachedReleases(JsonSerializer.Serialize(new[] { release })));
    }
}
