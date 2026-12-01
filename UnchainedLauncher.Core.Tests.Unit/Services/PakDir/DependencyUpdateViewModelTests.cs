using UnchainedLauncher.Core.Services;
using UnchainedLauncher.GUI.ViewModels;

namespace UnchainedLauncher.Core.Tests.Unit.Services.PakDir;

public sealed class DependencyUpdateViewModelTests {
    [Theory]
    [InlineData("", false)]
    [InlineData("https://example.test/release", true)]
    public void ReleaseInformationIsAvailableOnlyForKnownReleases(string url, bool available) {
        var row = new DependencyUpdateViewModel(
            new DependencyUpdate("mod.pak", null, "Unknown", url, "Unrecognized pak"));
        Assert.Equal(available, row.HasReleaseInformation);
        Assert.Equal(available, row.HyperlinkCommand.CanExecute(null));
    }
}