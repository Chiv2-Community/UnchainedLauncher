using System.Text.RegularExpressions;
using UnchainedLauncher.CLI.Commands;

namespace UnchainedLauncher.CLI.Configuration;

internal sealed record NamedServerOptions(string Id, ServerOptions Options);

internal sealed class ServerGroupOptions : LauncherCommand {
    internal override async Task<int> RunAsync(CancellationTokenSource stop) {
        foreach (var server in Servers) await Program.PrepareAsync(server.Options, stop.Token);
        return await Launching.ServerGroupRunner.RunAsync(this, stop);
    }

    public IReadOnlyList<NamedServerOptions> Servers { get; }

    private ServerGroupOptions(IReadOnlyList<NamedServerOptions> servers) {
        Servers = servers;
    }

    internal static ServerGroupOptions Create(ServerConfiguration configuration, string directory, bool permission) {
        var servers = new List<NamedServerOptions>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ports = new HashSet<int>();
        foreach (var (id, settings) in configuration.Servers!) {
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9_-]+\z") || !ids.Add(id))
                throw new ArgumentException("Server IDs must be unique (case-insensitive) and contain only letters, digits, underscores, and hyphens.");
            var suffix = settings!.SavedDirSuffix ?? id;
            var options = (ServerOptions)YamlConfiguration.Bind(configuration, directory, permission, settings, suffix);
            if (!profiles.Add(options.InstancePaths.Suffix))
                throw new ArgumentException("Each server must use a distinct saved-dir-suffix (case-insensitive, ignoring hyphens).");
            foreach (var port in new[] { settings.GamePort, settings.PingPort, settings.QueryPort, settings.RconPort }) {
                if (!ports.Add(port)) throw new ArgumentException($"Port {port} is used by more than one server. Assign distinct game, ping, query, and RCON ports to every server.");
            }
            servers.Add(new NamedServerOptions(id, options));
        }
        return new ServerGroupOptions(servers);
    }
}