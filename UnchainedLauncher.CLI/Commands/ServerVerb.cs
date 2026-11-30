using CommandLine;
using System.ComponentModel.DataAnnotations;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Processes.Chivalry;

namespace UnchainedLauncher.CLI.Commands;

[Verb("server", HelpText = "Launch and monitor an Unchained server.")]
internal sealed class ServerVerb : LaunchVerb {
    [Option("no-spawn-console", HelpText = "Prevent plugin console creation without attaching stdout/stderr.")] public bool NoSpawnConsole { get; set; }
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
    [Option("no-tui", HelpText = "Periodic plain-text status instead of dashboard.")] public bool NoTui { get; set; }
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


    private sealed class DirectLaunch : LaunchConfiguration { }

    protected override CliLaunchOptions BuildOptions(string[] gameArgs) {
        var launch = Configure(new DirectLaunch(), gameArgs);
        var settings = new ServerSettings { SavedDirSuffix = SavedDirSuffix ?? "UnchainedCLI", ModSetup = ModSetup() };
        settings.NoSpawnConsole = NoSpawnConsole;
        settings.Name = Name ?? settings.Name;
        settings.Description = Description ?? settings.Description;
        settings.StartingMap = StartingMap.SingleOrDefault() ?? settings.StartingMap;
        settings.Password = Password;
        settings.LocalIp = LocalIp;
        settings.GamePort = GamePort ?? settings.GamePort;
        settings.PingPort = PingPort ?? settings.PingPort;
        settings.QueryPort = QueryPort ?? settings.QueryPort;
        settings.RconPort = RconPort ?? settings.RconPort;
        settings.Headless = Headless ?? settings.Headless;
        settings.CensorMode = CensorMode ?? settings.CensorMode;
        settings.Register = Register;
        settings.DesyncPatch = !NoDesyncPatch;
        settings.UseBackendBanlist = !NoBackendBanlist;
        settings.ModActors = [.. ServerMod];
        settings.Discord = new DiscordSettings {
            BotToken = DiscordBotToken,
            AdminChannelId = DiscordAdminChannelId,
            GeneralChannelId = DiscordGeneralChannelId,
            DashboardChannelId = DiscordDashboardChannelId,
            EventLogChannelId = DiscordEventLogChannelId,
            AdminRoleId = DiscordAdminRoleId,
            MentionAdmins = DiscordMentionAdmins ?? true
        };
        try { Validator.ValidateObject(settings, new ValidationContext(settings), validateAllProperties: true); }
        catch (ValidationException ex) { throw new ArgumentException(ex.Message); }
        return new ServerOptions(new SharedLaunchOptions(launch, Directory.GetCurrentDirectory(), server: settings), settings, NoTui);
    }
}