using System.CommandLine;
using System.CommandLine.Help;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Processes;

namespace UnchainedLauncher.CLI.Commands;

internal static class CommandLineOptions {
    public static CliCommandOptions Parse(string[] args) => Parse(args, static (root, tokens, configuration) => root.Parse(tokens, configuration));

    // The delegate is the single library-parse boundary, also exercised by tests.
    internal static CliCommandOptions Parse(string[] args, Func<RootCommand, string[], ParserConfiguration, ParseResult> parse) {
        var separator = Array.IndexOf(args, "--");
        var launcherArgs = separator < 0 ? args : args[..separator];
        var gameArgs = separator < 0 ? [] : args[(separator + 1)..];
        var root = new RootCommand("Unchained client/server launcher and registry queries. Launch on Windows directly or Linux through Proton.");
        var config = new Option<string?>("--config-path") {
            Description = "Launch YAML overrides launch options; mod-query reads its registry settings.",
            Arity = ArgumentArity.ExactlyOne,
            Recursive = true
        };
        root.Options.Add(config);
        var unsafeDlls = UnsafeDllLoading.CreateOption(recursive: true);
        root.Options.Add(unsafeDlls);
        var server = new ServerCommandDefinition();
        var client = new ClientCommandDefinition();
        root.Subcommands.Add(server.Command);
        root.Subcommands.Add(client.Command);
        var queries = new ModQueryDefinition();
        root.Subcommands.Add(queries.Command);
        var dllQueries = new ModQueryDefinition(RegistryPackageKind.Dll);
        root.Subcommands.Add(dllQueries.Command);
        // Never interpret @values as file reads, including ignored YAML overrides.
        // Response-file expansion is deliberately disabled for all launcher input.
        var parsed = parse(root, launcherArgs, new ParserConfiguration { ResponseFileTokenReplacer = null });
        var loadAllDlls = UnsafeDllLoading.Read(parsed, unsafeDlls, launcherArgs);
        LaunchCommandDefinition definition = parsed.CommandResult.Command == server.Command ? server : client;
        var isQuery = queries.Contains(parsed.CommandResult.Command) || dllQueries.Contains(parsed.CommandResult.Command);
        if (!isQuery && parsed.GetResult(config) is { } configResult) {
            if (parsed.CommandResult.Command == root) throw new ArgumentException("Expected the 'server' or 'client' subcommand.");
            // Help actions skip library validators. Check the parsed selector itself
            // so --help cannot bypass its singleton/non-empty contract either.
            if (configResult.IdentifierTokenCount != 1 || configResult.Tokens.Count != 1 || string.IsNullOrWhiteSpace(configResult.Tokens[0].Value))
                throw new ArgumentException("Specify exactly one non-empty --config-path.");
            // All non-selector conversion, required-option and unknown-token errors
            // are irrelevant when YAML is authoritative; do not bind those values.
            var errors = parsed.Errors.Where(error => error.SymbolResult == configResult);
            ThrowErrors(errors.Select(error => error.Message));
            var configured = YamlConfiguration.Load(parsed.GetValue(config)!, definition.Command == client.Command);
            if (loadAllDlls) {
                if (configured is CliLaunchOptions single) single.Shared.EnableUnsafeDllLoading();
                if (configured is ServerGroupOptions group)
                    foreach (var entry in group.Servers) entry.Options.Shared.EnableUnsafeDllLoading();
            }
            return configured;
        }
        if (args.Length == 0 || parsed.GetResult("--help") is not null) {
            using var output = new StringWriter();
            var help = new HelpAction();
            parsed.InvocationConfiguration.Output = output;
            help.Invoke(parsed);
            return new HelpCommand(output.ToString());
        }
        ThrowErrors(parsed);
        if (isQuery) {
            if (loadAllDlls) throw new ArgumentException("Unsafe DLL loading is only valid for launch commands.");
            if (separator >= 0) throw new ArgumentException("mod-query does not accept forwarded game arguments.");
            return (dllQueries.Contains(parsed.CommandResult.Command) ? dllQueries : queries).ToOptions(parsed, config);
        }
        if (parsed.CommandResult.Command == root) throw new ArgumentException("Expected the 'server' or 'client' subcommand.");
        var launch = definition.ToOptions(parsed, gameArgs);
        if (loadAllDlls) launch.Shared.EnableUnsafeDllLoading();
        return launch;
    }

    private static void ThrowErrors(ParseResult result) {
        ThrowErrors(result.Errors.Select(error => error.Message));
    }

    private static void ThrowErrors(IEnumerable<string> errors) {
        var messages = errors.ToArray();
        if (messages.Length != 0) throw new ArgumentException(string.Join(Environment.NewLine, messages));
    }
}