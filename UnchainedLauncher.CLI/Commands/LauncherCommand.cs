namespace UnchainedLauncher.CLI.Commands;

internal abstract class LauncherCommand {
    internal abstract Task<int> RunAsync(CancellationTokenSource stop);
}