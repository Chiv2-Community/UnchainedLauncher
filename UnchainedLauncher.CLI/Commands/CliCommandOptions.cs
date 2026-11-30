namespace UnchainedLauncher.CLI.Commands;

public abstract class CliCommandOptions { }

public sealed class HelpCommand(string helpText) : CliCommandOptions {
    public string HelpText { get; } = helpText;
}