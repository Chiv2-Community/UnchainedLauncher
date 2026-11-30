using LanguageExt;
using System.Security.Cryptography;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Dependencies;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Dlls;

internal static class DllTestData {
    internal static IReadOnlyList<DllRelease> Resolve(IReadOnlyList<DllCatalogEntry> packages,
        IEnumerable<ReleaseCoordinates> requested, bool server, bool allowUnstable) {
        var roots = requested.ToList();
        if (!roots.Any(root => (root.Org + "/" + root.ModuleName).Equals(
            UnchainedLauncher.Core.Services.Dlls.DllManager.DefaultPluginId, StringComparison.OrdinalIgnoreCase)))
            roots.Insert(0, new("Chiv2-Community", "UnchainedPlugin", "latest"));
        return DependencyResolver.Resolve([], packages.SelectMany(package => package.Releases).ToArray(),
            [], roots, new(AllowUnstableDlls: allowUnstable), server).Dlls;
    }
    internal static DllRelease Release(string id, string version = "v1.0.0", string target = "shared", params Dependency[] dependencies) =>
        new(id.Split('/')[0], id.Split('/')[1], Semver.SemVersion.Parse(version, Semver.SemVersionStyles.AllowV).ToString(),
            "https://example.test/plugin.dll", Convert.ToHexString(SHA256.HashData([1, 2, 3])).ToLowerInvariant(), 3,
            new PluginInfo(id, "test", ["test"]) {
                RepoUrl = "https://github.com/" + id,
                Target = target,
                PluginDependencies = dependencies.ToList()
            }, version, DateTimeOffset.UtcNow, DllFileName: "Plugin.dll");
    internal static DllCatalogEntry Package(params DllRelease[] releases) => new(releases);
    internal static string SerializePackage(params DllRelease[] releases) => SerializePackage(Package(releases));
    internal static string SerializePackage(DllCatalogEntry package) => JsonHelpers.Serialize(new PluginPackage(
        package.LatestReleaseInfo!, package.Releases.Select(release => new PluginRelease(release.Tag ?? release.Version,
            release.Sha256, release.DllFileName, release.DownloadUrl, release.Size, release.ReleaseDate,
            release.Info, release.ReleaseNotesMarkdown)).ToArray()));
    internal static bool MatchesFile(string path, DllRelease release) {
        using var file = File.OpenRead(path);
        try { UnchainedLauncher.Core.Services.Dlls.DllManager.ValidateBytes(file, release); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static (DllRelease Historical, DllRelease Current, AggregateModRegistry Registry) HistoricalCatalog(string root, bool server) {
        var historical = Release("Chiv2-Community/UnchainedPlugin") with {
            Info = null,
            ReleaseDate = null,
            DllFileName = null
        };
        // Current metadata must not leak into a pinned historical release.
        var current = Release(historical.Id, "v2.0.0", server ? "client" : "server",
            new Dependency("https://github.com/org/missing", "1.0.0"));
        var directory = Path.Combine(root, "registry", "dll_db", "packages", historical.Organization);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, historical.Name + ".json"), SerializePackage(historical, current));
        var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
        return (historical, current, registry);
    }

    internal sealed class DownloadHandler(byte[] bytes, Action? onDownload = null) : HttpMessageHandler {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Requests++;
            onDownload?.Invoke();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(bytes) });
        }
    }
}