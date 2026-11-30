using CommandLine;

namespace UnchainedLauncher.CLI.Commands;

[Verb("client", HelpText = "Launch an Unchained client.")]
internal sealed class ClientVerb : LaunchVerb;