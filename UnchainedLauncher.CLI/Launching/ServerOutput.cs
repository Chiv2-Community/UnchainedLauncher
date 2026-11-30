namespace UnchainedLauncher.CLI.Launching;

internal sealed class ServerOutput {
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _copies;

    internal ServerOutput(Stream stdout, Stream stderr, Stream? output, Stream? error) {
        _copies = Task.WhenAll(CopyAsync(stdout, output ?? Console.OpenStandardOutput()),
            CopyAsync(stderr, error ?? Console.OpenStandardError()));
    }

    internal Task FinishAsync() {
        _exited.TrySetResult();
        return _copies;
    }

    private async Task CopyAsync(Stream source, Stream destination) {
        // Bound only idle reads after exit: never cancel a write or discard a slow reader's tail.
        var buffer = new byte[16384];
        using var idle = new CancellationTokenSource();
        while (true) {
            var read = source.ReadAsync(buffer, idle.Token).AsTask();
            if (!read.IsCompleted && await Task.WhenAny(read, _exited.Task) != read)
                idle.CancelAfter(TimeSpan.FromSeconds(2));
            int count;
            try { count = await read; }
            catch (OperationCanceledException) when (idle.IsCancellationRequested) { return; }
            idle.CancelAfter(Timeout.Infinite);
            if (count == 0) return;
            await destination.WriteAsync(buffer.AsMemory(0, count));
        }
    }
}
