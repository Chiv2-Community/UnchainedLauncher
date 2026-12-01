using System.Net;
using System.Security.Cryptography;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.CLI.Terminal;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.UnrealModScanner.JsonModels;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Launch;

public sealed class LaunchPreparationTests : IDisposable {
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "launch-preparation-" + Guid.NewGuid().ToString("N"));

    public LaunchPreparationTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProfilePreparationPreservesUnknownSignaturesAcrossLaunches(bool cancelDuringDllDownload) {
        var local = new LocalModRegistry(Path.Combine(_directory, "registry"));
        var source = Path.Combine(_directory, "payload.pak");
        File.WriteAllText(source, "payload");
        var hash = FileHelpers.Sha512(source).Match(value => value, error => throw new Exception(error.Message));
        foreach (var id in new[] { "Chiv2-Community/Unchained-Mods", "org/mod" }) {
            var release = new Release("v1.0.0", hash, "mod.pak", DateTime.UnixEpoch,
                new ModInfo("https://github.com/" + id, id.Split('/')[1], "test", null, null, [], [], []),
                new AssetCollections([], [], [], [], []), null);
            await local.AddRelease(release, source);
        }
        AddPlugin(local, "org/mod", ">=1.0.0");
        var request = Parsed.Launch(["client", "--chivalry2-path", _directory, "--platform", "Steam"]);
        request.Shared.Assets = new ProfileAssetPaths(request.Shared.SavedDirSuffix, _directory);
        var basePaks = Path.Combine(_directory, FilePaths.PakDir);
        Directory.CreateDirectory(basePaks);
        File.WriteAllText(Path.Combine(basePaks, "pakchunk0-WindowsNoEditor.sig"), "signature");
        var registry = new AggregateModRegistry(local);
        var manager = ServerLauncher.CreateModManager(request, registry);
        Assert.False((await manager.UpdateModsList()).HasErrors);
        var unknownSigs = new[] { "UserBackup.sig", "mod_1_P.sig" };
        foreach (var name in unknownSigs) File.WriteAllText(Path.Combine(manager.PakDir.DirPath, name), "unknown " + name);
        using var stop = new CancellationTokenSource();
        using var client = new HttpClient(new DownloadHandler(() => { if (cancelDuringDllDownload) stop.Cancel(); }));
        async Task<LanguageExt.Option<LaunchOptions>> Prepare() {
            var inputs = await LaunchInputs.FromRequestAsync(manager, request.ToLaunchOptions(), request.InstancePaths.Plugins,
                stop.Token, client, Path.Combine(_directory, "dll-cache"));
            var result = await new Chivalry2ModsInstaller(manager, new ConsoleDialogue(), inputs.Dlls)
                .PrepareAsync(inputs.Options, stop.Token);
            return result is null ? LanguageExt.Option<LaunchOptions>.None : result.Options;
        }
        if (cancelDuringDllDownload) {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Prepare);
            Assert.Empty(Directory.GetFiles(manager.PakDir.DirPath, "*.pak"));
            return;
        }
        ManagedPak[]? first = null;
        for (var i = 0; i < 2; i++) {
            Assert.True((await Prepare()).IsSome);
            var owned = Assert.IsType<PakDir>(manager.PakDir).ManagedPaks.ToArray();
            Assert.Equal("mod (1)_1_P.pak", Assert.Single(owned, pak => pak.Coordinates.ModuleName == "mod").PakFileName);
            if (first is not null) Assert.Equal(first, owned);
            first = owned;
            foreach (var pak in owned) Assert.Equal("signature", File.ReadAllText(Path.ChangeExtension(Path.Combine(manager.PakDir.DirPath, pak.PakFileName), ".sig")));
            foreach (var name in unknownSigs) Assert.Equal("unknown " + name, File.ReadAllText(Path.Combine(manager.PakDir.DirPath, name)));
        }
    }

    [Theory]
    [InlineData("client", true, false)]
    [InlineData("server", true, false)]
    [InlineData("client", true, true)]
    [InlineData("server", true, true)]
    [InlineData("client", false, false)]
    public async Task PreparationValidatesDllSelectedPakDependenciesBeforeInstalling(
        string command, bool hasTransitiveDependency, bool dependencyPublished) {
        var local = new LocalModRegistry(Path.Combine(_directory, "registry"));
        var source = Path.Combine(_directory, "payload.pak");
        File.WriteAllText(source, "pak payload");
        var hash = FileHelpers.Sha512(source).Match(value => value, error => throw new Exception(error.Message));
        Release Pak(string id, string tag, params Dependency[] dependencies) => new(tag, hash, "mod.pak",
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new ModInfo("https://github.com/" + id, id.Split('/')[1], "test", null, null, [], ["test"], dependencies.ToList()),
            new AssetCollections([], [], [], [], []), null);
        await local.AddRelease(Pak("Chiv2-Community/Unchained-Mods", "v1.0.0"), source);
        await local.AddRelease(Pak("org/required", "v1.0.0", hasTransitiveDependency
            ? [new Dependency("https://github.com/org/transitive", "*")] : []), source);
        // The older selected release must supply its own edges, not latest-release metadata.
        await local.AddRelease(Pak("org/required", "v2.0.0"), source);
        if (dependencyPublished) await local.AddRelease(Pak("org/transitive", "v1.0.0"), source);

        AddPlugin(local, "org/required", "<2.0.0");

        var request = Parsed.Launch([
            command, "--chivalry2-path", _directory, "--platform", "Steam",
            .. command == "server" ? new[] { "--local-ip", "127.0.0.1" } : []
        ]);
        var pakPath = Path.Combine(_directory, FilePaths.PakDir);
        request.Shared.Assets = new ProfileAssetPaths(request.Shared.SavedDirSuffix, _directory);
        Directory.CreateDirectory(pakPath);
        File.WriteAllText(Path.Combine(pakPath, "pakchunk0-WindowsNoEditor.sig"), "signature");
        var registry = new AggregateModRegistry(local);
        var manager = ServerLauncher.CreateModManager(request, registry);
        Assert.False((await manager.UpdateModsList()).HasErrors);
        Chivalry2ModsInstaller.ValidateReleases(manager, request.Shared.Core.EnabledReleases);
        Assert.Empty(manager.EnabledModReleaseCoordinates);

        using var client = new HttpClient(new DownloadHandler());
        var plugins = Path.Combine(_directory, "plugins");
        DllManager? dlls = null;
        using var diagnostics = new StringWriter();
        async Task<LanguageExt.Option<LaunchOptions>> Prepare() {
            var inputs = await LaunchInputs.FromRequestAsync(manager, request.ToLaunchOptions(), plugins,
                client: client, cacheDirectory: Path.Combine(_directory, "dll-cache"));
            var result = await new Chivalry2ModsInstaller(manager, new ConsoleDialogue(new StringReader(""), diagnostics, () => false), inputs.Dlls)
                .PrepareAsync(inputs.Options);
            dlls = result?.Dlls;
            return result is null ? LanguageExt.Option<LaunchOptions>.None : result.Options;
        }
        var cachePath = request.InstancePaths.ModMetadata;
        if (hasTransitiveDependency && !dependencyPublished) {
            Assert.True((await Prepare()).IsNone);
            Assert.Contains("Missing Pak dependency for launch target: org/transitive", diagnostics.ToString());
            Assert.Empty(Directory.GetFiles(request.InstancePaths.Paks, "*.pak"));
            Assert.Empty(((PakDir)new ModManagerCodec(registry).Deserialize(File.ReadAllText(cachePath)).Result!.PakDir).ManagedPaks);
        }
        else {
            var options = request.ToLaunchOptions();
            var prepared = (await Prepare()).IfNone(options);
            Assert.NotNull(dlls);
            Assert.True(File.Exists(cachePath));
            var paks = Directory.GetFiles(request.InstancePaths.Paks, "*.pak");
            Assert.Equal(hasTransitiveDependency ? 3 : 2, paks.Length);
            var plan = LaunchDependencies.Resolve(manager, prepared, dlls);
            Assert.Equal(hasTransitiveDependency ? new[] { "Unchained-Mods", "transitive", "required" }
                : new[] { "Unchained-Mods", "required" }, plan.Paks.Select(release => release.Info.RepoName));
            Assert.All(paks, pak => Assert.Equal("signature", File.ReadAllText(Path.ChangeExtension(pak, ".sig"))));
            // The injection boundary must not freeze the pre-install snapshot after metadata changes.
            plan.Paks.Last().Info.Dependencies!.Add(new Dependency("https://github.com/org/changed-before-resume", "*"));
            Assert.Contains("org/changed-before-resume", Assert.Throws<InvalidOperationException>(() =>
                new DllInjector(dlls!).GetProtonDlls(prepared.ServerLaunchOptions.IsSome)).Message);
            Assert.Equal(paks, Directory.GetFiles(request.InstancePaths.Paks, "*.pak"));
        }
        Assert.Equal(!hasTransitiveDependency || dependencyPublished, manager.EnabledModReleaseCoordinates.Any(coordinate =>
            coordinate.Org == "org" && coordinate.ModuleName == "required" && coordinate.Version == "v1.0.0"));
    }

    [Theory]
    [InlineData("cycle", true)]
    [InlineData("self", true)]
    [InlineData("acyclic", true)]
    [InlineData("cycle", false)]
    [InlineData("self", false)]
    [InlineData("acyclic", false)]
    public async Task DependencySortMustRetainEverySelectedReleaseBeforePakMutation(string graph, bool validateDirectly) {
        var local = new LocalModRegistry(Path.Combine(_directory, "registry"));
        var source = Path.Combine(_directory, "payload.pak");
        File.WriteAllText(source, "pak payload");
        var hash = FileHelpers.Sha512(source).Match(value => value, error => throw new Exception(error.Message));
        Release Pak(string id, params string[] dependencies) => new("v1.0.0", hash, "mod.pak",
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new ModInfo("https://github.com/" + id, id.Split('/')[1], "test", null, null, [], ["test"],
                dependencies.Select(dep => new Dependency("https://github.com/" + dep, "*")).ToList()),
            new AssetCollections([], [], [], [], []), null);
        await local.AddRelease(Pak("Chiv2-Community/Unchained-Mods"), source);
        await local.AddRelease(Pak("org/a", graph == "self" ? "org/a" : "org/b"), source);
        await local.AddRelease(Pak("org/b", graph == "cycle" ? ["org/a"] : []), source);
        AddPlugin(local, "org/a", ">=1.0.0");

        var request = Parsed.Launch(["client", "--chivalry2-path", _directory, "--platform", "Steam"]);
        request.Shared.Assets = new ProfileAssetPaths(request.Shared.SavedDirSuffix, _directory);
        var pakPath = Path.Combine(_directory, FilePaths.PakDir);
        Directory.CreateDirectory(pakPath);
        File.WriteAllText(Path.Combine(pakPath, "pakchunk0-WindowsNoEditor.sig"), "signature");
        var registry = new AggregateModRegistry(local);
        var manager = ServerLauncher.CreateModManager(request, registry);
        Assert.False((await manager.UpdateModsList()).HasErrors);
        var selected = new ReleaseCoordinates("org", "a", "v1.0.0");
        if (validateDirectly) {
            manager.EnableModRelease(selected);
            if (graph == "acyclic") Chivalry2ModsInstaller.ValidateReleases(manager, [selected]);
            else Assert.Contains("cycle", Assert.Throws<InvalidOperationException>(() =>
                LaunchDependencies.Resolve(manager, request.ToLaunchOptions())).Message);
            Assert.Empty(Directory.GetFiles(request.InstancePaths.Paks, "*.pak"));
            return;
        }
        Chivalry2ModsInstaller.ValidateReleases(manager, []);

        var unknown = Path.Combine(request.InstancePaths.Paks, "unknown.pak");
        File.WriteAllText(unknown, "preserve unknown bytes");
        using var client = new HttpClient(new DownloadHandler());
        using var diagnostics = new StringWriter();
        async Task<LanguageExt.Option<LaunchOptions>> Prepare() {
            var inputs = await LaunchInputs.FromRequestAsync(manager, request.ToLaunchOptions(), Path.Combine(_directory, "plugins"),
                client: client, cacheDirectory: Path.Combine(_directory, "dll-cache"));
            var result = await new Chivalry2ModsInstaller(manager,
                new ConsoleDialogue(new StringReader(""), diagnostics, () => false), inputs.Dlls).PrepareAsync(inputs.Options);
            return result is null ? LanguageExt.Option<LaunchOptions>.None : result.Options;
        }
        var cachePath = request.InstancePaths.ModMetadata;
        if (graph == "acyclic") {
            Assert.True((await Prepare()).IsSome);
            Assert.Equal(4, Directory.GetFiles(request.InstancePaths.Paks, "*.pak").Length);
        }
        else {
            Assert.True((await Prepare()).IsNone);
            Assert.Contains("cycle", diagnostics.ToString());
            Assert.Equal([unknown], Directory.GetFiles(request.InstancePaths.Paks, "*.pak"));
            Assert.Empty(((PakDir)new ModManagerCodec(registry).Deserialize(File.ReadAllText(cachePath)).Result!.PakDir).ManagedPaks);
        }
        Assert.Equal(graph == "acyclic", manager.EnabledModReleaseCoordinates.Contains(selected));
        Assert.Equal("preserve unknown bytes", File.ReadAllText(unknown));
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, false)]
    [InlineData(false, "v1.0.0", false)]
    [InlineData(true, "v1.0.0", false)]
    [InlineData(false, "v2.0.0", false)]
    [InlineData(true, "v2.0.0", false)]
    [InlineData(false, null, true)]
    [InlineData(true, null, true)]
    public async Task PreparationIntersectsDllPakRequirementsBeforeEnabling(
        bool reverse, string? selectedTag, bool incompatible) {
        var local = new LocalModRegistry(Path.Combine(_directory, "registry"));
        var source = Path.Combine(_directory, "payload.pak");
        File.WriteAllText(source, "pak payload");
        var hash = FileHelpers.Sha512(source).Match(value => value, error => throw new Exception(error.Message));
        Release Pak(string id, string tag) => new(tag, hash, "mod.pak",
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new ModInfo("https://github.com/" + id, id.Split('/')[1], "test", null, null, [], ["test"], []),
            new AssetCollections([], [], [], [], []), null);
        await local.AddRelease(Pak("Chiv2-Community/Unchained-Mods", "v1.0.0"), source);
        await local.AddRelease(Pak("org/independent", "v1.0.0"), source);
        foreach (var tag in new[] { "v1.0.0", "v1.5.0", "v2.0.0" })
            await local.AddRelease(Pak("org/shared", tag), source);
        AddPlugin(local, "org/independent", ">=1.0.0");
        AddPlugin(local, "org/shared", incompatible ? ">=2.0.0" : ">=1.0.0", "org/A");
        AddPlugin(local, "ORG/shared", "<2.0.0", "org/B");

        string[] requestedDlls = reverse ? ["org/B:v1.0.0", "org/A:v1.0.0"] : ["org/A:v1.0.0", "org/B:v1.0.0"];
        var request = Parsed.Launch([
            "client", "--chivalry2-path", _directory, "--platform", "Steam",
            "--dll", requestedDlls[0], requestedDlls[1],
            .. selectedTag is null ? Array.Empty<string>() : ["--mod", "org/shared:" + selectedTag]
        ]);
        request.Shared.Assets = new ProfileAssetPaths(request.Shared.SavedDirSuffix, _directory);
        var pakPath = Path.Combine(_directory, FilePaths.PakDir);
        Directory.CreateDirectory(pakPath);
        File.WriteAllText(Path.Combine(pakPath, "pakchunk0-WindowsNoEditor.sig"), "signature");
        var registry = new AggregateModRegistry(local);
        var manager = ServerLauncher.CreateModManager(request, registry);
        Assert.False((await manager.UpdateModsList()).HasErrors);
        Chivalry2ModsInstaller.ValidateReleases(manager, request.Shared.Core.EnabledReleases);
        var original = manager.EnabledModReleaseCoordinates.ToArray();
        Assert.Equal(2, request.Shared.Core.EnabledDlls.Count);
        using var client = new HttpClient(new DownloadHandler());
        var plugins = Path.Combine(_directory, "plugins");
        using var diagnostics = new StringWriter();
        async Task<LanguageExt.Option<LaunchOptions>> Prepare() {
            var inputs = await LaunchInputs.FromRequestAsync(manager, request.ToLaunchOptions(), plugins,
                client: client, cacheDirectory: Path.Combine(_directory, "dll-cache"));
            var result = await new Chivalry2ModsInstaller(manager, new ConsoleDialogue(new StringReader(""), diagnostics, () => false), inputs.Dlls)
                .PrepareAsync(inputs.Options);
            return result is null ? LanguageExt.Option<LaunchOptions>.None : result.Options;
        }
        var cachePath = request.InstancePaths.ModMetadata;

        if (incompatible || selectedTag == "v2.0.0") {
            Assert.True((await Prepare()).IsNone);
            Assert.Contains("Pak dependency", diagnostics.ToString());
            Assert.Contains("ORG/shared", diagnostics.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(original, manager.EnabledModReleaseCoordinates);
            Assert.Empty(Directory.GetFiles(request.InstancePaths.Paks, "*.pak"));
            var saved = new ModManagerCodec(registry).Deserialize(File.ReadAllText(cachePath)).Result!;
            Assert.Equal(original, saved.EnabledModReleaseCoordinates);
            Assert.Empty(Assert.IsType<PakDir>(saved.PakDir).ManagedPaks);
        }
        else {
            Assert.True((await Prepare()).IsSome);
            Assert.Contains(new ReleaseCoordinates("org", "shared", selectedTag ?? "v1.5.0"), manager.EnabledModReleaseCoordinates);
            Assert.Single(manager.EnabledModReleaseCoordinates.Where(c => c.ModuleName == "shared"));
            Assert.Equal(3, Directory.GetFiles(request.InstancePaths.Paks, "*.pak").Length);
            Assert.True(File.Exists(cachePath));
        }
    }

    private static void AddPlugin(LocalModRegistry local, string dependency, string version,
        string identifier = "Chiv2-Community/UnchainedPlugin") {
        var parts = identifier.Split('/');
        var dll = new PluginRelease("v1.0.0", Convert.ToHexString(SHA256.HashData([1, 2, 3])).ToLowerInvariant(),
            parts[1] + ".dll", "https://example.test/" + parts[1] + ".dll", 3,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new PluginInfo("core", "test", ["test"]) {
                RepoUrl = "https://github.com/" + identifier,
                ModDependencies = [new Dependency("https://github.com/" + dependency, version)]
            }, null);
        var packages = Path.Combine(local.RegistryPath, "dll_db", "packages", parts[0]);
        Directory.CreateDirectory(packages);
        File.WriteAllText(Path.Combine(packages, parts[1] + ".json"), JsonHelpers.Serialize(new PluginPackage(dll.Info!, [dll])));
    }

    private sealed class DownloadHandler(Action? onDownload = null) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            onDownload?.Invoke();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                RequestMessage = request,
                Content = new ByteArrayContent([1, 2, 3])
            });
        }
    }
}