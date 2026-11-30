using UnchainedLauncher.Core.Utilities;
using Xunit;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Utilities;

public class MemoryProgressTests {
    [Fact]
    public async Task CoreProgressWorksWithoutAUiSynchronizationContext() {
        await Task.Run(() => {
            Assert.Null(SynchronizationContext.Current);
            var progress = new AccumulatedMemoryProgress();
            var child = new MemoryProgress("install", 25);
            progress.AlsoTrack(child);
            Assert.Single(progress.Progresses);
            Assert.Equal(25, progress.ProgressPercentage);
            child.Report(75);
            Assert.Equal(75, progress.ProgressPercentage);
        });
    }

    [Fact]
    public async Task ConsoleProgressSupportsConcurrentTrackingAndReports() {
        await Task.Run(() => {
            Assert.Null(SynchronizationContext.Current);
            var progress = new AccumulatedMemoryProgress();
            Parallel.For(0, 128, _ => {
                var child = new MemoryProgress();
                progress.AlsoTrack(child);
                for (var value = 1; value <= 100; value++) child.Report(value);
            });
            Assert.Equal(128, progress.Progresses.Count);
            Assert.Equal(100, progress.ProgressPercentage);
        });
    }
}