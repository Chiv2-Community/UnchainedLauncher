using System.IO.Pipes;
using UnchainedLauncher.CLI.Launching;
using Xunit;

namespace UnchainedLauncher.CLI.Tests.Terminal;

public class ServerOutputTests {
    [Fact]
    public async Task SupervisorExitDrainsTailWithoutWaitingForDescendantToClosePipe() {
        var name = Guid.NewGuid().ToString("N");
        using var reader = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var writer = new NamedPipeClientStream(".", name, PipeDirection.Out);
        var connected = reader.WaitForConnectionAsync();
        writer.Connect(5000);
        await connected;
        using var target = new MemoryStream();
        var stream = new ServerOutput(reader, Stream.Null, target, Stream.Null);
        var bytes = "unclosed pipe: 世界"u8.ToArray();
        await writer.WriteAsync(bytes);
        await stream.FinishAsync().WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal(bytes, target.ToArray());
    }
}