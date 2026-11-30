using System.IO.Pipes;

namespace UnchainedLauncher.Core.Services.Processes;

/// <summary>Redirected stdio for suspended Windows launches.</summary>
public sealed class ProcessOutputCapture : IDisposable {
    private readonly OutputPipe _stdout;
    private readonly OutputPipe _stderr;
    private readonly AnonymousPipeServerStream _stdin;
    private int _sealed;
    public Stream StandardOutput => _stdout.Reader;
    public Stream StandardError => _stderr.Reader;
    internal IntPtr[] InheritedHandles => [OutputHandle, ErrorHandle, InputHandle];
    internal IntPtr OutputHandle => _stdout.Writer.SafePipeHandle.DangerousGetHandle();
    internal IntPtr ErrorHandle => _stderr.Writer.SafePipeHandle.DangerousGetHandle();
    internal IntPtr InputHandle => _stdin.ClientSafePipeHandle.DangerousGetHandle();

    public ProcessOutputCapture() {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Suspended output capture requires Windows.");
        _stdout = new OutputPipe();
        try {
            _stderr = new OutputPipe();
            try { _stdin = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable); }
            catch { _stderr.Dispose(); throw; }
        }
        catch { _stdout.Dispose(); throw; }
    }

    internal void SealClientHandles() {
        if (Interlocked.Exchange(ref _sealed, 1) != 0) return;
        _stdout.Writer.Dispose();
        _stderr.Writer.Dispose();
        _stdin.DisposeLocalCopyOfClientHandle();
        _stdin.Dispose(); // EOF, not the launcher's keyboard input.
    }

    public void Dispose() {
        _stdout.Dispose();
        _stderr.Dispose();
        _stdin.Dispose();
    }

    // An overlapped read can be cancelled even if an idle descendant holds the write handle.
    private sealed class OutputPipe : IDisposable {
        internal NamedPipeServerStream Reader { get; }
        internal NamedPipeClientStream Writer { get; }

        internal OutputPipe() {
            var name = "unchained-" + Guid.NewGuid().ToString("N");
            Reader = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try {
                Writer = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.None,
                    System.Security.Principal.TokenImpersonationLevel.Anonymous, HandleInheritability.Inheritable);
                try { Writer.Connect(5000); Reader.WaitForConnection(); }
                catch { Writer.Dispose(); throw; }
            }
            catch { Reader.Dispose(); throw; }
        }

        public void Dispose() { Writer.Dispose(); Reader.Dispose(); }
    }
}
