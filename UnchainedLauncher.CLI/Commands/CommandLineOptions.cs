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
        var inputs = separator < 0 ? args : args[..separator];
        if (YamlLaunchSelector.Load(inputs) is { } configured) return configured;
        var rootHelp = args.Length == 0 || inputs is ["--help"];
        using var parser = new Parser(settings => {
            settings.CaseInsensitiveEnumValues = true;
            settings.HelpWriter = null; settings.AutoVersion = false;
        });
        var parsed = parser.ParseArguments(args.Length == 0 ? ["--help"] : inputs, Root);
        if (parsed is not Parsed<object> success) {
            if ((rootHelp || inputs.Contains("--help")) && parsed.Errors.Any(e => e is HelpRequestedError or HelpVerbRequestedError)) {
                return rootHelp ? new HelpText { AutoVersion = false, AutoHelp = false }.AddVerbs(Root).ToString()
                    : HelpText.AutoBuild(parsed, h => { h.AutoVersion = false; return h; }).ToString();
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
        if (launch.UnsafeLoadAllDlls) {
            var index = Array.IndexOf(inputs, UnsafeDllLoading.FlagName);
            // A valueless optional argument could otherwise be mistaken for permission.
            if (index < 1 || (inputs[index - 1].StartsWith('-') && !inputs[index - 1].Contains('=')))
                throw new ArgumentException("Supply DLL loading permission as a standalone flag immediately after the launch verb.");
            result.Shared.EnableUnsafeDllLoading();
        }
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

}