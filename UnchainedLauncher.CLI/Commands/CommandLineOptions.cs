using CommandLine;
using CommandLine.Text;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Processes;

namespace UnchainedLauncher.CLI.Commands;

internal static class CommandLineOptions {
    private static readonly Type[] Root = [typeof(ServerVerb), typeof(ClientVerb), typeof(ModQueryVerb), typeof(DllQueryVerb)];
    private static readonly Type[] Queries = [typeof(ListVerb), typeof(GetVerb), typeof(VersionsVerb)];

    public static CliCommandOptions Parse(string[] args) => Parse(args, static (parser, tokens, verbs) => parser.ParseArguments(tokens, verbs));

    internal static CliCommandOptions Parse(string[] args, Func<Parser, string[], Type[], ParserResult<object>> parse) {
        var separator = Array.IndexOf(args, "--");
        var tokens = LauncherTokens.Canonicalize(separator < 0 ? args : args[..separator]);
        var unsafeDlls = TakePermission(tokens);
        var selectors = tokens.Where(t => t.StartsWith("--config-path=", StringComparison.Ordinal)).ToArray();
        if (selectors is ["--config-path="] || selectors.Length > 1) throw new ArgumentException("Specify exactly one non-empty --config-path.");
        if (selectors is [var selector]) { tokens.Remove(selector); tokens.Add(selector); }
        var command = tokens.FirstOrDefault();
        var query = command is "mod-query" or "dll-query";
        var configured = selectors.Length != 0 && !query;
        if (configured && command is not ("server" or "client")) throw new ArgumentException("Expected server or client.");
        if (query) tokens.RemoveAt(0);
        var help = args.Length == 0 || tokens.Exists(IsHelp);
        var helpVerb = tokens.FirstOrDefault(t => t is "client" or "server" or "get" or "list" or "versions");
        var queryHelp = help && query && helpVerb is null;
        var verbs = configured ? [typeof(ConfiguredLaunch)] : query && !queryHelp ? Queries : Root;
        string[] inputs;
        if (configured) inputs = [command!, "--config-path", selectors[0]["--config-path=".Length..]];
        else if (help) inputs = (queryHelp ? command : helpVerb) is { } verb ? [verb, "--help"] : ["--help"];
        else {
            if (!query && command is not ("server" or "client")) throw new ArgumentException("Expected a launcher command.");
            inputs = [.. LauncherTokens.LibraryTokens(tokens)];
        }
        using var parser = new Parser(settings => {
            settings.GetoptMode = true; settings.EnableDashDash = false; settings.CaseInsensitiveEnumValues = true;
            settings.HelpWriter = null; settings.AutoVersion = false;
        });
        var parsed = parse(parser, inputs, verbs);
        if (parsed is not Parsed<object> success) {
            if (parsed.Errors.Any(e => e is HelpRequestedError or HelpVerbRequestedError)) {
                var text = inputs is ["--help"] ? new HelpText().AddVerbs(verbs) : HelpText.AutoBuild(parsed, h => { h.AutoVersion = false; return h; }, e => e);
                if (queryHelp) text.AddVerbs(Queries);
                text.Heading = "Unchained Launcher";
                text.Copyright = "";
                return new HelpCommand(text.ToString());
            }
            // Parser diagnostics may contain supplied passwords or auth tokens.
            throw new ArgumentException("Invalid launcher arguments. Use --help for expected options.");
        }
        if (success.Value is ConfiguredLaunch fromFile) {
            var loaded = YamlConfiguration.Load(fromFile.ConfigPath!, command == "client");
            if (unsafeDlls && loaded is CliLaunchOptions single) single.Shared.EnableUnsafeDllLoading();
            if (unsafeDlls && loaded is ServerGroupOptions group)
                foreach (var server in group.Servers) server.Options.Shared.EnableUnsafeDllLoading();
            return loaded;
        }
        if (success.Value is QueryVerb operation) {
            if (unsafeDlls || separator >= 0) throw new ArgumentException("Registry queries do not accept launch permissions or game arguments.");
            return operation.Build(command == "dll-query" ? RegistryPackageKind.Dll : RegistryPackageKind.Mod);
        }
        if (success.Value is not LaunchVerb launch) throw new ArgumentException("Expected list, get or versions.");
        var result = launch.Build(separator < 0 ? [] : args[(separator + 1)..]);
        if (unsafeDlls) result.Shared.EnableUnsafeDllLoading();
        return result;
    }

    private static bool IsHelp(string token) => token is "--help" or "-h" or "-?" or "/?" or "/h" or "/help";

    private static bool TakePermission(List<string> tokens) {
        const string flag = UnsafeDllLoading.FlagName;
        if (tokens.Any(t => t.StartsWith(flag + "=", StringComparison.Ordinal)) || tokens.Count(t => t == flag) > 1)
            throw new ArgumentException($"{flag} must be supplied once as a value-less command-line flag.");
        return tokens.Remove(flag);
    }

}