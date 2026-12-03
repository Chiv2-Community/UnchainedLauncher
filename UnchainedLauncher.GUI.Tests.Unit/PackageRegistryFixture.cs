using System.Net;
using System.Text.Json;
using UnchainedLauncher.Core.Services.Dlls;

namespace UnchainedLauncher.GUI.Tests.Unit;

internal sealed class PackageRegistryFixture : HttpMessageHandler {
    public DllRelease[] Releases { get; set; } = [];
    public bool Fail { get; set; }
    public List<string> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Add(url);
        if (Fail) throw new HttpRequestException("Offline fixture");
        var packages = Releases.GroupBy(release => release.Id);
        string body;
        if (url == DllManager.DefaultPackageListUrl) body = string.Join("\n", packages.Select(package => package.Key));
        else {
            var package = packages.Single(p => url == $"{DllManager.DefaultDatabaseUrl}/packages/{p.Key}.json");
            var records = package.Select(r => new PluginRelease(r.Tag ?? r.Version, r.Sha256, r.EffectiveFileName,
                r.DownloadUrl, r.Size, r.ReleaseDate, r.Info, r.ReleaseNotesMarkdown)).ToArray();
            var latest = records.OrderByDescending(r => r.ReleaseDate).FirstOrDefault(r => r.Info != null)?.Info;
            if (latest == null) {
                latest = new PluginInfo(package.First().Name, "Fixture plugin", ["Author"]);
                records[0] = records[0] with { Info = latest };
            }
            body = JsonSerializer.Serialize(new PluginPackage(latest, records));
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(body) });
    }
}