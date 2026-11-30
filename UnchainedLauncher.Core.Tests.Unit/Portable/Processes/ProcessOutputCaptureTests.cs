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

public sealed class ProcessOutputCaptureTests(ITestOutputHelper log) : NativeProbeFixture(log) {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedLaunchClosesStdioAndExcludesUnrelatedHandles(bool throwDuringInjection) {
        if (!OperatingSystem.IsWindows()) return;
        CreateRoot();
        using var unrelated = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var capture = new ProcessOutputCapture();
        using var current = Process.GetCurrentProcess();
        var initialized = false;
        var inherited = false;
        var result = new ProcessLauncher(Probe, capture).Launch(_root, "unused", process => {
            initialized = true;
            inherited = DuplicateHandle(process.Handle, unrelated.ClientSafePipeHandle.DangerousGetHandle(),
                current.Handle, out var copy, 0, false, 2);
            if (inherited) CloseHandle(copy);
            if (throwDuringInjection) throw new InvalidOperationException("injection failed");
            return false;
        });
        Assert.True(initialized);
        Assert.False(inherited, "An unrelated inheritable handle leaked into the suspended child.");
        Assert.True(result.IsLeft);
        Assert.Equal(0, await capture.StandardOutput.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task DisposingSourceUnblocksAnIdleInheritedPipeRead() {
        if (!OperatingSystem.IsWindows()) return;
        CreateRoot();
        using var capture = new ProcessOutputCapture();
        var sink = new RawSink();
        using var stop = new CancellationTokenSource();
        var read = capture.StandardOutput.CopyToAsync(sink, stop.Token);
        using var process = new ProcessLauncher(Probe, capture).Launch(_root,
            "--std-probe " + ArgumentEscaper.Escape(Path.Combine(_root, "idle.txt")), _ => true)
            .Match(Left: error => throw error, Right: value => value);
        _probeId = process.Id;
        try {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!sink.Text.Contains("stdout marker 世界")) await Task.Delay(10, timeout.Token);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(process.HasExited);
        }
        finally {
            // This direct launch uses the fixture root, not the game's Win64 directory.
            _stopState = $"before kill: root holders={DirectoryHolders(_root)}";
            _log.WriteLine($"Probe PID={_probeId}; {_stopState}");
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(exitTimeout.Token);
            _stopState += $"; WaitForExitAsync completed; HasExited={process.HasExited}; ExitCode={process.ExitCode}; " +
                $"after exit: root holders={DirectoryHolders(_root)}";
            _log.WriteLine(_stopState);
        }
    }

    [Fact]
    public async Task SuspendedWindowsLaunchInheritsUnicodeParentEnvironment() {
        if (!OperatingSystem.IsWindows()) return;
        CreateRoot();
        var output = Path.Combine(_root, "unicode.json");
        var name = "UNCHAINED_ENV_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, "世界 = value");
        try {
            using var capture = new ProcessOutputCapture();
            IProcessLauncher launcher = new ProcessLauncher(Probe, capture);
            var arguments = "--environment-probe " + ArgumentEscaper.Escape(output) + " " + name + " SystemRoot PATH UNCHAINED_LAUNCH_ID";
            using var process = launcher.Launch(_root, arguments, _ => {
                Assert.False(File.Exists(output));
                return true;
            }).Match(Left: error => throw error, Right: process => process);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
            var values = JsonSerializer.Deserialize<Dictionary<string, string?>>(await File.ReadAllTextAsync(output, timeout.Token))!;
            Assert.Equal("世界 = value", values[name]);
            foreach (var key in new[] { "SystemRoot", "PATH", "UNCHAINED_LAUNCH_ID" })
                Assert.Equal(Environment.GetEnvironmentVariable(key), values[key]);
            Assert.Equal("世界 = value", Environment.GetEnvironmentVariable(name));
            Assert.Equal(0, await capture.StandardOutput.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess,
        out IntPtr target, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}