using UnchainedLauncher.CLI.Configuration;

namespace UnchainedLauncher.CLI.Commands;

internal sealed class ClientCommandDefinition : LaunchCommandDefinition {
    public ClientCommandDefinition() : this(new ClientConfiguration()) { }

    private ClientCommandDefinition(ClientConfiguration client) : base("client", "Launch an Unchained client.", client) {
        var setup = new ModSetupConfiguration();
        client.ModSetup = setup;
        AddSharedOptions(client.SavedDirSuffix, value => client.SavedDirSuffix = value, setup);
    }
}