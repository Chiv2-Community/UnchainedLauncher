using CommandLine;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Mods;

namespace UnchainedLauncher.CLI.Commands;

[Verb("client", HelpText = "Launch an Unchained client.")]
internal sealed class ClientVerb : LaunchVerb {
    protected override CliLaunchOptions BuildOptions(string[] gameArgs) => CliLaunchOptions.FromConfiguration(Configure(new ClientConfiguration {
        SavedDirSuffix = SavedDirSuffix ?? ProfileAssetPaths.SharedSuffix,
        ModSetup = ModSetup()
    }, gameArgs), Directory.GetCurrentDirectory());
}