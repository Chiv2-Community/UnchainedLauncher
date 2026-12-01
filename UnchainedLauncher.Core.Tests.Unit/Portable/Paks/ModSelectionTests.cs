using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public sealed class ModSelectionTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IdentifierAndReleaseSelectionHaveTheSameStateAndNotifications(bool byIdentifier) {
        var directory = Directory.CreateTempSubdirectory("mod-selection-");
        try {
            var older = new Release("v1.0.0", "hash", "mod.pak", DateTime.UnixEpoch,
                new("https://github.com/org/mod", "mod", "test", null, null, [], [], []), new([], [], [], [], []), null);
            var latest = older with { Tag = "v2.0.0" };
            var manager = new ModManager(new AggregateModRegistry(), new PakDir(directory.FullName, []), [],
                [new Mod(latest.Info, [older, latest])]);
            Assert.True(manager.EnableModRelease(ReleaseCoordinates.FromRelease(older)));
            var enabled = new List<(Release Release, string? Previous)>();
            var disabled = new List<Release>();
            manager.ModEnabled += (release, previous) => enabled.Add((release, previous));
            manager.ModDisabled += release => disabled.Add(release);
            var id = ModIdentifier.FromRelease(latest);
            var coordinates = ReleaseCoordinates.FromRelease(latest);
            bool Enable() => byIdentifier ? manager.EnableMod(id) : manager.EnableModRelease(coordinates);
            bool Disable() => byIdentifier ? manager.DisableMod(id) : manager.DisableModRelease(coordinates);

            Assert.True(Enable());
            Assert.Equal(coordinates, Assert.Single(manager.EnabledModReleaseCoordinates));
            Assert.Equal((latest, older.Tag), Assert.Single(enabled));
            Assert.Empty(disabled);
            Assert.False(Enable());
            Assert.Single(enabled);
            Assert.False(manager.DisableModRelease(ReleaseCoordinates.FromRelease(older)));
            Assert.True(Disable());
            Assert.Same(latest, Assert.Single(disabled));
            Assert.Empty(manager.EnabledModReleaseCoordinates);
            Assert.False(Disable());
            Assert.Single(disabled);
        }
        finally { directory.Delete(recursive: true); }
    }
}