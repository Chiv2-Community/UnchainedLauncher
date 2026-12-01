using LanguageExt;
using LanguageExt.Common;
using log4net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnchainedLauncher.Core.Utilities;
using static LanguageExt.Prelude;

namespace UnchainedLauncher.Core.Services.Mods;

// Published objects are immutable. Updates replace directory entries, never linked bytes.
public sealed class PakCache(string root) {
    public string Root { get; } = Path.GetFullPath(root);

    public bool Contains(string hash) {
        try { Validate(ObjectPath(hash), hash); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private string ObjectPath(string hash) {
        if (!Regex.IsMatch(hash, "\\A[a-fA-F0-9]{128}\\z"))
            throw new InvalidDataException("A SHA-512 release hash is required for cached paks.");
        return Path.Combine(Root, hash.ToLowerInvariant(), "mod.pak");
    }

    public EitherAsync<Error, Unit> Install(ModInstallRequest request, string destination,
        Option<IProgress<double>> progress, CancellationToken cancellationToken = default) => TryAsync(async () => {
            cancellationToken.ThrowIfCancellationRequested();
            var hash = request.Hash?.ToLowerInvariant() ?? "";
            var cached = ObjectPath(hash);
            var directory = Path.GetDirectoryName(cached)!;
            Directory.CreateDirectory(directory);
            using var lease = await AssetCacheFiles.LockAsync(Path.Combine(directory, ".lock"), cancellationToken);
            if (!File.Exists(cached)) {
                var temporary = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    var result = await request.Writer(temporary);
                    var writer = result.Match(Right: value => value, Left: error => throw error.ToException());
                    Either<Error, Unit> written;
                    using (writer.InputStream) {
                        written = await writer.WriteAsync(writer.Size > 0 ? progress : None, cancellationToken);
                    }
                    written.IfLeft(error => throw error.ToException());
                    // Existing registry writers use zero when HTTP size discovery is unavailable.
                    if (writer.Size > 0 && new FileInfo(temporary).Length != writer.Size)
                        throw new InvalidDataException("Pak download size differs from the reported size.");
                    Validate(temporary, hash);
                    AssetCacheFiles.MoveNew(temporary, cached);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            else Validate(cached, hash);
            cancellationToken.ThrowIfCancellationRequested();
            // Creating a hard link is already atomic and does not replace an existing name.
            // Renaming a staging link can fail on Windows while a peer has the pak open.
            if (AssetCacheFiles.TryCreateHardLink(destination, cached)) {
                ReportCompletion(progress);
                return Unit.Default;
            }
            var staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.Copy(cached, staging, overwrite: false);
                // Never overwrite an unmanaged file that appeared during preparation.
                AssetCacheFiles.MoveNew(staging, destination);
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
            ReportCompletion(progress);
            return Unit.Default;
        }).ToEither();

    private static void ReportCompletion(Option<IProgress<double>> progress) {
        // Publication has succeeded. An observer failure must not turn it into a
        // failed install and cause the caller to discard payload ownership.
        try { progress.IfSome(p => p.Report(100)); }
        catch (Exception ex) {
            LogManager.GetLogger(typeof(PakCache)).Warn("Pak installed, but completion progress notification failed.", ex);
        }
    }

    internal static void Validate(string path, string expected) {
        using var stream = File.OpenRead(path);
        if (!Convert.ToHexString(SHA512.HashData(stream)).Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Pak hash mismatch: {path}");
    }

}