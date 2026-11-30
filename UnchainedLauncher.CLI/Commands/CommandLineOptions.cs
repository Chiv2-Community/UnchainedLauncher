using CommandLine;
using CommandLine.Text;
using LanguageExt;
using UnchainedLauncher.Core.Services.Processes;

namespace UnchainedLauncher.CLI.Commands;

internal static class CommandLineOptions {
    private static readonly Type[] Root = [typeof(ServerVerb), typeof(ClientVerb), typeof(ModQueryVerb), typeof(DllQueryVerb)];
    private static readonly Type[] Queries = [typeof(ListVerb), typeof(GetVerb), typeof(VersionsVerb)];

    public static Either<string, LauncherCommand> Parse(string[] args) {
        if (args.FirstOrDefault() is "mod-query" or "dll-query") {
            return ParseQuery(args[1..], args[0] == "dll-query" ? RegistryPackageKind.Dll : RegistryPackageKind.Mod);
        }
        var separator = Array.IndexOf(args, "--");
        var tokens = LauncherTokens.Canonicalize(separator < 0 ? args : args[..separator], out var options);
        var unsafeDlls = TakePermission(tokens);
        var command = tokens.FirstOrDefault();
        var rootHelp = args.Length == 0 || tokens is ["--help"];
        string[] inputs;
        if (rootHelp) inputs = ["--help"];
        else {
            if (command is not ("server" or "client")) throw new ArgumentException("Expected a launcher command.");
            inputs = [.. LauncherTokens.LibraryTokens(tokens, options)];
        }
        using var parser = new Parser(settings => {
            settings.GetoptMode = true; settings.EnableDashDash = false; settings.CaseInsensitiveEnumValues = true;
            settings.HelpWriter = null; settings.AutoVersion = false;
        });
        var parsed = parser.ParseArguments(inputs, Root);
        if (parsed is not Parsed<object> success) {
            if ((rootHelp || tokens.Contains("--help")) && parsed.Errors.Any(e => e is HelpRequestedError or HelpVerbRequestedError)) {
                return RenderHelp(parsed, rootHelp, command);
            }
            // Parser diagnostics may contain supplied passwords or auth tokens.
            var diagnostic = parsed.Errors.First() switch {
                MissingRequiredOptionError e => "Missing required argument: " + e.NameInfo.NameText,
                BadFormatConversionError e => "Invalid value for: " + e.NameInfo.NameText,
                UnknownOptionError => "Unknown option for this command.",
                _ => "Invalid launcher arguments."
            };
            throw new ArgumentException(diagnostic);
        }
        if (success.Value is not LaunchVerb launch) throw new ArgumentException("Expected a launch command.");
        var result = launch.Build(separator < 0 ? [] : args[(separator + 1)..]);
        if (unsafeDlls) result.Shared.EnableUnsafeDllLoading();
        return result;
    }

    private static Either<string, LauncherCommand> ParseQuery(string[] args, RegistryPackageKind kind) {
        using var parser = new Parser(settings => { settings.HelpWriter = null; settings.AutoVersion = false; settings.EnableDashDash = true; });
        var parsed = parser.ParseArguments(args, Queries);
        if (parsed is Parsed<object> success) return ((QueryVerb)success.Value).Build(kind);
        if (parsed.Errors.Any(e => e is HelpRequestedError or HelpVerbRequestedError)) {
            return HelpText.AutoBuild(parsed, h => { h.AutoVersion = false; return h; }).ToString();
        }
        var messages = SentenceBuilder.Create();
        throw new ArgumentException(HelpText.RenderParsingErrorsText(parsed, messages.FormatError, messages.FormatMutuallyExclusiveSetErrors, 0));
    }

    private static string RenderHelp(ParserResult<object> parsed, bool rootHelp, string? command) {
        var text = rootHelp ? new HelpText { AutoVersion = false, AutoHelp = false }.AddVerbs(Root)
            : HelpText.AutoBuild(parsed, h => { h.AutoVersion = false; return h; }, e => e);
        text.Heading = "Unchained Launcher";
        text.Copyright = "";
        var usage = rootHelp ? "<command> [options]" : command + " [launch options] [-- game arguments]";
        return $"Usage: UnchainedLauncher.CLI {usage}\n{text}";
    }

    private static bool TakePermission(List<string> tokens) {
        const string flag = UnsafeDllLoading.FlagName;
        if (tokens.Any(t => t.StartsWith(flag + "=", StringComparison.Ordinal)) || tokens.Count(t => t == flag) > 1)
            throw new ArgumentException($"{flag} must be supplied once as a value-less command-line flag.");
        return tokens.Remove(flag);
    }

}