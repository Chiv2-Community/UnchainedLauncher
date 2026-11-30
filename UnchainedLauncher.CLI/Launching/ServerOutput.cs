namespace UnchainedLauncher.CLI.Launching;

internal sealed class ServerOutput : IDisposable {
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _copies;

    internal ServerOutput(Stream stdout, Stream stderr, Stream? output, Stream? error) {
        _copies = Task.WhenAll(stdout.CopyToAsync(output ?? Console.OpenStandardOutput(), _stop.Token),
            stderr.CopyToAsync(error ?? Console.OpenStandardError(), _stop.Token));
    }

    internal async Task FinishAsync() {
        // EOF normally follows process exit. A descendant may still hold the writer.
        try { await _copies.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) {
            _stop.Cancel();
            try { await _copies; }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        }
    }

    public void Dispose() => _stop.Dispose();
}
