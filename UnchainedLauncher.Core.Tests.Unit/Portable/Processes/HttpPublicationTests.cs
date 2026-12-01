using Semver;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class HttpPublicationTests : IDisposable {
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("http-publication-");
    public void Dispose() => _root.Delete(true);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DownloadsPublishOnlyCompleteResponsesAndRespectLateUserLocks(bool failure, bool lockDuringDownload) {
        var destination = Path.Combine(_root.FullName, "launcher.exe");
        File.WriteAllText(destination, "previous");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try {
            var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/launcher";
            var response = Task.Run(async () => {
                using var client = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
                if (lockDuringDownload) File.WriteAllText(destination + FileHelpers.UserLockSuffix, "");
                var status = failure ? "500 Internal Server Error" : "200 OK";
                var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 3\r\nConnection: close\r\n\r\nnew");
                await stream.WriteAsync(bytes);
            });
            var release = new ReleaseTarget(url, "", new SemVersion(1, 0, 0),
                [new("launcher", url)], DateTimeOffset.UnixEpoch, true, false);
            var result = await HttpHelpers.DownloadReleaseTarget(release, _ => destination);
            await response;
            Assert.Equal(!failure, result);
            Assert.Equal(failure || lockDuringDownload ? "previous" : "new", File.ReadAllText(destination));
            Assert.Empty(_root.GetFiles("*.tmp"));
        }
        finally { listener.Stop(); }
    }
}