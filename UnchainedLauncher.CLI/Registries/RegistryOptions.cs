using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Mods.Registry;

namespace UnchainedLauncher.CLI.Registries;

public sealed class RegistryOptions {
    public IReadOnlyList<RegistrySpec> Registries { get; }

    public RegistryOptions(IEnumerable<string>? specifications, string directory) =>
        Registries = SharedLaunchOptions.Entries(specifications).Select(value => RegistrySpec.Parse(value, directory)).ToArray();

    public AggregateModRegistry CreateRegistry() => new(new IModRegistry[] {
        new GithubModRegistry("Chiv2-Community", "C2ModRegistry")
    }.Concat(Registries.Select(spec => spec.Create())));
}