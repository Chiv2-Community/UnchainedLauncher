using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using UnchainedLauncher.Core.INIModels;
using UnchainedLauncher.CLI.Configuration;
using YamlDotNet.Serialization;

namespace UnchainedLauncher.CLI.Launching;

internal static class MapProfileIni {
    internal static async Task ConfigureAsync(ServerOptions server, CancellationToken token) {
        token.ThrowIfCancellationRequested();
        server.MapProfilePath = null;
        server.MapIniPreparations = [];
        if (server.Rotation is not { } rotation || !rotation.HasOverrides && rotation.Actors is null) return;
        var layers = rotation.Layers.Where(layer => !layer.Ini.IsEmpty).ToArray();
        var identities = layers.Select(layer => new { layer.Group, layer.Name, layer.Ini.Identity }).ToArray();
        string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        // Immutable generations avoid carrying removed fields or slots into later launches.
        var root = Path.Combine(server.InstancePaths.Root, "map-config", Hash(JsonSerializer.SerializeToUtf8Bytes(new { rotation.Maps, rotation.Names, rotation.Profiles, rotation.Actors, identities, Baseline = server.Ini.Identity })));
        var directory = Path.Combine(root, "ini-overrides");
        var preparations = new List<IniPreparationOptions>();
        foreach (var layer in layers) {
            token.ThrowIfCancellationRequested();
            preparations.Add(layer.Ini.ToPreparation(Path.Combine(directory, layer.Group, layer.Name),
                Path.Combine(server.InstancePaths.Root, "map-config", "ini-cache")));
        }
        var entries = rotation.Profiles.Select((profile, index) => {
            var entry = new Dictionary<string, object> { ["profile"] = profile, ["name"] = rotation.Names[index], ["map"] = rotation.Maps[index] };
            if (rotation.Actors is not null) entry["mod-actors"] = rotation.Actors[index];
            return entry;
        }).ToArray();
        var yaml = new SerializerBuilder().Build().Serialize(new Dictionary<string, object> { ["match-rotation"] = entries });
        preparations.Add(new(root, [new("unchained.yaml", Content: Encoding.UTF8.GetBytes(yaml))], IsConfigRoot: false));
        server.MapProfilePath = server.Shared.Proton is { } proton
            ? await proton.WinePathAsync(root, windows: true, token) : root;
        server.MapIniPreparations = preparations;
    }
}
