using System.Diagnostics;

namespace UnchainedLauncher.CLI.Launching;

public sealed class LaunchedGame(Process supervisor, Process? game = null, Func<Task>? stop = null) : IDisposable {
    public int Id => (game ?? supervisor).Id;
    public bool HasExited => supervisor.HasExited;
    public int ExitCode => GameExitCode ?? supervisor.ExitCode;
    internal int? GameExitCode { private get; set; }
    internal Task Completion { get; set; } = Task.CompletedTask;

    public async Task WaitForExitAsync(CancellationToken cancellationToken = default) {
        await supervisor.WaitForExitAsync(cancellationToken);
        await Completion.WaitAsync(cancellationToken);
    }

    public async Task StopAsync() {
        if (!HasExited) {
            if (stop != null) await stop();
            else try { supervisor.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (supervisor.HasExited) { }
        }
        await WaitForExitAsync();
    }

    public void Dispose() {
        if (game != supervisor) game?.Dispose();
        supervisor.Dispose();
    }
}
