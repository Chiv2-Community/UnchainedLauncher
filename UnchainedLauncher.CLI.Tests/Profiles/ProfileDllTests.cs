using System.Security.Cryptography;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using Xunit;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.CLI.Tests.Profiles;

public sealed class ProfileDllTests {
    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public async Task ProfilesHaveSeparateInventoriesAndShareImmutableLinuxDllCache(string command) {
        var root = Path.Combine(Path.GetTempPath(), "dll-instances-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var packagePath = Path.Combine(root, "registry", "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(release));
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var globalPlugins = Path.Combine(root, FilePaths.PluginDir);
            Directory.CreateDirectory(globalPlugins);
            var loose = Path.Combine(globalPlugins, "user.dll");
            await File.WriteAllBytesAsync(loose, [9, 9, 9]);
            var paths = new List<string>();
            using var http = new HttpClient(new DownloadHandler([1, 2, 3]));
            foreach (var suffix in new[] { "One", "Two" }) {
                var options = Parsed.Launch([
                    command, "--chivalry2-path", root, "--platform", "Steam", "--saved-dir-suffix", suffix]);
                options.Shared.Assets = new ProfileAssetPaths(suffix, root);
                var mods = ServerLauncher.CreateModManager(options, registry);
                var preparer = DllLaunchPreparer.ForTargets(registry, mods, options.InstancePaths.Plugins,
                    client: http, cacheDirectory: options.InstancePaths.DllCache);
                var launch = options.ToLaunchOptions();
                var prepared = (await preparer.PrepareLaunch(launch)).IfNone(launch);
                Assert.NotNull(prepared.PreparedDlls);
                var installed = Assert.Single(new DllInjector(prepared.PreparedDlls!).GetProtonDlls(command == "server")).Path;
                Assert.True(MatchesFile(installed, release));
                Assert.True(File.Exists(Path.Combine(options.InstancePaths.Plugins, "dll_manager.json")));
                paths.Add(installed);
            }
            if (OperatingSystem.IsLinux()) Assert.Equal(paths[0], paths[1]); // Shared immutable cache, separate inventories.
            else Assert.NotEqual(paths[0], paths[1]);
            Assert.All(paths, path => Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path)));
            Assert.Equal([loose], Directory.GetFiles(globalPlugins, "*", SearchOption.AllDirectories));
            Assert.Equal(new byte[] { 9, 9, 9 }, await File.ReadAllBytesAsync(loose));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public async Task NoPluginUpdateStillSelectsLatestUnlessExplicitlyPinned(string command) {
        var root = Path.Combine(Path.GetTempPath(), "dll-no-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var older = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var newer = older with { Tag = "v2.0.0", Version = "2.0.0", Sha256 = Convert.ToHexString(SHA256.HashData(new byte[] { 4, 5, 6 })).ToLowerInvariant() };
            var packagePath = Path.Combine(root, "registry", "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(older, newer));
            var registry = new AggregateModRegistry(new LocalModRegistry(Path.Combine(root, "registry")));
            var mods = new ModManager(registry, new PakDir(Path.Combine(root, "paks"), []), []);
            CliLaunchOptions Parse(params string[] extra) {
                var options = Parsed.Launch([command, "--chivalry2-path", root, "--platform", "Steam", .. extra]);
                options.Shared.Assets = new ProfileAssetPaths(options.Shared.SavedDirSuffix, root);
                return options;
            }
            string[] pin = ["--dll", "Chiv2-Community/UnchainedPlugin:v1.0.0"];
            var initial = Parse(pin);
            var downloads = new DownloadHandler([1, 2, 3]);
            using var client = new HttpClient(downloads);
            var preparer = DllLaunchPreparer.ForTargets(registry, mods, initial.InstancePaths.Plugins,
                client: client, cacheDirectory: initial.InstancePaths.DllCache);
            var launch = initial.ToLaunchOptions();
            var prepared = (await preparer.PrepareLaunch(launch)).IfNone(launch);
            Assert.NotNull(prepared.PreparedDlls);
            var installed = Assert.Single(new DllInjector(prepared.PreparedDlls!).GetProtonDlls(command == "server")).Path;
            Assert.True(MatchesFile(installed, older));

            var unpinned = Parse("--no-plugin-update");
            Assert.False(unpinned.ToLaunchOptions().CheckForDependencyUpdates);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                preparer.PrepareLaunch(unpinned.ToLaunchOptions()));
            Assert.Contains("Automatic plugin downloads are disabled; missing registered DLL", error.Message);
            Assert.Contains("UnchainedPlugin:2.0.0", error.Message);
            Assert.True(MatchesFile(installed, older));

            if (!OperatingSystem.IsLinux()) File.Delete(installed);
            var pinned = Parse(["--no-plugin-update", .. pin]);
            Assert.True((await preparer.PrepareLaunch(pinned.ToLaunchOptions())).IsSome);
            Assert.True(MatchesFile(installed, older));
            Assert.Equal(1, downloads.Requests);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}