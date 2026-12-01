using Moq;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Mods.Registry;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class UnmanagedDllPreparerTests : IDisposable {
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("unmanaged-dll-");
    public void Dispose() => _root.Delete(true);

    private string Write(string name, string content = "dll bytes") {
        var path = Path.Combine(_root.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static Mock<IUserDialogueSpawner> Dialogue(UserDialogueChoice? choice, Action? onChoice = null) {
        var dialogue = new Mock<IUserDialogueSpawner>(MockBehavior.Strict);
        dialogue.Setup(d => d.DisplayUpdateMessage("Unmanaged DLLs detected", It.IsAny<string>(), "Keep", "Remove", "Cancel",
            It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(() => {
                onChoice?.Invoke();
                return choice;
            });
        return dialogue;
    }

    [Fact]
    public void SafeModeDoesNotPromptLoadOrRemoveUnmanagedDlls() {
        var path = Write("plugin.dll");
        var dialogue = new Mock<IUserDialogueSpawner>(MockBehavior.Strict);
        var preparer = new UnmanagedDllPreparer(_root.FullName, false, dialogue.Object);
        Assert.True(preparer.Prepare());
        Assert.Empty(new DllInjector(unmanagedDlls: preparer).GetProtonDlls());
        Assert.True(File.Exists(path));
        dialogue.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(UserDialogueChoice.Yes)]
    [InlineData(UserDialogueChoice.No)]
    [InlineData(UserDialogueChoice.Cancel)]
    [InlineData(null)]
    public void UnsafeModePromptsForNestedDllsAndHonorsConsent(UserDialogueChoice? choice) {
        var first = Write("nested/plugin.DLL");
        var second = Write("other.dll");
        var unrelated = Write("notes.txt");
        var dialogue = Dialogue(choice);
        var preparer = new UnmanagedDllPreparer(_root.FullName, true, dialogue.Object);
        Assert.Equal(choice is UserDialogueChoice.Yes or UserDialogueChoice.No, preparer.Prepare());
        Assert.Equal(choice != UserDialogueChoice.No, File.Exists(first));
        Assert.Equal(choice != UserDialogueChoice.No, File.Exists(second));
        Assert.True(File.Exists(unrelated));
        Assert.Equal(choice == UserDialogueChoice.Yes ? 2 : 0,
            new DllInjector(unmanagedDlls: preparer).GetProtonDlls().Count);
        dialogue.Verify(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel",
            It.Is<IEnumerable<DependencyUpdate>>(files => files.Count() == 2)), Times.Once);
    }

    [Fact]
    public void NewFilesAreNotImplicitlyApprovedAndChangedBytesFailLateValidation() {
        var path = Write("plugin.dll");
        var preparer = new UnmanagedDllPreparer(_root.FullName, true, Dialogue(UserDialogueChoice.Yes).Object);
        Assert.True(preparer.Prepare());
        Write("later.dll");
        var injector = new DllInjector(unmanagedDlls: preparer);
        Assert.Equal(path, Assert.Single(injector.GetProtonDlls()).Path);
        File.WriteAllText(path, "new bytes");
        Assert.Throws<InvalidDataException>(() => injector.GetProtonDlls());
    }

    [Theory]
    [InlineData(UserDialogueChoice.Yes)]
    [InlineData(UserDialogueChoice.No)]
    public void ChangedFilesDuringDialogueAreNeitherApprovedNorDeleted(UserDialogueChoice choice) {
        var path = Write("plugin.dll");
        var preparer = new UnmanagedDllPreparer(_root.FullName, true,
            Dialogue(choice, () => File.WriteAllText(path, "changed")).Object);
        Assert.Throws<InvalidDataException>(() => preparer.Prepare());
        Assert.Equal("changed", File.ReadAllText(path));
        Assert.Empty(new DllInjector(unmanagedDlls: preparer).GetProtonDlls());
    }

    [Fact]
    public void CancelAfterKeepClearsThePreviousLaunchApproval() {
        Write("plugin.dll");
        var choice = UserDialogueChoice.Yes;
        var dialogue = new Mock<IUserDialogueSpawner>();
        dialogue.Setup(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel",
            It.IsAny<IEnumerable<DependencyUpdate>>())).Returns(() => choice);
        var preparer = new UnmanagedDllPreparer(_root.FullName, true, dialogue.Object);
        Assert.True(preparer.Prepare());
        choice = UserDialogueChoice.Cancel;
        Assert.False(preparer.Prepare());
        Assert.Empty(new DllInjector(unmanagedDlls: preparer).GetProtonDlls());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PakKeepPolicyDoesNotAuthorizeOrSuppressDllConsent(bool unsafeDlls, bool keepPaks) {
        var dll = Write("plugin.dll");
        var dialogue = Dialogue(UserDialogueChoice.Cancel);
        dialogue.Setup(d => d.DisplayProgress(It.IsAny<MemoryProgress>())).Returns(() => () => { });
        var paks = new PakDir(Directory.CreateDirectory(Path.Combine(_root.FullName, "Paks")).FullName, []);
        var mods = new ModManager(new AggregateModRegistry(), paks, []);
        var preparer = new UnmanagedDllPreparer(_root.FullName, unsafeDlls, dialogue.Object);
        var installer = new Chivalry2ModsInstaller(mods, dialogue.Object, unmanagedDlls: preparer);
        var result = await installer.PrepareAsync(TestLaunch.Server with { KeepUnmanagedPaks = keepPaks });
        Assert.Equal(unsafeDlls, result == null);
        Assert.True(File.Exists(dll));
        dialogue.Verify(d => d.DisplayUpdateMessage(It.IsAny<string>(), It.IsAny<string>(), "Keep", "Remove", "Cancel",
            It.IsAny<IEnumerable<DependencyUpdate>>()), unsafeDlls ? Times.Once() : Times.Never());
    }
}
