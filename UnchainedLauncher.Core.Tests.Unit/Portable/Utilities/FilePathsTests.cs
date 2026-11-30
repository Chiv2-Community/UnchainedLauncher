using UnchainedLauncher.Core.Utilities;
using Xunit;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Utilities;

public sealed class FilePathsTests {
    [Fact]
    public void GameFilePathsUsePortableSeparators() {
        Assert.DoesNotContain('\\', FilePaths.GameBinPath);
        Assert.DoesNotContain('\\', FilePaths.PakDir);
    }

}