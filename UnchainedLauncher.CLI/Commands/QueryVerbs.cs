using CommandLine;
using System.Text.RegularExpressions;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.CLI.Commands;

internal enum ModQueryOperation { List, Get, Versions }
internal enum RegistryPackageKind { Mod, Dll }

internal sealed class ModQueryOptions : LauncherCommand {
    internal override Task<int> RunAsync(CancellationTokenSource stop) {
        var registry = RegistryOptions.CreateRegistry();
        return Kind == RegistryPackageKind.Dll ? DllQuery.RunAsync(this, registry, Console.Out, Console.Error, stop.Token)
            : ModQuery.RunAsync(this, registry, Console.Out, Console.Error, stop.Token);
    }

    public RegistryPackageKind Kind { get; init; }
    public ModQueryOperation Operation { get; init; }
    public ModIdentifier? Mod { get; init; }
    public string? Version { get; init; }
    public required RegistryOptions RegistryOptions { get; init; }
}

[Verb("mod-query", HelpText = "Query configured mod registries: list, get, versions.")]
internal sealed class ModQueryVerb : RegistryVerb { }
[Verb("dll-query", HelpText = "Query configured DLL registries: list, get, versions.")]
internal sealed class DllQueryVerb : RegistryVerb { }

internal abstract class QueryVerb : RegistryVerb {
    protected abstract ModQueryOperation Operation { get; }
    protected abstract ModIdentifier? Identifier();
    protected virtual string? SelectedVersion => null;
    public ModQueryOptions Build(RegistryPackageKind kind) {
        var id = Identifier();
        var directory = Directory.GetCurrentDirectory();
        IEnumerable<string>? registries = Registries;
        if (ConfigPath is not null) {
            var path = Path.GetFullPath(ConfigPath);
            registries = YamlConfiguration.LoadDocument<RegistryQueryConfiguration>(path).ModSetup?.Registries;
            directory = Path.GetDirectoryName(path)!;
        }
        return new ModQueryOptions {
            Kind = kind,
            Operation = Operation,
            Mod = id,
            Version = SelectedVersion,
            RegistryOptions = new RegistryOptions(registries, directory)
        };
    }
}
[Verb("list", HelpText = "List IDs, names and latest versions.")]
internal sealed class ListVerb : QueryVerb {
    [Value(0, Hidden = true)] public IEnumerable<string> Unexpected { get; set; } = [];
    protected override ModQueryOperation Operation => ModQueryOperation.List;
    protected override ModIdentifier? Identifier() => Unexpected.Any() ? throw new ArgumentException("List takes no positional arguments.") : null;
}
internal abstract class IdentifierVerb : QueryVerb {
    [Value(1, Hidden = true)] public IEnumerable<string> Unexpected { get; set; } = [];
    protected override ModIdentifier Identifier() {
        if (Unexpected.Any()) throw new ArgumentException("Expected one organization/id.");
        var match = Regex.Match(Id, @"\A([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)\z");
        if (!match.Success) throw new ArgumentException("Expected organization/id.");
        return new ModIdentifier(match.Groups[1].Value, match.Groups[2].Value);
    }
    [Value(0, Required = true, MetaName = "organization/id")] public string Id { get; set; } = "";
}
[Verb("versions", HelpText = "List available release tags.")]
internal sealed class VersionsVerb : IdentifierVerb {
    protected override ModQueryOperation Operation => ModQueryOperation.Versions;
}
[Verb("get", HelpText = "Show release metadata and dependencies.")]
internal sealed class GetVerb : IdentifierVerb {
    protected override ModQueryOperation Operation => ModQueryOperation.Get;
    protected override string? SelectedVersion => Version;
    [Option("version", HelpText = "Exact release tag; defaults to latest stable.")] public string? Version { get; set; }
}