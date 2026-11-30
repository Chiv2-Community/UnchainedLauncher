using System.Text;

namespace UnchainedLauncher.CLI.Launching;

// Each child stream owns only its current, incomplete line. All instances share a
// write lock because stdout and stderr can point at the same terminal or file.
internal sealed class GroupOutput {
    private readonly object _gate = new();
    internal Stream For(string id, Stream destination, bool redirected, string? noColor) {
        uint hash = 2166136261;
        foreach (var ch in id) hash = unchecked((hash ^ ch) * 16777619);
        var label = redirected || !string.IsNullOrEmpty(noColor) ? id : $"\x1b[{31 + (hash >> 16) % 6}m{id}\x1b[0m";
        return new LineStream(_gate, destination, Encoding.UTF8.GetBytes(label + " | "));
    }

    private sealed class LineStream(object gate, Stream target, byte[] prefix) : Stream {
        private readonly MemoryStream _pending = new();
        public override void Write(byte[] bytes, int offset, int count) => Write(bytes.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> bytes) {
            int end;
            while ((end = bytes.IndexOf((byte)'\n')) >= 0) {
                Emit(bytes[..(end + 1)]);
                bytes = bytes[(end + 1)..];
            }
            _pending.Write(bytes);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            Write(bytes.Span);
            return ValueTask.CompletedTask;
        }

        private void Emit(ReadOnlySpan<byte> rest) {
            lock (gate) {
                target.Write(prefix);
                target.Write(_pending.GetBuffer().AsSpan(0, (int)_pending.Length));
                target.Write(rest);
                target.Flush();
            }
            _pending.SetLength(0);
        }

        protected override void Dispose(bool disposing) {
            if (disposing && _pending.CanWrite) {
                // Terminate an EOF fragment before the next instance prints its prefix.
                if (_pending.Length != 0) Emit("\n"u8);
                _pending.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => _pending.CanWrite;
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] bytes, int offset, int count) => throw new NotSupportedException();
    }
}
