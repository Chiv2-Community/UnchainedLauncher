using UnchainedLauncher.CLI.Configuration;

namespace UnchainedLauncher.CLI.Launching;

internal static class ServerGroupRunner {
    internal static async Task<int> RunAsync(ServerGroupOptions group, CancellationTokenSource stop,
        Func<ServerOptions, CancellationToken, Task<LaunchedGame>>? launch = null) {
        using var stdout = Console.OpenStandardOutput();
        using var stderr = Console.OpenStandardError();
        var logs = new GroupOutput();
        var noColor = Environment.GetEnvironmentVariable("NO_COLOR");
        var leases = new List<IDisposable>();
        var processes = new List<LaunchedGame>();
        var waits = new List<Task>();
        try {
            foreach (var entry in group.Servers) leases.Add(entry.Options.InstancePaths.AcquireLease());
            // Core preparation changes CWD. Reserve all leases, then start one instance at a time.
            foreach (var entry in group.Servers) {
                stop.Token.ThrowIfCancellationRequested();
                var output = logs.For(entry.Id, stdout, Console.IsOutputRedirected, noColor);
                var error = logs.For(entry.Id, stderr, Console.IsErrorRedirected, noColor);
                LaunchedGame process;
                try {
                    process = launch != null ? await launch(entry.Options, stop.Token)
                        : await ServerLauncher.LaunchAsync(entry.Options, stop.Token, output, error);
                }
                catch { output.Dispose(); error.Dispose(); throw; }
                processes.Add(process);
                waits.Add(FinishAsync(process, output, error));
            }
            await Task.WhenAll(waits).WaitAsync(stop.Token);
            return processes.Select(process => process.ExitCode).FirstOrDefault(code => code != 0);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        finally {
            try {
                await Task.WhenAll(processes.Where(process => !process.HasExited).Select(process => process.StopAsync()));
                await Task.WhenAll(waits);
            }
            finally {
                foreach (var process in processes) process.Dispose();
                foreach (var lease in leases) lease.Dispose();
            }
        }
    }

    private static async Task FinishAsync(LaunchedGame process, Stream output, Stream error) {
        using (output)
        using (error) await process.WaitForExitAsync(CancellationToken.None);
    }
}
