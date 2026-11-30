using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

namespace UnchainedLauncher.CLI.Launching;

internal static class NativeGameLauncher {
    internal static async Task<LaunchedGame> LaunchAsync(string executable, string installationRoot,
        LaunchOptions options, IChivalry2LaunchPreparer<LaunchOptions> preparer,
        IProcessInjector injector, bool forwardConsole, Stream? output = null, Stream? error = null) {
        var capture = forwardConsole ? new ProcessOutputCapture() : null;
        var streams = capture == null ? null : new ServerOutput(capture.StandardOutput, capture.StandardError, output, error);
        try {
            var launcher = new UnchainedChivalry2Launcher(preparer,
                new ProcessLauncher(executable, capture), installationRoot, injector);
            var result = await launcher.Launch(options);
            var process = result.Match(Right: value => value,
                // LaunchFailed.Message contains raw authentication arguments.
                Left: failure => throw new InvalidOperationException("Game launch or DLL injection failed. Check the installation, plugin, and mod files.", failure));
            var game = new LaunchedGame(process);
            if (streams != null) game.Completion = FinishAsync();
            return game;

            async Task FinishAsync() {
                try { await process.WaitForExitAsync(); await streams!.FinishAsync(); }
                finally { streams!.Dispose(); capture!.Dispose(); }
            }
        }
        catch {
            capture?.Dispose();
            if (streams != null) {
                try { await streams.FinishAsync(); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
                finally { streams.Dispose(); }
            }
            throw;
        }
    }
}
