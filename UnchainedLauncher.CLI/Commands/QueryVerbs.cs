using CommandLine;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.CLI.Commands;

public enum ModQueryOperation { List, Get, Versions }
public enum RegistryPackageKind { Mod, Dll }

public sealed class ModQueryOptions : CliCommandOptions {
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
    [Value(1, Hidden = true)] public IEnumerable<string> Unexpected { get; set; } = [];
    public ModQueryOptions Build(RegistryPackageKind kind) {
        if (Unexpected.Any() || this is ListVerb { Extra: not null }) throw new ArgumentException("Unexpected query argument.");
        var id = this is IdentifierVerb detail ? SharedLaunchOptions.ParseCoordinates(detail.Id + ":query") : null;
        var directory = Directory.GetCurrentDirectory();
        IEnumerable<string>? registries = Registries;
        if (ConfigPath is not null) {
            var path = Path.GetFullPath(ConfigPath);
            registries = YamlConfiguration.LoadDocument<RegistryQueryConfiguration>(path).ModSetup?.Registries;
            directory = Path.GetDirectoryName(path)!;
        }
        return new ModQueryOptions {
            Kind = kind,
            Operation = this is ListVerb ? ModQueryOperation.List : this is GetVerb ? ModQueryOperation.Get : ModQueryOperation.Versions,
            Mod = id is null ? null : new ModIdentifier(id.Org, id.ModuleName),
            Version = (this as GetVerb)?.Version,
            RegistryOptions = new RegistryOptions(registries, directory)
        };
    }
}
[Verb("list", HelpText = "List IDs, names and latest versions.")]
internal sealed class ListVerb : QueryVerb {
    [Value(0, Hidden = true)] public string? Extra { get; set; }
}
internal abstract class IdentifierVerb : QueryVerb {
    [Value(0, Required = true, MetaName = "organization/id")] public string Id { get; set; } = "";
}
[Verb("versions", HelpText = "List available release tags.")]
internal sealed class VersionsVerb : IdentifierVerb { }
[Verb("get", HelpText = "Show release metadata and dependencies.")]
internal sealed class GetVerb : IdentifierVerb {
    [Option("version", HelpText = "Exact release tag; defaults to latest stable.")] public string? Version { get; set; }
}