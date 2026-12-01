using System.CommandLine;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public sealed class UnsafeDllLoadingTests : IDisposable {
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dll-query-" + Guid.NewGuid().ToString("N"));
    public UnsafeDllLoadingTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void GuiPermissionIsRemovedFromGameArgumentsAndDoesNotConsumeAuthOrSeparatorTail() {
        string[] args = ["--startunchained", "-AUTH_PASSWORD=secret with spaces", UnsafeDllLoading.FlagName, "--", UnsafeDllLoading.FlagName];
        var parsed = UnsafeDllLoading.ParseGuiArguments(args);
        Assert.True(parsed.Enabled);
        Assert.Equal(new[] { "--startunchained", "-AUTH_PASSWORD=secret with spaces", "--", UnsafeDllLoading.FlagName }, parsed.RemainingArguments);
        var tailOnly = UnsafeDllLoading.ParseGuiArguments(["--", UnsafeDllLoading.FlagName]);
        Assert.False(tailOnly.Enabled);
        Assert.Equal(new[] { "--", UnsafeDllLoading.FlagName }, tailOnly.RemainingArguments);
    }

    [Fact]
    public void GuiUnsafeOptionIsHiddenAndResponseFilesCannotGrantPermission() {
        var root = new RootCommand();
        var flag = UnsafeDllLoading.CreateOption();
        root.Options.Add(flag);
        Assert.True(flag.Hidden);
        Assert.False(UnsafeDllLoading.ParseGuiArguments(["@not-a-permission-file", "--startunchained"]).Enabled);
        Assert.False(UnsafeDllLoading.ParseGuiArguments(["-AUTH_PASSWORD=" + UnsafeDllLoading.FlagName]).Enabled);
    }

    [Fact]
    public void UnsafeInjectionRequiresSeparateConsent() {
        var nested = Path.Combine(_directory, "nested");
        Directory.CreateDirectory(nested);
        foreach (var file in new[] { "UnchainedPlugin.dll", "Unexpected.dll", "not-a-dll.txt", "nested/Other.DLL" })
            File.WriteAllText(Path.Combine(_directory, file), "not executed");
        Assert.Empty(new DllInjector().GetDllPaths());
        var unmanaged = new UnmanagedDllPreparer(_directory, true, new InventoryDialogue(allowRecovery: true));
        var injector = new DllInjector(unmanagedDlls: unmanaged);
        Assert.Empty(injector.GetDllPaths());
        Assert.True(unmanaged.Prepare());
        Assert.Equal(3, injector.GetDllPaths().Count());
    }

    [Theory]
    [InlineData("--unsafe-very-dangerous-load-all-dlls=true")]
    [InlineData("--unsafe-very-dangerous-load-all-dlls=false")]
    public void GuiPermissionRejectsAssignedValues(string flag) =>
        Assert.Throws<ArgumentException>(() => UnsafeDllLoading.ParseGuiArguments([flag]));

    [Fact]
    public void GuiPermissionRejectsDuplicateFlags() =>
        Assert.Throws<ArgumentException>(() => UnsafeDllLoading.ParseGuiArguments([UnsafeDllLoading.FlagName, UnsafeDllLoading.FlagName]));
}
