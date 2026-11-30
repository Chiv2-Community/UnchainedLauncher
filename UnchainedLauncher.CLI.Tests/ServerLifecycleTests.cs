using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using UnchainedLauncher.CLI.Launching;
using Xunit;

namespace UnchainedLauncher.CLI.Tests;

[Collection("Installation directory")]
public class ServerLifecycleTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitsForSupervisorWithoutQueryingOrPrintingStatus(bool cancel) {
        using var query = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)query.Client.LocalEndPoint!).Port;
        var options = Parsed.Launch(["server", "--chivalry2-path", ".", "--platform", "Steam",
            "--local-ip", "127.0.0.1", "--query-port", port.ToString()]);
        using var stop = new CancellationTokenSource();
        var info = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh") {
            UseShellExecute = false, RedirectStandardInput = true,
            ArgumentList = { OperatingSystem.IsWindows() ? "/c" : "-c",
                OperatingSystem.IsWindows() ? "set /p wait= & exit 229" : "read wait; exit 229" }
        };
        using var supervisor = Process.Start(info)!;
        using var child = Process.Start(info)!;
        child.StandardInput.Close();
        await child.WaitForExitAsync(); // Proton's game can exit before its supervisor.
        using var game = new LaunchedGame(supervisor, child);
        var original = Console.Out;
        using var output = new StringWriter();
        try {
            Console.SetOut(output);
            var running = Program.SuperviseAsync(options, game, stop);
            Assert.False(running.IsCompleted);
            if (cancel) stop.Cancel(); // The same token signalled by Console.CancelKeyPress.
            else supervisor.StandardInput.Close();
            Assert.Equal(cancel ? 0 : 229, await running.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(supervisor.HasExited);
            Assert.Equal(0, query.Available);
            Assert.Equal("", output.ToString());
        }
        finally {
            Console.SetOut(original);
            if (!supervisor.HasExited) { supervisor.Kill(true); await supervisor.WaitForExitAsync(); }
        }
    }
}
