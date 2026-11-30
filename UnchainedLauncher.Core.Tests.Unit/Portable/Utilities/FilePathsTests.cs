using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Utilities;

public sealed class FilePathsTests {
    [Fact]
    public void GameFilePathsUsePortableSeparators() {
        Assert.DoesNotContain('\\', FilePaths.GameBinPath);
        Assert.DoesNotContain('\\', FilePaths.PakDir);
    }

}