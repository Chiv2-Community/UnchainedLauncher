using LanguageExt;
using UnchainedLauncher.Core.Services.Dlls;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.GUI.ViewModels;

namespace UnchainedLauncher.GUI.Tests.Unit;

public sealed class DllSelectionRefreshTests {

    [Theory]
    [InlineData("unchanged")]
    [InlineData("modified")]
    [InlineData("revoked")]
    public async Task ExistingCardAfterLaunchRefreshRequiresCurrentCompleteApproval(string change) {
        var directory = Path.Combine(Path.GetTempPath(), "dll-refresh-selection-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try {
            var release = new DllRelease("Chiv2-Community", "UnchainedPlugin", "1.0.0", "https://example.test/Core.dll",
                new string('a', 64), 123, new PluginInfo("Unchained Core Plugin", "test metadata", ["Author"], ImageUrls: ["https://example.test/image.png"]));
            var handler = new PackageRegistryFixture { Releases = [release] };
            using var http = new HttpClient(handler);
            var manager = new DllManager(Path.Combine(directory, "Plugins"), Path.Combine(directory, "state.json"), http);
            var dialogue = new RecordingDialogue(allowProgress: true);
            var vm = new DllManagerVM(manager, dialogue: dialogue);
            await vm.Refresh();
            Assert.Single(vm.Plugins).EnableOrDisable(); // Disable the initially enabled core plugin.
            var oldCard = Assert.Single(vm.Plugins);
            Assert.False(oldCard.IsEnabled);
            handler.Releases = change switch {
                "modified" => [release with { Info = release.Info! with { Description = "changed approval" } }],
                "revoked" => [],
                _ => handler.Releases
            };
            var paks = Directory.CreateDirectory(Path.Combine(directory, "paks")).FullName;
            var mods = new ModManager(new AggregateModRegistry(), new PakDir(paks, []), []);
            var preparer = new Chivalry2ModsInstaller(mods, dialogue, manager);
            var options = new LaunchOptions([], Option<string>.None, "", true, false, Option<string>.None, Option<ServerLaunchOptions>.None);
            options = await LaunchInputs.FromSavedAsync(mods, manager, new DevelopmentSettings(), dialogue, options);
            Assert.True((await preparer.PrepareLaunch(options)).IsSome);
            if (change != "revoked") Assert.NotSame(oldCard.AvailableVersions[0].Release, Assert.Single(manager.Releases));
            oldCard.EnableOrDisable();
            if (change == "unchanged") {
                Assert.True(oldCard.IsEnabled);
                Assert.Equal("1.0.0", manager.EnabledSelections[DllManager.DefaultPluginId]);
                Assert.Empty(dialogue.Messages);
            }
            else {
                Assert.False(oldCard.IsEnabled);
                Assert.Empty(manager.EnabledSelections);
                Assert.Contains("Unregistered", Assert.Single(dialogue.Messages));
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class DevelopmentSettings : IUnmanagedPakSettings {
        public bool AlwaysKeepUnmanagedPaks { get; set; }
        public bool AutomaticallyDownloadPakDependencies { get; set; }
    }
}