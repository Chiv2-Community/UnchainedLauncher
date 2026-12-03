using UnchainedLauncher.Core.Services.Processes.Chivalry;

namespace UnchainedLauncher.Core.Tests.Unit.Portable;

internal static class TestLaunch {
    public static LaunchOptions Server => new([], default, "", true, false, default,
        new ServerLaunchOptions(true, "test", "", false, default, "test", 7777, 15000, 27015, 9000,
            null, null, null, null, null, null, default, [], default, false, true, CensorArg.Standard));
}