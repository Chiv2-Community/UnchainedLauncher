using System.ComponentModel.DataAnnotations;
using UnchainedLauncher.CLI.Commands;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace UnchainedLauncher.CLI.Configuration;

internal static class YamlConfiguration {
    public static LauncherCommand Load(string path, bool client, bool permission = false) {
        LaunchConfiguration configuration = client ? LoadDocument<ClientConfiguration>(path) : LoadDocument<ServerConfiguration>(path);
        try { configuration.Validate(); }
        catch (ValidationException ex) { throw new ArgumentException("Invalid configuration: " + ex.Message); }
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return configuration is ServerConfiguration { Servers: not null } group
            ? ServerGroupOptions.Create(group, directory, permission)
            : Bind(configuration, directory, permission, (configuration as ServerConfiguration)?.Server ?? (client ? null : new ServerSettings()));
    }

    internal static CliLaunchOptions Bind(LaunchConfiguration document, string directory, bool permission, ServerSettings? s, string? suffix = null) {
        var client = document as ClientConfiguration;
        var setup = s?.ModSetup ?? client?.ModSetup;
        var discord = s?.Discord;
        var serverInput = s == null ? null : new ServerVerb {
            Name = s.Name, Description = s.Description, StartingMap = [s.StartingMap], Password = s.Password, LocalIp = s.LocalIp,
            GamePort = s.GamePort, PingPort = s.PingPort, QueryPort = s.QueryPort, RconPort = s.RconPort, Headless = s.Headless,
            Register = s.Register, NoDesyncPatch = !s.DesyncPatch, NoBackendBanlist = !s.UseBackendBanlist,
            CensorMode = s.CensorMode, ServerMod = s.ModActors ?? [], DiscordBotToken = discord?.BotToken,
            DiscordAdminChannelId = discord?.AdminChannelId, DiscordGeneralChannelId = discord?.GeneralChannelId,
            DiscordDashboardChannelId = discord?.DashboardChannelId, DiscordEventLogChannelId = discord?.EventLogChannelId,
            DiscordAdminRoleId = discord?.AdminRoleId, DiscordMentionAdmins = discord?.MentionAdmins
        };
        string[] args = [.. document.GameArgs ?? [], .. s?.GameArgs ?? client?.Client?.GameArgs ?? []];
        if (args.Any(arg => arg is null)) throw new ArgumentException("Game arguments must be strings.");
        var ini = IniOverrides.Parse(s?.Ini);
        var serverCore = serverInput?.BuildServerOptions();
        if (serverCore != null && ini.Contains("Game", "/Script/TBL.TBLGameMode", "ServerName"))
            serverCore = serverCore with { SuppressServerNameOverride = true };
        var request = CliLaunchOptions.Create(directory, document.Chiv2Path!, document.Platform!.Value, suffix ?? s?.SavedDirSuffix ?? client?.SavedDirSuffix,
            document.ServerBrowserBackend, document.UpdatePlugin, document.AllowUnstablePlugin, document.Proton, setup?.Registries ?? [],
            setup?.Mods ?? [], setup?.Dlls ?? [], args, permission, serverCore, s?.NoSpawnConsole ?? false);
        if (request is ServerOptions server && s is not null) {
            server.Ini = ini;
            server.Rotation = s.Rotation;
            if (s.Rotation != null && server.Ini.Contains("Game", "/Script/TBL.TBLGameMode", "MapListIndex"))
                throw new ArgumentException("MapListIndex is managed by map-rotation; use starting-map to choose the first map.");
        }
        return request;
    }

    internal static T LoadDocument<T>(string path) where T : class {
        path = Path.GetFullPath(path);
        try {
            using var reader = File.OpenText(path);
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(HyphenatedNamingConvention.Instance)
                .WithTypeConverter(new InstallationTypeYamlConverter())
                .WithTypeConverter(new IgnoredYamlNodeConverter())
                .WithTypeConverter(new MapRotationEntryYamlConverter())
                .WithDuplicateKeyChecking()
                .WithEnforceNullability()
                .Build();
            var configuration = deserializer.Deserialize<T>(reader);
            if (configuration is null) throw new ArgumentException("Configuration must contain one YAML mapping.");
            return configuration;
        }
        catch (YamlException ex) {
            // Library errors can include passwords/tokens; report only location.
            throw new ArgumentException($"Invalid YAML configuration or schema at line {ex.Start.Line}, column {ex.Start.Column}.");
        }
        catch (ValidationException ex) {
            throw new ArgumentException("Invalid configuration: " + ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            throw new ArgumentException($"Cannot read YAML configuration: {path}");
        }
    }
}