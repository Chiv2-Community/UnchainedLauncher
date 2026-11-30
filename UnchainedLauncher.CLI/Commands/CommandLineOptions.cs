using CommandLine;
using CommandLine.Text;
using LanguageExt;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Processes;

namespace UnchainedLauncher.CLI.Commands;

internal static class CommandLineOptions {
    private static readonly Type[] Root = [typeof(ServerVerb), typeof(ClientVerb), typeof(ModQueryVerb), typeof(DllQueryVerb)];
    private static readonly Type[] Queries = [typeof(ListVerb), typeof(GetVerb), typeof(VersionsVerb)];

    public static Either<string, LauncherCommand> Parse(string[] args) => Parse(args, static (parser, tokens, verbs) => parser.ParseArguments(tokens, verbs));

    internal static Either<string, LauncherCommand> Parse(string[] args, Func<Parser, string[], Type[], ParserResult<object>> parse) {
        var separator = Array.IndexOf(args, "--");
        var tokens = LauncherTokens.Canonicalize(separator < 0 ? args : args[..separator], out var options);
        var unsafeDlls = TakePermission(tokens);
        var selectors = tokens.Where(t => t.StartsWith("--config-path=", StringComparison.Ordinal)).ToArray();
        if (selectors is ["--config-path="] || selectors.Length > 1) throw new ArgumentException("Specify exactly one non-empty --config-path.");
        if (selectors is [var selector]) { tokens.Remove(selector); tokens.Add(selector); }
        var command = tokens.FirstOrDefault();
        var query = command is "mod-query" or "dll-query";
        var configured = selectors.Length != 0 && !query;
        if (configured && command is not ("server" or "client")) throw new ArgumentException("Expected server or client.");
        if (query) tokens.RemoveAt(0);
        var rootHelp = args.Length == 0 || tokens is ["--help"] && !query;
        var queryHelp = query && tokens is ["--help"];
        var verbs = configured ? [typeof(ConfiguredLaunch)] : query && !queryHelp ? Queries : Root;
        string[] inputs;
        if (configured) inputs = [command!, "--config-path", selectors[0]["--config-path=".Length..]];
        else if (rootHelp) inputs = ["--help"];
        else if (queryHelp) inputs = [command!, "--help"];
        else {
            if (!query && command is not ("server" or "client")) throw new ArgumentException("Expected a launcher command.");
            inputs = [.. LauncherTokens.LibraryTokens(tokens, options)];
        }
        using var parser = new Parser(settings => {
            settings.GetoptMode = true; settings.EnableDashDash = false; settings.CaseInsensitiveEnumValues = true;
            settings.HelpWriter = null; settings.AutoVersion = false;
        });
        var parsed = parse(parser, inputs, verbs);
        if (parsed is not Parsed<object> success) {
            if ((rootHelp || tokens.Contains("--help")) && parsed.Errors.Any(e => e is HelpRequestedError or HelpVerbRequestedError)) {
                return RenderHelp(parsed, rootHelp, command, query, queryHelp ? null : inputs.FirstOrDefault());
            }
            // Parser diagnostics may contain supplied passwords or auth tokens.
            var diagnostic = parsed.Errors.First() switch {
                MissingRequiredOptionError e => "Missing required argument: " + e.NameInfo.NameText,
                BadFormatConversionError e => "Invalid value for: " + e.NameInfo.NameText,
                BadVerbSelectedError or NoVerbSelectedError when query => "Expected list, get or versions.",
                UnknownOptionError => "Unknown option for this command.",
                _ => "Invalid launcher arguments."
            };
            throw new ArgumentException(diagnostic);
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

    private static string RenderHelp(ParserResult<object> parsed, bool rootHelp, string? command, bool query, string? helpVerb) {
        var text = rootHelp ? new HelpText { AutoVersion = false, AutoHelp = false }.AddVerbs(Root)
            : HelpText.AutoBuild(parsed, h => { h.AutoVersion = false; return h; }, e => e);
        text.Heading = "Unchained Launcher";
        text.Copyright = "";
        var usage = rootHelp ? "<command> [options]" : query ? command + " " + (helpVerb switch {
            "get" => "get organization/id [--version tag]",
            "versions" => "versions organization/id",
            "list" => "list",
            _ => "<list|get|versions>"
        }) + " [registry options]" : command + " [launch options] [-- game arguments]";
        return $"Usage: UnchainedLauncher.CLI {usage}\n{text}";
    }

    private static bool TakePermission(List<string> tokens) {
        const string flag = UnsafeDllLoading.FlagName;
        if (tokens.Any(t => t.StartsWith(flag + "=", StringComparison.Ordinal)) || tokens.Count(t => t == flag) > 1)
            throw new ArgumentException($"{flag} must be supplied once as a value-less command-line flag.");
        return tokens.Remove(flag);
    }

}