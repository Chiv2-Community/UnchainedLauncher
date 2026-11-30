using System.ComponentModel.DataAnnotations;
using UnchainedLauncher.CLI.Configuration;

namespace UnchainedLauncher.CLI.Commands;

internal sealed class ServerCommandDefinition : LaunchCommandDefinition {
    private sealed class CommandLineServerConfiguration : LaunchConfiguration { }
    private readonly LaunchConfiguration _launch;
    private readonly ServerSettings _settings;
    private bool _noTui;

    public ServerCommandDefinition() : this(new CommandLineServerConfiguration(), new ServerSettings()) { }

    private ServerCommandDefinition(LaunchConfiguration launch, ServerSettings settings) : base("server", "Launch and monitor an Unchained server.", launch) {
        _launch = launch;
        _settings = settings;
        var setup = new ModSetupConfiguration();
        settings.ModSetup = setup;
        AddSharedOptions("UnchainedCLI", value => settings.SavedDirSuffix = value, setup);
        Flag("--no-spawn-console", "Prevent plugin console creation without attaching stdout/stderr.", value => settings.NoSpawnConsole = value);
        Add("--name", "Server name.", settings.Name, value => settings.Name = value);
        Add("--description", "Description / MOTD.", settings.Description, value => settings.Description = value);
        Add("--starting-map", "Initial map.", settings.StartingMap, value => settings.StartingMap = value);
        Add<string?>("--password", "Server password.", null, value => settings.Password = value);
        Add<string?>("--local-ip", "Override auto-detected local IPv4 (VPN/multi-NIC).", null, value => settings.LocalIp = value);
        Add("--game-port", "Game port.", settings.GamePort, value => settings.GamePort = value);
        Add("--ping-port", "Ping port.", settings.PingPort, value => settings.PingPort = value);
        Add("--query-port", "A2S query port.", settings.QueryPort, value => settings.QueryPort = value);
        Add("--rcon-port", "RCON port.", settings.RconPort, value => settings.RconPort = value);
        Add("--headless", "Run without rendering (true/false). Rendering requires --no-desync-patch.", settings.Headless, value => settings.Headless = value);
        Add("--censor-mode", "none, standard, sex, or zealous.", settings.CensorMode, value => settings.CensorMode = value);
        Flag("--register", "List in the server browser.", value => settings.Register = value);
        Flag("--no-tui", "Periodic plain-text status instead of dashboard.", value => _noTui = value);
        Flag("--no-desync-patch", "Disable the default-enabled desync patch.", value => settings.DesyncPatch = !value);
        Flag("--no-backend-banlist", "Disable the default-enabled backend banlist.", value => settings.UseBackendBanlist = !value);
        Many("--server-mod", "Activate a blueprint class (separate from pak installation).", value => settings.ModActors = value);
        var discord = new DiscordSettings();
        settings.Discord = discord;
        AddDiscordOptions(discord);
    }

    private void AddDiscordOptions(DiscordSettings discord) {
        Add<string?>("--discord-bot-token", "Bot token; requires at least one channel.", null, value => discord.BotToken = value);
        Add<string?>("--discord-admin-channel-id", "Admin channel.", null, value => discord.AdminChannelId = value);
        Add<string?>("--discord-general-channel-id", "General channel.", null, value => discord.GeneralChannelId = value);
        Add<string?>("--discord-dashboard-channel-id", "Dashboard channel.", null, value => discord.DashboardChannelId = value);
        Add<string?>("--discord-event-log-channel-id", "Event-log channel.", null, value => discord.EventLogChannelId = value);
        Add<string?>("--discord-admin-role-id", "Admin role.", null, value => discord.AdminRoleId = value);
        Add("--discord-mention-admins", "Mention admins (true/false).", true, value => discord.MentionAdmins = value);
    }

    protected override CliLaunchOptions BuildOptions() {
        try { Validator.ValidateObject(_settings, new ValidationContext(_settings), validateAllProperties: true); }
        catch (ValidationException ex) { throw new ArgumentException(ex.Message); }
        return new ServerOptions(new SharedLaunchOptions(_launch, Directory.GetCurrentDirectory(), server: _settings), _settings, _noTui);
    }
}