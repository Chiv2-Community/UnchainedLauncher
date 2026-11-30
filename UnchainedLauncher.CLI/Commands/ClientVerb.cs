using CommandLine;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Mods;

namespace UnchainedLauncher.CLI.Commands;

[Verb("client", HelpText = "Launch an Unchained client.")]
internal sealed class ClientVerb : LaunchVerb {
    protected override LaunchConfiguration Configuration() => new ClientConfiguration {
        SavedDirSuffix = SavedDirSuffix ?? ProfileAssetPaths.SharedSuffix,
        ModSetup = ModSetup()
    };
}