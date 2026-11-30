using CommandLine;
using LanguageExt;
using System.Net;
using System.Net.Sockets;
using UnchainedLauncher.CLI.Launching;
using static LanguageExt.Prelude;
using UnchainedLauncher.Core.Services.Processes.Chivalry;

namespace UnchainedLauncher.CLI.Commands;

[Verb("server", HelpText = "Launch an Unchained server and stream its output.")]
internal sealed class ServerVerb : LaunchVerb {
    [Option("no-spawn-console", HelpText = "Prevent plugin console creation while keeping stdout/stderr attached.")] public bool NoSpawnConsole { get; set; }
    [Option("name", HelpText = "Server name.")] public string? Name { get; set; }
    [Option("description", HelpText = "Description / MOTD.")] public string? Description { get; set; }
    [Option("starting-map", Min = 1, Max = 1, HelpText = "Initial map.")] public IEnumerable<string> StartingMap { get; set; } = [];
    [Option("password", HelpText = "Server password.")] public string? Password { get; set; }
    [Option("local-ip", HelpText = "Override auto-detected local IPv4 (VPN/multi-NIC).")] public string? LocalIp { get; set; }
    [Option("game-port", HelpText = "Game port.")] public int? GamePort { get; set; }
    [Option("ping-port", HelpText = "Ping port.")] public int? PingPort { get; set; }
    [Option("query-port", HelpText = "A2S query port.")] public int? QueryPort { get; set; }
    [Option("rcon-port", HelpText = "RCON port.")] public int? RconPort { get; set; }
    [Option("headless", HelpText = "Run without rendering (true/false). Rendering requires --no-desync-patch.")] public bool? Headless { get; set; }
    [Option("censor-mode", HelpText = "none, standard, sex, or zealous.")] public CensorArg? CensorMode { get; set; }
    [Option("register", HelpText = "List in the server browser.")] public bool Register { get; set; }
    [Option("no-desync-patch", HelpText = "Disable the default-enabled desync patch.")] public bool NoDesyncPatch { get; set; }
    [Option("no-backend-banlist", HelpText = "Disable the default-enabled backend banlist.")] public bool NoBackendBanlist { get; set; }
    [Option("server-mod", HelpText = "Activate a blueprint class (separate from pak installation).")] public IEnumerable<string> ServerMod { get; set; } = [];
    [Option("discord-bot-token", HelpText = "Bot token; requires at least one channel.")] public string? DiscordBotToken { get; set; }
    [Option("discord-admin-channel-id", HelpText = "Admin channel.")] public string? DiscordAdminChannelId { get; set; }
    [Option("discord-general-channel-id", HelpText = "General channel.")] public string? DiscordGeneralChannelId { get; set; }
    [Option("discord-dashboard-channel-id", HelpText = "Dashboard channel.")] public string? DiscordDashboardChannelId { get; set; }
    [Option("discord-event-log-channel-id", HelpText = "Event-log channel.")] public string? DiscordEventLogChannelId { get; set; }
    [Option("discord-admin-role-id", HelpText = "Admin role.")] public string? DiscordAdminRoleId { get; set; }
    [Option("discord-mention-admins", HelpText = "Mention admins (true/false).")] public bool? DiscordMentionAdmins { get; set; }

    internal ServerLaunchOptions BuildServerOptions() {
        var headless = Headless ?? true;
        if (!headless && !NoDesyncPatch)
            throw new ArgumentException("Desync patch requires a headless server. To enable rendering, pass --no-desync-patch or set servers.<name>.desync-patch: false in YAML.");
        var name = Name ?? "Unchained Server";
        var map = StartingMap.SingleOrDefault() ?? "FFA_Courtyard";
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(map);
        int game = GamePort ?? 7777, ping = PingPort ?? 3075, query = QueryPort ?? 7071, rcon = RconPort ?? 9001;
        int[] ports = [game, ping, query, rcon];
        if (ports.Any(port => port is < 1 or > 65535) || ports.Distinct().Count() != ports.Length)
            throw new ArgumentException("Game, ping, query, and RCON ports must be distinct and between 1 and 65535.");
        var ip = string.IsNullOrWhiteSpace(LocalIp) ? LocalAddressDetector.Detect().ToString() : LocalIp.Trim();
        if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("local-ip must be an IPv4 address.");
        var censor = CensorMode ?? CensorArg.None;
        if (!Enum.IsDefined(censor)) throw new ArgumentException("Invalid censor-mode.");
        if (ServerMod.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Server mod actors must not be blank.");
        return new(headless, name, Description ?? "", Register, Text(Password), map, game, ping, query, rcon,
            FFATimeLimit: null, FFAScoreLimit: null, TDMTimeLimit: null, TDMTicketCount: null, PlayerBotCount: null, WarmupTime: null,
            Some(ip), ServerMod.Distinct().ToArray(), BuildDiscord(), !NoDesyncPatch, !NoBackendBanlist, censor);
    }

    private static Option<string> Text(string? value) => string.IsNullOrWhiteSpace(value) ? None : Some(value.Trim());

    private Option<DiscordIntegrationLaunchOptions> BuildDiscord() {
        var channels = new[] { DiscordAdminChannelId, DiscordGeneralChannelId, DiscordDashboardChannelId, DiscordEventLogChannelId };
        var hasChannel = channels.Any(id => !string.IsNullOrWhiteSpace(id));
        if (string.IsNullOrWhiteSpace(DiscordBotToken) && !hasChannel && string.IsNullOrWhiteSpace(DiscordAdminRoleId)) return None;
        if (string.IsNullOrWhiteSpace(DiscordBotToken) || !hasChannel)
            throw new ArgumentException("Discord integration requires a bot token and at least one channel ID.");
        return Some(new DiscordIntegrationLaunchOptions(DiscordBotToken.Trim(), Text(DiscordAdminChannelId), Text(DiscordGeneralChannelId),
            Text(DiscordDashboardChannelId), Text(DiscordEventLogChannelId), Text(DiscordAdminRoleId), DiscordMentionAdmins ?? true));
    }
}