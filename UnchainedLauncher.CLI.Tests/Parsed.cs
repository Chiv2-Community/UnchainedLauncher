using CommandLine;
using UnchainedLauncher.CLI.Commands;
using UnchainedLauncher.CLI.Configuration;

namespace UnchainedLauncher.CLI.Tests;

internal static class Parsed {
    internal static LauncherCommand Command(string[] args) => CommandLineOptions.Parse(args).IfLeft(_ => throw new ArgumentException("Expected a command."));
    internal static LauncherCommand Command(string[] args, Func<Parser, string[], Type[], ParserResult<object>> parse) => CommandLineOptions.Parse(args, parse).IfLeft(_ => throw new ArgumentException("Expected a command."));
    internal static CliLaunchOptions Launch(string[] args) => Command(args) is CliLaunchOptions launch ? launch : throw new ArgumentException("Expected a single launch.");
    internal static string Help(string[] args) => CommandLineOptions.Parse(args).IfRight(_ => throw new ArgumentException("Expected help."));
    internal static string Help(string[] args, Func<Parser, string[], Type[], ParserResult<object>> parse) => CommandLineOptions.Parse(args, parse).IfRight(_ => throw new ArgumentException("Expected help."));
}