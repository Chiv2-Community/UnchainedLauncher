using System.Text;

namespace UnchainedLauncher.Core.Utilities;

public static class AtomicFile {
    public static void WriteAllText(string path, string contents) =>
        WriteAllBytes(path, Encoding.UTF8.GetBytes(contents));

    public static bool TryCreateAllText(string path, string contents) =>
        Publish(path, Encoding.UTF8.GetBytes(contents), overwrite: false);

    public static void WriteAllBytes(string path, ReadOnlySpan<byte> contents) =>
        Publish(path, contents, overwrite: true);

    private static bool Publish(string path, ReadOnlySpan<byte> contents, bool overwrite) {
        path = Path.GetFullPath(path);
        var existing = File.Exists(path);
        if (!overwrite && existing) return false;
        var mode = !OperatingSystem.IsWindows() && existing
            ? File.GetUnixFileMode(path) : UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temporary, new FileStreamOptions {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = OperatingSystem.IsWindows() ? null : mode
            })) {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows() && existing) File.SetUnixFileMode(temporary, mode);
            try {
                if (overwrite) File.Move(temporary, path, overwrite: true);
                else AssetCacheFiles.MoveNew(temporary, path);
            }
            catch (IOException) when (!overwrite && File.Exists(path)) { return false; }
            return true;
        }
        finally { File.Delete(temporary); }
    }
}