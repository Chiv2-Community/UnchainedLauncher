using System.ComponentModel;
using System.Runtime.InteropServices;

namespace UnchainedLauncher.CLI.Launching.Proton;

internal sealed class ProtonOutputPipe : IDisposable {
    private readonly FileStream _writer;
    public FileStream Reader { get; }

    public ProtonOutputPipe(string path) {
        if (MkFifo(path, 0x180) != 0) // 0600
            throw new IOException("Could not create Proton output pipe.", new Win32Exception(Marshal.GetLastPInvokeError()));
        // O_RDWR opens without waiting for Wine and keeps the reader alive across retries.
        _writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        try { Reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, true); }
        catch { _writer.Dispose(); throw; }
    }

    internal void CloseWriter() => _writer.Dispose();

    public void Dispose() {
        _writer.Dispose();
        Reader.Dispose();
    }

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MkFifo(string path, uint mode);
}
