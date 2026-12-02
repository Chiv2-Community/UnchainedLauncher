using Moq;
using StructuredINI;
using UnchainedLauncher.Core.INIModels;
using UnchainedLauncher.Core.INIModels.Game;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class IniPreparationTests : IDisposable {
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("launch-ini-");
    public void Dispose() => root.Delete(true);
    private string DirectoryPath => Path.Combine(root.FullName, "Config");

    [Fact]
    public void MovingAProfilePreservesFilesAndMovingToItselfIsANoop() {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(Path.Combine(DirectoryPath, "custom.ini"), "user settings");
        IniPreparation.MoveProfile(DirectoryPath, DirectoryPath + Path.DirectorySeparatorChar);
        var destination = Path.Combine(root.FullName, "Other", "Config");
        IniPreparation.MoveProfile(DirectoryPath, destination);
        Assert.False(Directory.Exists(DirectoryPath));
        Assert.Equal("user settings", File.ReadAllText(Path.Combine(destination, "custom.ini")));
    }

    [Fact]
    public void ProfileMovesNeverReplaceExistingDestinations() {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(Path.Combine(DirectoryPath, "Game.ini"), "source");
        var destination = Directory.CreateDirectory(Path.Combine(root.FullName, "Other")).FullName;
        File.WriteAllText(Path.Combine(destination, "Game.ini"), "destination");
        Assert.Throws<IOException>(() => IniPreparation.MoveProfile(DirectoryPath, destination));
        Assert.Equal("source", File.ReadAllText(Path.Combine(DirectoryPath, "Game.ini")));
        Assert.Equal("destination", File.ReadAllText(Path.Combine(destination, "Game.ini")));
    }

    [Fact]
    public void MissingProfileMovesDoNotCreateDirectories() {
        var destination = Path.Combine(root.FullName, "Other", "Config");
        IniPreparation.MoveProfile(DirectoryPath, destination);
        Assert.False(Directory.Exists(Path.GetDirectoryName(destination)));
    }

    [Fact]
    public async Task DataOnlyOptionsDoNotWriteUntilThePreparerRunsAndPreserveUnrelatedValues() {
        var plan = IniPreparation.ServerDefaults(DirectoryPath);
        Assert.False(Directory.Exists(DirectoryPath));
        // The launch contract is serializable data, not a writer or callback.
        plan = JsonHelpers.Deserialize<IniPreparationOptions>(JsonHelpers.Serialize(plan)).Result!;
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "Game.ini");
        File.WriteAllText(path, "; user comment\n[/Script/TBL.TBLTitleScreen]\nbSavedHasAgreedToTOS=False\nNeighbor=keep\n[Other]\nUntouched=yes\n");
        var options = TestLaunch.Server with { IniPreparations = [plan] };
        var preparer = new Chivalry2IniPreparer(Mock.Of<IUserDialogueSpawner>());
        Assert.True((await preparer.PrepareLaunch(options)).IsSome);
        var first = File.ReadAllBytes(path);
        var text = File.ReadAllText(path);
        Assert.Contains("Neighbor=keep", text);
        Assert.Contains("Untouched=yes", text);
        Assert.Contains("; user comment", text);
        Assert.Contains("bSavedHasAgreedToTOS=True", text);
        Assert.Contains("FirstLoadCompleted=True", text);
        Assert.True((await preparer.PrepareLaunch(options)).IsSome);
        Assert.Equal(first, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(DirectoryPath, "*.tmp"));
    }

    [Fact]
    public async Task WriteFailureStopsTheChainAndDoesNotPublishEarlierStagedFiles() {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "Game.ini");
        File.WriteAllText(path, "original");
        var plan = IniPreparation.ServerDefaults(DirectoryPath);
        plan = plan with { Files = [.. plan.Files, new("Blocked.ini", plan.Files[0].Patch)] };
        Directory.CreateDirectory(Path.Combine(DirectoryPath, "Blocked.ini"));
        var dialogue = new Mock<IUserDialogueSpawner>();
        var started = false;
        IChivalry2LaunchPreparer<UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions> first = new Chivalry2IniPreparer(dialogue.Object);
        var chain = first.AndThen(Chivalry2LaunchPreparer.Create<UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions>(options => {
            started = true;
            return LanguageExt.Option<UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchOptions>.Some(options);
        }));
        Assert.True((await chain.PrepareLaunch(TestLaunch.Server with { IniPreparations = [plan] })).IsNone);
        Assert.False(started);
        Assert.Equal("original", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(DirectoryPath, "*.tmp"));
        dialogue.Verify(d => d.DisplayMessage(It.Is<string>(message => message.Contains("Launch cancelled"))), Times.Once);
    }

    [Fact]
    public void CancellationAndNoIniOptionsDoNotCreateDirectories() {
        IniPreparation.Prepare(TestLaunch.Server);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => IniPreparation.Prepare(
            TestLaunch.Server with { IniPreparations = [IniPreparation.ServerDefaults(DirectoryPath)] }, stop.Token));
        Assert.False(Directory.Exists(DirectoryPath));
    }

    [Theory]
    [InlineData("../escape.ini")]
    [InlineData("Game.ini/other.ini")]
    public void InvalidDestinationsAreRejectedBeforeWrites(string name) {
        var plan = IniPreparation.ServerDefaults(DirectoryPath);
        Assert.Throws<InvalidDataException>(() => IniPreparation.Apply(plan with {
            Files = [plan.Files[0] with { Name = name }]
        }));
        Assert.False(Directory.Exists(DirectoryPath));
    }

    [Theory]
    [InlineData("1", "Second")]
    [InlineData("-1", "First")]
    public void SavedRotationIsResolvedBeforeFinalArgumentsAndPublication(string saved, string expected) {
        Directory.CreateDirectory(DirectoryPath);
        File.WriteAllText(Path.Combine(DirectoryPath, "Game.ini"), "[/Script/TBL.TBLGameMode]\nMapListIndex=" + saved);
        var writer = new StructuredINIWriter();
        Assert.True(writer.BufferWrite(new TBLGameMode()));
        var plan = new IniPreparationOptions(DirectoryPath, [new("Game.ini", writer.ToDocument())],
            new(["First", "Second"], 0, true));
        var prepared = IniPreparation.Prepare(TestLaunch.Server with { IniPreparations = [plan] });
        Assert.Equal(expected, prepared.ServerLaunchOptions.Single().Map);
        Assert.Contains("MapListIndex=" + (expected == "First" ? "0" : "1"), File.ReadAllText(Path.Combine(DirectoryPath, "Game.ini")));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("-2")]
    [InlineData("9")]
    public void InvalidSavedRotationDoesNotWriteAnyProfile(string index) {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, "Game.ini");
        var original = "[/Script/TBL.TBLGameMode]\nMapListIndex=" + index;
        File.WriteAllText(path, original);
        var plan = IniPreparation.ServerDefaults(DirectoryPath) with { Rotation = new(["First"], 0, true) };
        var other = IniPreparation.ServerDefaults(Path.Combine(root.FullName, "Other"));
        Assert.Throws<ArgumentException>(() => IniPreparation.Prepare(TestLaunch.Server with { IniPreparations = [other, plan] }));
        Assert.Equal(original, File.ReadAllText(path));
        Assert.False(Directory.Exists(other.Directory));
    }

    [Fact]
    public void WritableRootsDetachFromImmutableSnapshotsAndOtherProfiles() {
        var cache = Path.Combine(root.FullName, "cache");
        byte[] content = System.Text.Encoding.UTF8.GetBytes("[Custom]\nValue=1\n");
        var file = new IniFilePreparation("Engine.ini", Content: content, CacheDirectory: cache);
        var layer = new IniPreparationOptions(DirectoryPath, [file], IsConfigRoot: false);
        IniPreparation.Apply(layer);
        var peer = layer with { Directory = Path.Combine(root.FullName, "Peer") };
        IniPreparation.Apply(peer);
        IniPreparation.Apply(layer with { IsConfigRoot = true });
        File.WriteAllText(Path.Combine(DirectoryPath, file.Name), "edited root");
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(peer.Directory, file.Name)));
        Assert.Equal(content, File.ReadAllBytes(Assert.Single(Directory.GetFiles(cache))));
    }

    [Fact]
    public void CorruptedCacheHitPreservesTheExistingProfile() {
        var cache = Path.Combine(root.FullName, "cache");
        var plan = new IniPreparationOptions(DirectoryPath, [new("Engine.ini", Content: [1, 2], CacheDirectory: cache)]);
        IniPreparation.Apply(plan);
        var cached = Assert.Single(Directory.GetFiles(cache));
        File.WriteAllBytes(cached, [2, 1]);
        var destination = Path.Combine(DirectoryPath, "Engine.ini");
        File.WriteAllText(destination, "existing settings");
        Assert.Throws<IOException>(() => IniPreparation.Apply(plan));
        Assert.Equal("existing settings", File.ReadAllText(destination));
        Assert.Equal(new byte[] { 2, 1 }, File.ReadAllBytes(cached));
        Assert.Empty(Directory.GetFiles(DirectoryPath, "*.tmp"));
    }

    [Fact]
    public void RootArrayCommandsAndImportedTriviaSurviveDataRoundTripsWithoutDuplicatingComments() {
        var writer = new StructuredINIWriter();
        writer.BufferDocumentTrivia("; imported\n[Custom]\n; keep comment\nOld=not-imported\n");
        writer.BufferSection("Custom", [
            new("!Names", "ClearArray"), new("+Names", "A"), new(".Names", "A"),
            new("+Names", "B"), new("-Names", "B")
        ]);
        var plan = new IniPreparationOptions(DirectoryPath, [new("Engine.ini", writer.ToDocument())]);
        plan = JsonHelpers.Deserialize<IniPreparationOptions>(JsonHelpers.Serialize(plan)).Result!;
        IniPreparation.Apply(plan);
        var path = Path.Combine(DirectoryPath, "Engine.ini");
        var first = File.ReadAllBytes(path);
        var text = File.ReadAllText(path);
        Assert.Equal(2, text.Split('\n').Count(line => line.TrimEnd('\r') == "Names=A"));
        Assert.DoesNotContain("Names=B", text);
        Assert.DoesNotContain("Old=", text);
        Assert.Contains("; imported", text);
        Assert.Contains("; keep comment", text);
        IniPreparation.Apply(plan);
        Assert.Equal(first, File.ReadAllBytes(path));
    }
}
