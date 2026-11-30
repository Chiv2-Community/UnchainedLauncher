using System.Diagnostics;
using System.Text.Json;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.CLI.Launching.Proton;

internal static class ProtonGameLauncher {
    internal static async Task<LaunchedGame> LaunchAsync(CliLaunchOptions options, LaunchOptions launch,
        IReadOnlyList<ProtonDll> dlls, CancellationToken token, Stream? output = null, Stream? error = null) {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Proton runs on Linux.");
        var runtime = options.Shared.Proton ?? throw new InvalidOperationException("Proton is not configured.");
        var directory = ProtonRuntime.CreatePrivateDirectory();
        var heartbeat = Path.Combine(directory, "heartbeat");
        var stopFile = Path.Combine(directory, "stop");
        var id = Guid.NewGuid().ToString("N");
        var server = options is ServerOptions;
        var resultPath = Path.Combine(directory, "exit-code");
        Process? supervisor = null;
        var pulseStop = new CancellationTokenSource();
        Task pulse = Task.CompletedTask;
        ServerOutput? streams = null;
        try {
            var files = new List<ProtonDll>();
            foreach (var dll in dlls)
                files.Add(dll with { Path = await runtime.WinePathAsync(dll.Path, true, token) });
            var executable = Path.Combine(options.Shared.Chivalry2Path, FilePaths.GameBinPath);
            var arguments = UnchainedChivalry2Launcher.BuildArguments(launch);
            if (EpicLaunchArguments.Required(options.Shared.Platform, options.GameArguments)) {
                var epic = await EpicLaunchArguments.AcquireAsync(options.Shared.Chivalry2Path, token);
                arguments += " " + string.Join(" ", epic.Select(ArgumentEscaper.Escape));
            }
            var request = new ProtonLaunchRequest(await runtime.WinePathAsync(executable, true, token),
                await runtime.WinePathAsync(Path.GetDirectoryName(executable)!, true, token),
                arguments, files, server);
            var requestPath = Path.Combine(directory, "request.json");
            await using (var stream = new FileStream(requestPath, new FileStreamOptions {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            })) await JsonSerializer.SerializeAsync(stream, request, cancellationToken: token);
            await File.WriteAllTextAsync(heartbeat, "", token);
            // The Steam.exe wrapper used by `run` discards inherited output handles (detached clients).
            // `runinprefix` keeps the native pipes connected to the helper for raw server output.
            var info = runtime.StartInfo([server ? "runinprefix" : "run", runtime.HelperPath, "launch",
                await runtime.WinePathAsync(requestPath, true, token)]);
            info.WorkingDirectory = options.Shared.Chivalry2Path;
            info.Environment["UNCHAINED_LAUNCH_ID"] = id;
            var redirect = server && (output != null || error != null);
            info.RedirectStandardOutput = info.RedirectStandardError = redirect;
            if (!server) {
                // A detached client must not keep the invoking pipeline open. No shell interpolation.
                info.ArgumentList.Insert(0, info.FileName);
                info.ArgumentList.Insert(0, "sh");
                info.ArgumentList.Insert(0, "exec \"$@\" >/dev/null 2>&1");
                info.ArgumentList.Insert(0, "-c");
                info.FileName = "/bin/sh";
            }
            supervisor = Process.Start(info) ?? throw new InvalidOperationException("Could not start Proton.");
            if (redirect) streams = new ServerOutput(supervisor.StandardOutput.BaseStream, supervisor.StandardError.BaseStream, output, error);
            if (server) pulse = PulseAsync();
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
            startup.CancelAfter(TimeSpan.FromMinutes(3));
            Process? game = null;
            while (!startup.IsCancellationRequested && !supervisor.HasExited) {
                if (File.Exists(Path.Combine(directory, "ready"))) {
                    game = FindGame(id);
                    if (game != null) break;
                }
                await Task.Delay(100, startup.Token);
            }
            startup.Token.ThrowIfCancellationRequested();
            if (game == null && !(server && File.Exists(resultPath))) throw new InvalidOperationException("Proton game startup or DLL injection failed.");
            var owned = supervisor;
            if (!server) {
                // The helper owns its private request files until the detached game exits.
                pulseStop.Dispose();
                return new LaunchedGame(owned, game);
            }
            var launched = new LaunchedGame(owned, game, async () => {
                RequestStop(stopFile);
                try { await owned.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException) {
                    if (game is { HasExited: false }) game.Kill(entireProcessTree: true);
                    if (!owned.HasExited) owned.Kill(entireProcessTree: true);
                }
            });
            launched.Completion = FinishAsync();
            return launched;

            async Task FinishAsync() {
                try {
                    await owned.WaitForExitAsync();
                    if (streams != null) await streams.FinishAsync();
                    // Unix process status alone truncates the Windows DWORD to eight bits.
                    if (File.Exists(resultPath)) launched.GameExitCode = unchecked((int)uint.Parse(await File.ReadAllTextAsync(resultPath)));
                }
                finally { await CleanupAsync(); }
            }

            async Task PulseAsync() {
                try {
                    while (!pulseStop.IsCancellationRequested) {
                        File.SetLastWriteTimeUtc(heartbeat, DateTime.UtcNow);
                        await Task.Delay(1000, pulseStop.Token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (IOException) { /* The helper can remove its IPC files after exiting. */ }
            }


        }
        catch {
            if (supervisor != null && !supervisor.HasExited) {
                RequestStop(stopFile);
                try { await supervisor.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (TimeoutException) {
                    using var failedGame = FindGame(id);
                    if (failedGame is { HasExited: false }) failedGame.Kill(entireProcessTree: true);
                    if (!supervisor.HasExited) supervisor.Kill(entireProcessTree: true);
                    await supervisor.WaitForExitAsync();
                }
            }
            try { if (streams != null) await streams.FinishAsync(); }
            finally { await CleanupAsync(); supervisor?.Dispose(); }
            throw;
        }

        async Task CleanupAsync() {
            streams?.Dispose();
            pulseStop.Cancel();
            await pulse;
            pulseStop.Dispose();
            ProtonRuntime.CleanupDirectory(directory);
        }
    }

    private static void RequestStop(string path) {
        try { File.WriteAllText(path, ""); }
        catch (DirectoryNotFoundException) { /* The helper already finished and removed its IPC directory. */ }
    }

    // Wine PIDs are not Unix PIDs. Match the unique inherited launch identity, not a process name alone.
    internal static Process? FindGame(string launchId, string procRoot = "/proc") {
        foreach (var directory in Directory.EnumerateDirectories(procRoot)) {
            if (!int.TryParse(Path.GetFileName(directory), out var pid)) continue;
            try {
                var environment = File.ReadAllText(Path.Combine(directory, "environ")).Split('\0');
                if (!environment.Contains("UNCHAINED_LAUNCH_ID=" + launchId, StringComparer.Ordinal)) continue;
                var command = File.ReadAllText(Path.Combine(directory, "cmdline")).Split('\0')[0];
                if (!Path.GetFileName(command.Replace('\\', '/')).Equals("Chivalry2-Win64-Shipping.exe", StringComparison.OrdinalIgnoreCase)) continue;
                var process = Process.GetProcessById(pid);
                if (!process.HasExited) return process;
                process.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        }
        return null;
    }
}
