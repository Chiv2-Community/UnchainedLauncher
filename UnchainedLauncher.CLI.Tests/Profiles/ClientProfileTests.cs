using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.Core.Services.Mods;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Profiles;

public sealed class ClientProfileTests {
    [Fact]
    public void DefaultClientUsesGuiSharedProfileWhileCliCanSelectAnother() {
        var client = Parsed.Launch(["client", "--chivalry2-path", ".", "--platform", "Steam"]);
        var separate = Parsed.Launch(["client", "--chivalry2-path", ".", "--platform", "Steam", "--saved-dir-suffix", "Another"]);
        Assert.Equal(ProfileAssetPaths.SharedSuffix, client.Shared.SavedDirSuffix);
        Assert.Equal(new ProfileAssetPaths(ProfileAssetPaths.SharedSuffix).Plugins, client.InstancePaths.Plugins);
        Assert.NotEqual(client.InstancePaths.Plugins, separate.InstancePaths.Plugins);
    }

}