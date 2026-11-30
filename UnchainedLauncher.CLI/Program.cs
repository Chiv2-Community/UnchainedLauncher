using UnchainedLauncher.CLI.Commands;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.CLI.Launching.Proton;

namespace UnchainedLauncher.CLI;

public static class Program {
    public static async Task<int> Main(string[] args) {
        LanguageExt.Either<string, LauncherCommand> parsed;
        try {
            parsed = CommandLineOptions.Parse(args);
        }
        catch (ArgumentException ex) {
            Console.Error.WriteLine(CommandLineOptions.HelpFor(args).TrimEnd());
            Console.Error.WriteLine();
            Console.Error.WriteLine(ex.Message.Trim());
            return 2;
        }
        return await parsed.Match(RunAsync, help => { Console.WriteLine(help); return Task.FromResult(0); });
    }

    internal static Task PrepareAsync(CliLaunchOptions launch, CancellationToken token) {
        if (launch.Shared.Dlls.Count > 0) {
            Console.Error.WriteLine("Resolving explicitly selected DLL releases from dll_db; native code will execute in the game.");
            Console.Error.WriteLine("Tracking: https://github.com/Chiv2-Community/UnchainedLauncher/issues/149");
        }
        if (launch.Shared.UnsafeLoadAllDlls)
            Console.Error.WriteLine("DANGER: explicitly enabled injection of ALL DLLs recursively in Plugins; arbitrary native code will execute in the game.");
        return ProtonRuntime.ConfigureAsync(launch, token);
    }

    private static async Task<int> RunAsync(LauncherCommand command) {
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += handler;
        try { return await command.RunAsync(stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        catch (Exception ex) {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    internal static async Task<int> SuperviseAsync(CliLaunchOptions options, LaunchedGame process, CancellationTokenSource stop) {
        if (options is ClientOptions) {
            // Match the GUI's client lifecycle: launch the game, then leave it
            // running independently. Only servers are owned by this console.
            Console.Error.WriteLine($"Client launched (PID {process.Id}).");
            return 0;
        }
        if (options is not ServerOptions) throw new ArgumentException("Expected a launch request.");
        try {
            await process.WaitForExitAsync(stop.Token);
            return stop.IsCancellationRequested ? 0 : process.ExitCode;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        finally {
            if (!process.HasExited) {
                Console.Error.WriteLine("Stopping server...");
                await process.StopAsync();
            }
        }
    }
}