using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Terminal;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

namespace UnchainedLauncher.CLI.Tests;

internal static class IniTestPreparation {
    internal static LaunchOptions PrepareServer(ServerOptions server, string? directory = null) {
        var options = server.ToLaunchOptions();
        if (directory != null)
            options = options with { IniPreparations = options.IniPreparations.Select(plan => plan with { Directory = directory }).ToArray() };
        return new Chivalry2IniPreparer(new ConsoleDialogue()).PrepareAsync(options).GetAwaiter().GetResult();
    }
}
