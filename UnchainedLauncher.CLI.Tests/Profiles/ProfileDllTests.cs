using System.Security.Cryptography;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.CLI.Terminal;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using Xunit;
using static UnchainedLauncher.Core.Tests.Unit.Portable.Dlls.DllTestData;

namespace UnchainedLauncher.CLI.Tests.Profiles;

public sealed class ProfileDllTests {
    [Theory]
    [InlineData("client")]
    [InlineData("server")]
    public async Task ProfilesHaveIsolatedSelectionsAndShareImmutableLinuxDllCache(string command) {
        var root = Path.Combine(Path.GetTempPath(), "dll-instances-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var release = Release("Chiv2-Community/UnchainedPlugin") with { DllFileName = "UnchainedPlugin.dll" };
            var packagePath = Path.Combine(root, "registry", "dll_db", "packages", "Chiv2-Community");
            Directory.CreateDirectory(packagePath);
            File.WriteAllText(Path.Combine(packagePath, "UnchainedPlugin.json"), SerializePackage(release));
            var local = new LocalModRegistry(Path.Combine(root, "registry"));
            await SeedCommonPak(local, root);
            var registry = new AggregateModRegistry(local);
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
                Assert.False((await mods.UpdateModsList()).HasErrors);
                var launch = options.ToLaunchOptions();
                var inputs = await LaunchInputs.FromRequestAsync(mods, launch, options.InstancePaths.Plugins,
                    client: http, cacheDirectory: options.InstancePaths.DllCache);
                var prepared = await new Chivalry2ModsInstaller(mods, new ConsoleDialogue(), inputs.Dlls).PrepareAsync(inputs.Options);
                Assert.NotNull(prepared);
                var installed = Assert.Single(new DllInjector(prepared!.Dlls!).GetProtonDlls(command == "server")).Path;
                Assert.True(MatchesFile(installed, release));
                paths.Add(installed);
            }
            if (OperatingSystem.IsLinux()) Assert.Equal(paths[0], paths[1]); // Shared immutable cache, isolated selections.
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
            var local = new LocalModRegistry(Path.Combine(root, "registry"));
            await SeedCommonPak(local, root);
            var registry = new AggregateModRegistry(local);
            CliLaunchOptions Parse(params string[] extra) {
                var options = Parsed.Launch([command, "--chivalry2-path", root, "--platform", "Steam", .. extra]);
                options.Shared.Assets = new ProfileAssetPaths(options.Shared.SavedDirSuffix, root);
                return options;
            }
            string[] pin = ["--dll", "Chiv2-Community/UnchainedPlugin:v1.0.0"];
            var initial = Parse(pin);
            var mods = ServerLauncher.CreateModManager(initial, registry);
            Assert.False((await mods.UpdateModsList()).HasErrors);
            var downloads = new DownloadHandler([1, 2, 3]);
            using var client = new HttpClient(downloads);
            async Task<PreparedLaunch?> Prepare(CliLaunchOptions request) {
                var inputs = await LaunchInputs.FromRequestAsync(mods, request.ToLaunchOptions(), request.InstancePaths.Plugins,
                    client: client, cacheDirectory: request.InstancePaths.DllCache);
                return await new Chivalry2ModsInstaller(mods, new ConsoleDialogue(), inputs.Dlls).PrepareAsync(inputs.Options);
            }
            var prepared = await Prepare(initial);
            Assert.NotNull(prepared);
            var installed = Assert.Single(new DllInjector(prepared!.Dlls!).GetProtonDlls(command == "server")).Path;
            Assert.True(MatchesFile(installed, older));

            var unpinned = Parse("--no-plugin-update");
            Assert.False(unpinned.ToLaunchOptions().CheckForDependencyUpdates);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Prepare(unpinned));
            Assert.Contains("Automatic plugin downloads are disabled; missing registered DLL", error.Message);
            Assert.Contains("UnchainedPlugin:2.0.0", error.Message);
            Assert.True(MatchesFile(installed, older));

            if (!OperatingSystem.IsLinux()) File.Delete(installed);
            var pinned = Parse(["--no-plugin-update", .. pin]);
            Assert.NotNull(await Prepare(pinned));
            Assert.True(MatchesFile(installed, older));
            Assert.Equal(1, downloads.Requests);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task SeedCommonPak(LocalModRegistry registry, string root) {
        var source = Path.Combine(root, "fixture", "common.pak");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllBytesAsync(source, [5, 6, 7]);
        var release = new UnchainedLauncher.Core.JsonModels.ModMetadata.Release("v1.0.0",
            Convert.ToHexString(SHA512.HashData([5, 6, 7])).ToLowerInvariant(), "common.pak", DateTime.UnixEpoch,
            new ModInfo("https://github.com/Chiv2-Community/Unchained-Mods", "Unchained-Mods", "test", null, null, [], [], []),
            new AssetCollections([], [], [], [], []), null);
        await registry.AddRelease(release, source);
        var signature = Path.Combine(root, FilePaths.PakDir, "pakchunk0-WindowsNoEditor.sig");
        Directory.CreateDirectory(Path.GetDirectoryName(signature)!);
        await File.WriteAllTextAsync(signature, "signature");
    }
}