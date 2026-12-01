using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Launching;
using UnchainedLauncher.CLI.Terminal;
using UnchainedLauncher.Core.INIModels;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

namespace UnchainedLauncher.CLI.Tests;

internal static class IniTestPreparation {
    internal static void Apply(this IniOverrides ini, string directory, string? cacheDirectory = null) =>
        IniPreparation.Apply(ini.ToPreparation(directory, cacheDirectory));

    internal static LaunchOptions PrepareServer(ServerOptions server, string? directory = null) {
        var options = server.ToLaunchOptions();
        if (directory != null)
            options = options with {
                IniPreparations = options.IniPreparations.Select((plan, index) =>
                index == 0 ? plan with { Directory = directory } : plan).ToArray()
            };
        return new Chivalry2IniPreparer(new ConsoleDialogue()).PrepareAsync(options).GetAwaiter().GetResult();
    }

    internal static async Task PrepareMapsAsync(ServerOptions server, CancellationToken token) {
        await MapProfileIni.ConfigureAsync(server, token);
        var options = server.ToLaunchOptions() with { IniPreparations = server.MapIniPreparations };
        await new Chivalry2IniPreparer(new ConsoleDialogue()).PrepareAsync(options, token);
    }
}