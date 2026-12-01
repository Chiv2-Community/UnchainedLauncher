using Moq;
using System.Security.Cryptography;
using System.Text.Json;
using UnchainedLauncher.Core.JsonModels.ModMetadata;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

public sealed class ProfilePakConsentTests : IDisposable {
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("profile-pak-consent-");
    private string Config => Path.Combine(root.FullName, "inventory.json");
    private string Pak => Path.Combine(root.FullName, "manual.pak");
    private string Sig => Path.ChangeExtension(Pak, ".sig");
    public void Dispose() => root.Delete(true);
    private string Hash => Convert.ToHexString(SHA512.HashData(File.ReadAllBytes(Pak)));
    private Release Release => new("v1.0.0", Hash, "manual.pak", DateTime.UnixEpoch,
        new("https://github.com/org/manual", "manual", "", null, null, [], [], []), new([], [], [], [], []), null);

    private PakDir Load() {
        var metadata = File.Exists(Config)
            ? JsonSerializer.Deserialize<PakDirMetadata>(File.ReadAllText(Config))!
            : new PakDirMetadata(root.FullName, []);
        var paks = new PakDir(root.FullName, metadata.ManagedPaks, isolated: true, keptFiles: metadata.KeptFiles);
        paks.PendingPublications.AddRange(metadata.PendingPublications ?? []);
        new ModManagerPersistence(new ModManager(new AggregateModRegistry(), paks, []), Config);
        return paks;
    }

    private static Mock<IUserDialogueSpawner> Dialogue(UserDialogueChoice? choice = null) {
        var dialogue = new Mock<IUserDialogueSpawner>(MockBehavior.Strict);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => { });
        dialogue.Setup(d => d.DisplayMessage(It.IsAny<string>()));
        if (choice != null)
            dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel",
                It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(choice);
        return dialogue;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeepRemembersUnknownAndRecognizedFilesWithoutAddingRequestRoots(bool recognized) {
        File.WriteAllText(Pak, "original");
        var release = Release;
        var paks = Load();
        IReadOnlyList<Release>? roots = null;
        Assert.True(await paks.RecoverReleases([], recognized ? [release] : [], Dialogue(UserDialogueChoice.Yes).Object,
            resolvePlan: selected => roots = selected));
        Assert.Empty(roots!);
        Assert.Empty(paks.ManagedPaks);
        Assert.Equal(Hash, paks.Inventory.KeptFiles["manual.pak"]);
        // Applying an empty request must not delete a file the user just kept.
        await foreach (var _ in paks.InstallModSet([], LanguageExt.Option<AccumulatedMemoryProgress>.None)) { }
        Assert.True(File.Exists(Pak));
        var restarted = Load();
        Assert.True(await restarted.RecoverReleases([], recognized ? [release] : [], Dialogue().Object,
            resolvePlan: selected => selected));
        Assert.Equal(Hash, restarted.Inventory.KeptFiles["manual.pak"]);
        File.WriteAllText(Pak, "changed bytes");
        var before = File.ReadAllBytes(Config);
        Assert.False(await Load().RecoverReleases([], recognized ? [release] : [], Dialogue(UserDialogueChoice.Cancel).Object,
            resolvePlan: selected => selected));
        Assert.Equal(before, File.ReadAllBytes(Config));
        Assert.Equal("changed bytes", File.ReadAllText(Pak));
    }

    [Theory]
    [InlineData(UserDialogueChoice.No)]
    [InlineData(UserDialogueChoice.Cancel)]
    public async Task RemoveAndCancelApplyOnlyTheExplicitDecision(UserDialogueChoice choice) {
        File.WriteAllText(Pak, "payload");
        File.WriteAllText(Sig, "signature");
        var paks = Load();
        paks.Persistence!.Save();
        var before = File.ReadAllBytes(Config);
        Assert.Equal(choice == UserDialogueChoice.No,
            await paks.RecoverReleases([], [], Dialogue(choice).Object, resolvePlan: selected => selected));
        Assert.Equal(choice == UserDialogueChoice.Cancel, File.Exists(Pak));
        Assert.Equal(choice == UserDialogueChoice.Cancel, File.Exists(Sig));
        Assert.Empty(paks.ManagedPaks);
        Assert.Empty(paks.Inventory.KeptFiles);
        if (choice == UserDialogueChoice.Cancel) Assert.Equal(before, File.ReadAllBytes(Config));
        Assert.Equal(choice != UserDialogueChoice.Cancel,
            await Load().RecoverReleases([], [], Dialogue(choice == UserDialogueChoice.Cancel ? choice : null).Object,
                resolvePlan: selected => selected));
    }

    [Fact]
    public async Task KeepRetainsEachUnrequestedCopyEvenWhenItsBytesMatchAnOwnedPak() {
        File.WriteAllText(Pak, "payload");
        var owned = Path.Combine(root.FullName, "owned.pak");
        File.Copy(Pak, owned);
        File.WriteAllText(Sig, "user signature");
        File.WriteAllText(Path.ChangeExtension(owned, ".sig"), "owned signature");
        var release = Release;
        var record = new ManagedPak(ReleaseCoordinates.FromRelease(release), "owned.pak", 0);
        var paks = new PakDir(root.FullName, [record], isolated: true);
        new ModManagerPersistence(new ModManager(new AggregateModRegistry(), paks, []), Config);
        Assert.True(await paks.RecoverReleases([], [], Dialogue(UserDialogueChoice.Yes).Object,
            resolvePlan: selected => selected));
        Assert.Equal(record, Assert.Single(paks.ManagedPaks));
        Assert.Equal(Hash, paks.Inventory.KeptFiles["manual.pak"]);
        Assert.Equal("payload", File.ReadAllText(Pak));
        Assert.Equal("user signature", File.ReadAllText(Sig));
        Assert.True(await Load().RecoverReleases([], [], Dialogue().Object, resolvePlan: selected => selected));
        Assert.True(File.Exists(Pak));
        Assert.True(File.Exists(owned));
    }

    [Fact]
    public async Task PreviouslyKeptRecognizedFileCanBeAdoptedByAnExplicitRequestWithoutAnotherPrompt() {
        File.WriteAllText(Pak, "payload");
        var release = Release;
        Assert.True(await Load().RecoverReleases([], [release], Dialogue(UserDialogueChoice.Yes).Object,
            resolvePlan: selected => selected));
        var paks = Load();
        Assert.True(await paks.RecoverReleases([release], [release], Dialogue().Object, resolvePlan: selected => selected));
        Assert.Equal(ReleaseCoordinates.FromRelease(release), Assert.Single(paks.ManagedPaks).Coordinates);
        Assert.Empty(paks.Inventory.KeptFiles);
        Assert.Single(Load().ManagedPaks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidGraphDoesNotApplyKeepOrRemove(bool keep) {
        File.WriteAllText(Pak, "payload");
        var paks = Load();
        paks.Persistence!.Save();
        var before = File.ReadAllBytes(Config);
        Assert.False(await paks.RecoverReleases([], [], Dialogue(keep ? UserDialogueChoice.Yes : UserDialogueChoice.No).Object,
            resolvePlan: _ => throw new InvalidOperationException("Invalid graph")));
        Assert.Equal(before, File.ReadAllBytes(Config));
        Assert.Equal("payload", File.ReadAllText(Pak));
        Assert.Empty(paks.Inventory.KeptFiles);
    }

    [Fact]
    public void IsolatedPersistenceWritesOnlyInventoryAndDoesNotSaveSelectionsOrCatalogs() {
        File.WriteAllText(Pak, "payload");
        var release = Release;
        var coordinate = ReleaseCoordinates.FromRelease(release);
        var paks = new PakDir(root.FullName, [new(coordinate, "manual.pak", 0)], isolated: true,
            keptFiles: new Dictionary<string, string> { ["manual.pak"] = Hash });
        var manager = new ModManager(new AggregateModRegistry(), paks, [], [new(release.Info, [release])]);
        var persistence = new ModManagerPersistence(manager, Config);
        persistence.Save();
        var before = File.ReadAllBytes(Config);
        Assert.True(manager.EnableModRelease(coordinate));
        Assert.Equal(before, File.ReadAllBytes(Config));
        persistence.Save();
        using var saved = JsonDocument.Parse(File.ReadAllText(Config));
        Assert.False(saved.RootElement.TryGetProperty("EnabledModReleases", out _));
        Assert.False(saved.RootElement.TryGetProperty("CachedMods", out _));
        Assert.False(saved.RootElement.TryGetProperty("Kind", out _));
        Assert.Single(saved.RootElement.GetProperty("ManagedPaks").EnumerateArray());
        Assert.Equal(Hash, saved.RootElement.GetProperty("KeptFiles").GetProperty("manual.pak").GetString());
        Assert.Single(Load().ManagedPaks);
    }
}