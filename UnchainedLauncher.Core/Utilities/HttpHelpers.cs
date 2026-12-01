using log4net;
using UnchainedLauncher.Core.Services;

namespace UnchainedLauncher.Core.Utilities;

public static class HttpHelpers {
    private static readonly ILog Logger = LogManager.GetLogger(nameof(HttpHelpers));
    private static readonly HttpClient HttpClient = new();

    private static async Task DownloadFileAsync(string url, string outputPath) {
        if (FileHelpers.IsFileLocked(outputPath)) {
            Logger.Info($"{outputPath} is locked, skipping download.");
            return;
        }
        var bytes = await HttpClient.GetByteArrayAsync(url);
        // A user lock created during download must also prevent publication.
        if (FileHelpers.IsFileLocked(outputPath)) {
            Logger.Info($"{outputPath} is locked, skipping publication.");
            return;
        }
        AtomicFile.WriteAllBytes(outputPath, bytes);
    }

    public static async Task<long> GetContentLengthAsync(string url) {
        try {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            return response.Content.Headers.ContentLength ?? 0L;
        }
        catch (Exception ex) {
            Logger.Error($"Error retrieving file size: {ex.Message}");
            return 0L;
        }
    }

    public static Task<Stream> GetByteContentsAsync(string url) {
        Logger.Debug($"Downloading file {url}");
        return HttpClient.GetStreamAsync(url);
    }

    public static Task<string> GetStringContentsAsync(string url) {
        Logger.Debug($"Fetching string contents from {url}");
        return HttpClient.GetStringAsync(url);
    }

    public static async Task<bool> DownloadReleaseTarget(ReleaseTarget download,
        Func<ReleaseAsset, string?> assetMapping, Func<string, Task>? logResult = null) {
        async Task Log(string message) {
            Logger.Info(message);
            if (logResult != null) await logResult(message);
        }
        var results = await Task.WhenAll(download.Assets.Select(async asset => {
            var destination = assetMapping(asset);
            if (destination == null) return true;
            try {
                await DownloadFileAsync(asset.DownloadUrl, destination);
                await Log($"Downloaded {asset.Name} to {destination}");
                return true;
            }
            catch (Exception error) {
                await Log($"Failed to download {asset.DownloadUrl} to {destination}: {error}");
                return false;
            }
        }));
        return results.All(success => success);
    }
}