using System.Text;
using UnchainedLauncher.CLI.Launching;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Servers;

public class GroupOutputTests {
    [Fact]
    public async Task FragmentedConcurrentWritersPrintWholeLinesOnTheirOwnStreams() {
        var logs = new GroupOutput();
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        string[] ids = ["arena", "courtyard", "duel"];
        await Task.WhenAll(ids.Select(id => Task.Run(() => {
            using var output = logs.For(id, stdout, true, null);
            using var error = logs.For(id, stderr, true, null);
            var bytes = Encoding.UTF8.GetBytes("世界\r\n\ntail");
            foreach (var b in bytes) output.WriteByte(b);
            error.Write("error"u8);
        })));
        var lines = Encoding.UTF8.GetString(stdout.ToArray()).Split('\n');
        Assert.Equal(1 + 3 * ids.Length, lines.Length);
        foreach (var id in ids) {
            Assert.Equal(new[] { $"{id} | 世界\r", $"{id} | ", $"{id} | tail" }, lines.Where(line => line.StartsWith(id)));
            Assert.Contains($"{id} | error\n", Encoding.UTF8.GetString(stderr.ToArray()));
        }
    }

    [Fact]
    public void ColorIsStableAndAppliedOnlyToKeysOnEligibleDestinations() {
        static string Line(string id, bool redirected, string? noColor) {
            using var destination = new MemoryStream();
            using var writer = new GroupOutput().For(id, destination, redirected, noColor);
            writer.Write("log\n"u8);
            return Encoding.UTF8.GetString(destination.ToArray()); // Visible before EOF.
        }
        Assert.Equal("\x1b[34marena\x1b[0m | log\n", Line("arena", false, null));
        Assert.Equal("\x1b[33mcourtyard\x1b[0m | log\n", Line("courtyard", false, null));
        Assert.Equal("arena | log\n", Line("arena", true, null));
        Assert.Equal("arena | log\n", Line("arena", false, "1"));
    }
}
