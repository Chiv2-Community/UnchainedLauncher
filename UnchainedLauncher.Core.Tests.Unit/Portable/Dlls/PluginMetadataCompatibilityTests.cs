using System.Text.Json;
using System.Text.Json.Nodes;
using UnchainedLauncher.Core.Services.Dlls;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

public sealed class PluginMetadataCompatibilityTests {
    [Fact]
    public void UnknownMetadataIsIgnoredInPackagesAndCachedApprovals() {
        var release = DllTestData.Release("Org/Plugin", "v1.2.3");
        var package = JsonNode.Parse(DllTestData.SerializePackage(release))!;
        package["future_package_field"] = true;
        package["latest_release_info"]!["version"] = "obsolete";
        var record = package["releases"]![0]!;
        record["future_release_field"] = 42;
        record["info"]!["version"] = "9.9.9";
        record["info"]!["future_metadata"] = new JsonObject();

        var parsed = Assert.Single(DllManager.ParsePackage(package.ToJsonString(), release.Id));
        Assert.Equal("1.2.3", parsed.Version);
        var cache = JsonSerializer.SerializeToNode(new[] { parsed })!;
        cache[0]!["future_cache_field"] = true;
        cache[0]!["info"]!["version"] = false;
        var cached = Assert.Single(DllManager.ParseCachedReleases(cache.ToJsonString()));
        Assert.Equal(parsed.Tag, cached.Tag);
        Assert.DoesNotContain("\"version\"", JsonSerializer.Serialize(cached.Info));

        record["hash"] = "invalid";
        Assert.Throws<InvalidDataException>(() => DllManager.ParsePackage(package.ToJsonString(), release.Id));
    }
}
