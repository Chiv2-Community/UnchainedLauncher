using CommandLine;
using CommandLine.Text;
using LanguageExt;

namespace UnchainedLauncher.CLI.Commands;

internal static class CommandLineOptions {
    private static readonly Type[] Root = [typeof(ServerVerb), typeof(ClientVerb), typeof(ModQueryVerb), typeof(DllQueryVerb)];
    private static readonly Type[] Queries = [typeof(ListVerb), typeof(GetVerb), typeof(VersionsVerb)];

    public static Either<string, LauncherCommand> Parse(string[] args) => args switch {
        ["mod-query", .. var operation] => ParseQuery(operation, RegistryPackageKind.Mod),
        ["dll-query", .. var operation] => ParseQuery(operation, RegistryPackageKind.Dll),
        ["client" or "server", ..] => ParseLaunch(args),
        _ => RootHelp()
    };

    private static Either<string, LauncherCommand> ParseLaunch(string[] args) {
        var separator = Array.IndexOf(args, "--");
        var inputs = separator < 0 ? args : args[..separator];
        if (YamlLaunchSelector.Load(inputs) is { } configured) return configured;
        var parsed = ReadVerbs(inputs, Root);
        if (parsed is Parsed<object> { Value: LaunchVerb launch })
            return launch.Build(inputs, separator < 0 ? [] : args[(separator + 1)..]);
        if (inputs.Contains("--help") && RequestsHelp(parsed)) return VerbHelp(parsed);
        // Do not echo supplied passwords or authentication arguments.
        throw new ArgumentException(parsed.Errors.FirstOrDefault() switch {
            MissingRequiredOptionError e => "Missing required argument: " + e.NameInfo.NameText,
            BadFormatConversionError e => "Invalid value for: " + e.NameInfo.NameText,
            UnknownOptionError => "Unknown option for this command.",
            _ => "Invalid launcher arguments."
        });
    }

    private static Either<string, LauncherCommand> ParseQuery(string[] args, RegistryPackageKind kind) {
        var parsed = ReadVerbs(args, Queries);
        if (parsed is Parsed<object> success) return ((QueryVerb)success.Value).Build(kind);
        if (RequestsHelp(parsed)) return VerbHelp(parsed);
        var messages = SentenceBuilder.Create();
        throw new ArgumentException(HelpText.RenderParsingErrorsText(parsed, messages.FormatError, messages.FormatMutuallyExclusiveSetErrors, 0));
    }

    private static ParserResult<object> ReadVerbs(string[] args, Type[] verbs) {
        using var parser = new Parser(settings => {
            settings.HelpWriter = null;
            settings.AutoVersion = false;
            settings.EnableDashDash = true;
            settings.CaseInsensitiveEnumValues = true;
        });
        return parser.ParseArguments(args, verbs);
    }

    private static bool RequestsHelp(ParserResult<object> result) =>
        result.Errors.Any(e => e is HelpRequestedError or HelpVerbRequestedError);

    internal static string HelpFor(string[] args) => args switch {
        ["client" or "server", ..] => VerbHelp(ReadVerbs([args[0], "--help"], Root)),
        ["mod-query" or "dll-query", "list" or "get" or "versions", ..] => VerbHelp(ReadVerbs([args[1], "--help"], Queries)),
        ["mod-query" or "dll-query", ..] => VerbHelp(ReadVerbs(["--help"], Queries)),
        _ => RootHelp()
    };

    private static string RootHelp() => new HelpText { AutoVersion = false, AutoHelp = false }.AddVerbs(Root).ToString();
    private static string VerbHelp(ParserResult<object> result) =>
        HelpText.AutoBuild(result, h => { h.AutoVersion = false; return h; }).ToString();
}