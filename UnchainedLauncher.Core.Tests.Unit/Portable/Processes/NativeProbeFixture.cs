using LanguageExt;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using Xunit;
using Xunit.Abstractions;

namespace UnchainedLauncher.Core.Tests.Unit.Portable.Processes;

public abstract class NativeProbeFixture : IDisposable {
    protected readonly string _root = Path.Combine(Path.GetTempPath(), "native-console-" + Guid.NewGuid().ToString("N"));
    private bool _rootCreated;
    protected int? _probeId;
    protected string _stopState = "not stopped";
    protected readonly ITestOutputHelper _log;
    protected static string Probe => Path.Combine(AppContext.BaseDirectory, "argument-probe",
        OperatingSystem.IsWindows() ? "ArgumentProbe.exe" : "ArgumentProbe");
    protected NativeProbeFixture(ITestOutputHelper log) {
        _log = log;
    }
    public void Dispose() {
        if (!_rootCreated) return;
        try {
            WaitForDeleteAccess(_root);
            WaitForDeleteAccess(Path.Combine(_root, FilePaths.BinDir));
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException error) {
            throw new IOException($"Fixture deletion failed. Probe PID={_probeId}; {_stopState}; " +
                $"testhost PID={Environment.ProcessId}, cwd={Environment.CurrentDirectory}; " +
                $"root holders: {DirectoryHolders(_root)}; " +
                $"Win64 holders: {DirectoryHolders(Path.Combine(_root, FilePaths.BinDir))}", error);
        }
    }

    protected void CreateRoot() {
        Directory.CreateDirectory(Path.Combine(_root, FilePaths.BinDir));
        _rootCreated = true;
    }

    // Thread-safe byte sink to verify raw (untransformed) output.
    protected sealed class RawSink : MemoryStream {
        public string Text { get { lock (this) return System.Text.Encoding.UTF8.GetString(ToArray()); } }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token = default) {
            lock (this) Write(bytes.Span);
            return ValueTask.CompletedTask;
        }
    }

    // A signaled process can still have a current-directory handle that denies DELETE.
    private static void WaitForDeleteAccess(string path) {
        const uint deleteAccess = 0x10000, shareReadWriteDelete = 7, openExisting = 3, backupSemantics = 0x02000000;
        const int sharingViolation = 32;
        var timeout = TimeSpan.FromSeconds(5);
        if (!SpinWait.SpinUntil(() => {
            using var directory = CreateFileW(path, deleteAccess, shareReadWriteDelete, IntPtr.Zero,
                openExisting, backupSemantics, IntPtr.Zero);
            if (!directory.IsInvalid) return true;
            var error = Marshal.GetLastWin32Error();
            if (error == sharingViolation) return false;
            throw new IOException($"Cannot open {path} for DELETE: Win32 {error}.");
        }, timeout)) {
            throw new IOException($"Timed out after {timeout} waiting for DELETE access to {path}: Win32 {sharingViolation}.");
        }
    }

    // Includes current-directory handles and this diagnostic query's own testhost handle.
    protected static string DirectoryHolders(string path) {
        if (!OperatingSystem.IsWindows()) return "Windows only";
        using var directory = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (directory.IsInvalid) return $"open failed: Win32 {Marshal.GetLastWin32Error()}";
        var buffer = Marshal.AllocHGlobal(65536);
        try {
            var status = NtQueryInformationFile(directory, out _, buffer, 65536, 47);
            if (status != 0) return $"query failed: NTSTATUS 0x{status:X8}";
            var count = Marshal.ReadInt32(buffer);
            if (count < 0 || count > (65536 - IntPtr.Size) / IntPtr.Size) return $"invalid count {count}";
            List<string> holders = [];
            for (var i = 0; i < count; i++) {
                var pid = checked((int)Marshal.ReadIntPtr(buffer, IntPtr.Size * (i + 1)));
                try {
                    using var process = Process.GetProcessById(pid);
                    holders.Add($"{pid}:{process.ProcessName}:exited={process.HasExited}");
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
                    holders.Add($"{pid}:{error.GetType().Name}");
                }
            }
            return holders.Count == 0 ? "none" : string.Join(", ", holders);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationFile(SafeFileHandle file, out IoStatusBlock ioStatus,
        IntPtr information, uint length, int informationClass);

}