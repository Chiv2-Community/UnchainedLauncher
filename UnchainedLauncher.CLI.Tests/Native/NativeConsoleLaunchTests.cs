using UnchainedLauncher.Core.Tests.Unit.Portable.Processes;
using LanguageExt;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;
using UnchainedLauncher.Core.Utilities;
using Xunit;
using Xunit.Abstractions;

namespace UnchainedLauncher.CLI.Tests.Native;

public sealed class NativeConsoleLaunchTests(ITestOutputHelper log) : NativeProbeFixture(log) {
    [Fact]
    public async Task CancelledPreparationClosesStdioWithoutWaitingForAChild() {
        Assert.False(Directory.Exists(_root));
        if (!OperatingSystem.IsWindows()) return;
        var options = new LaunchOptions([], Option<string>.None, "", false, false,
            Option<string>.None, Option<ServerLaunchOptions>.None);
        var preparer = Chivalry2LaunchPreparer.Create<LaunchOptions>(_ => Option<LaunchOptions>.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => NativeGameLauncher.LaunchAsync(Probe, _root,
            options, preparer, new ProbeInjector(Path.Combine(_root, "not-created")), forwardConsole: true).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(Directory.Exists(_root));
    }

    [Fact]
    public async Task AttachStdioCapturesBothStreamsThroughTheSuspendedLaunchWithoutIpc() {
        if (!OperatingSystem.IsWindows()) return;
        CreateRoot();
        var output = Path.Combine(_root, "std-probe.txt");
        var options = new LaunchOptions([], Option<string>.None,
            "--std-probe " + ArgumentEscaper.Escape(output), false, false, Option<string>.None, Option<ServerLaunchOptions>.None);
        var preparer = Chivalry2LaunchPreparer.Create<LaunchOptions>(value => Prelude.Some(value));
        var injector = new ProbeInjector(output);
        var stdout = new RawSink();
        var stderr = new RawSink();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var game = await NativeGameLauncher.LaunchAsync(Probe, _root, options, preparer,
            injector, forwardConsole: true, output: stdout, error: stderr);
        _probeId = game.Id;
        try {
            // Raw output: exact markers, no sanitization, no reformatting, no truncation, no synthetic lines.
            while (!stdout.Text.Contains("stdout marker 世界") || !stderr.Text.Contains("stderr marker")) {
                if (timeout.IsCancellationRequested)
                    throw new InvalidOperationException("Missing raw output: " + stdout.Text + " | " + stderr.Text);
                await Task.Delay(10);
            }
            Assert.Equal("\n\nstdout marker 世界", stdout.Text);
            Assert.Equal("{\"message\":\"stderr marker\"}", stderr.Text);
            Assert.True(injector.Called);
            using var ready = JsonDocument.Parse(await File.ReadAllTextAsync(output, timeout.Token));
            Assert.Equal(game.Id, ready.RootElement.GetProperty("ProcessId").GetInt32());
            Assert.Equal(Path.GetFullPath(Path.Combine(_root, FilePaths.BinDir)),
                ready.RootElement.GetProperty("WorkingDirectory").GetString());
            Assert.True(ready.RootElement.GetProperty("StandardInputEof").GetBoolean());
            Assert.False(game.HasExited);
        }
        finally {
            _stopState = $"before stop: Win64 holders={DirectoryHolders(Path.Combine(_root, FilePaths.BinDir))}";
            _log.WriteLine($"Probe PID={_probeId}; {_stopState}");
            if (!game.HasExited) await game.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            _stopState += $"; StopAsync completed; HasExited={game.HasExited}; ExitCode={game.ExitCode}; " +
                $"after stop: Win64 holders={DirectoryHolders(Path.Combine(_root, FilePaths.BinDir))}";
            _log.WriteLine(_stopState);
        }
        Assert.True(game.HasExited);
        game.Dispose();
    }

    private sealed class ProbeInjector(string output) : IProcessInjector {
        internal bool Called { get; private set; }
        public bool Inject(Process process) => Inject(process, false);
        public bool Inject(Process process, bool server) {
            Called = true;
            if (OperatingSystem.IsWindows()) Assert.False(File.Exists(output));
            return true;
        }
    }
}