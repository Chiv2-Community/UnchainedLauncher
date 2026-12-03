using System.Text;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class AtomicFileTests : IDisposable {
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("atomic-file-");
    public void Dispose() => _root.Delete(true);

    [Fact]
    public void WritesUtf8WithoutBomAndReplacesRatherThanEditingLinkedBytes() {
        var source = Path.Combine(_root.FullName, "source");
        var destination = Path.Combine(_root.FullName, "settings.json");
        File.WriteAllText(source, "original");
        if (!AssetCacheFiles.TryCreateHardLink(destination, source)) File.Copy(source, destination);
        AtomicFile.WriteAllText(destination, "new settings ☃");
        Assert.Equal(Encoding.UTF8.GetBytes("new settings ☃"), File.ReadAllBytes(destination));
        Assert.Equal("original", File.ReadAllText(source));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void FailedPublicationCleansUpStagingFiles() {
        var destination = Directory.CreateDirectory(Path.Combine(_root.FullName, "blocked")).FullName;
        var error = Record.Exception(() => AtomicFile.WriteAllText(destination, "settings"));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.True(Directory.Exists(destination));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void SerializationFailurePreservesPreferencesAndDoesNotCreateDirectories() {
        var existing = Path.Combine(_root.FullName, "settings.json");
        File.WriteAllText(existing, "previous settings");
        var serializer = new Serializer<string>(_ => throw new InvalidOperationException("invalid settings"));
        Assert.Throws<InvalidOperationException>(() => serializer.SerializeFile(existing, "new"));
        Assert.Equal("previous settings", File.ReadAllText(existing));
        var missing = Path.Combine(_root.FullName, "missing");
        Assert.Throws<InvalidOperationException>(() => serializer.SerializeFile(Path.Combine(missing, "settings.json"), "new"));
        Assert.False(Directory.Exists(missing));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void NewUnixFilesArePrivateAndReplacementsPreserveExistingPermissions() {
        if (OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_root.FullName, "settings.json");
        AtomicFile.WriteAllText(path, "settings");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(path, mode);
        AtomicFile.WriteAllText(path, "new settings");
        Assert.Equal(mode, File.GetUnixFileMode(path));
    }

    [Fact]
    public async Task ConcurrentDefaultWritersPublishOneCompleteWinnerWithoutOverwritingIt() {
        var path = Path.Combine(_root.FullName, "defaults.yaml");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(index => Task.Run(() =>
            AtomicFile.TryCreateAllText(path, new string((char)('A' + index), 1024)))));
        Assert.Single(results.Where(created => created));
        var contents = File.ReadAllText(path);
        Assert.Equal(1024, contents.Length);
        Assert.Single(contents.Distinct());
        Assert.False(AtomicFile.TryCreateAllText(path, "replacement"));
        Assert.Equal(contents, File.ReadAllText(path));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }

    [Fact]
    public void WindowsPublicationNeverSetsUnixPermissions() {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_root.FullName, "settings.json");
        Assert.True(AtomicFile.TryCreateAllText(path, "defaults"));
        Assert.False(AtomicFile.TryCreateAllText(path, "ignored"));
        Assert.Equal("defaults", File.ReadAllText(path));
        AtomicFile.WriteAllText(path, "preferences");
        Assert.Equal("preferences", File.ReadAllText(path));
        AtomicFile.WriteAllBytes(path, [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.Empty(_root.GetFiles("*.tmp"));
    }
}