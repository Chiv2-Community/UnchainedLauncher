using CommunityToolkit.Mvvm.Input;
using LanguageExt;
using log4net;
using PropertyChanged;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using UnchainedLauncher.Core.Extensions;
using UnchainedLauncher.Core.INIModels;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.GUI.Services;
using UnchainedLauncher.GUI.ViewModels.ServersTab.IniSections;
using UnchainedLauncher.GUI.ViewModels.ServersTab.Sections;
using UnchainedLauncher.UnrealModScanner.GUI.ViewModels;
using UnchainedLauncher.UnrealModScanner.JsonModels;

// TODO: This whole class and its composing members are a mess. Clean it up.
namespace UnchainedLauncher.GUI.ViewModels.ServersTab {

    public class ServerConfigurationCodec : DerivedJsonCodec<ObservableCollection<ServerConfiguration>,
        ObservableCollection<ServerConfigurationVM>> {

        public ServerConfigurationCodec(
            IModManager modManager,
            ModScanTabVM modScanTab,
            AvailableModsAndMapsService availableModsAndMaps) : base(
            ToJsonType,
            conf => ToClassType(conf, modManager, modScanTab, availableModsAndMaps)
        ) { }

        public static ObservableCollection<ServerConfigurationVM> ToClassType(
            ObservableCollection<ServerConfiguration> configurations,
            IModManager modManager,
            ModScanTabVM modScanTab,
            AvailableModsAndMapsService availableModsAndMaps) =>
            new ObservableCollection<ServerConfigurationVM>(configurations.Select(conf =>
                conf.Name == null // Should be impossible, but sometimes older dev builds have null names
                    ? new ServerConfigurationVM(modManager, modScanTab, availableModsAndMaps)
                    : new ServerConfigurationVM(
                        modManager,
                        modScanTab,
                        availableModsAndMaps,
                        conf.Name,
                        conf.Description,
                        conf.Password,
                        conf.LocalIp,
                        conf.GamePort,
                        conf.RconPort,
                        conf.A2SPort,
                        conf.PingPort,
                        conf.ShowInServerBrowser,
                        conf.FFAScoreLimit,
                        conf.FFATimeLimit,
                        conf.TDMTicketCount,
                        conf.TDMTimeLimit,
                        conf.PlayerBotCount,
                        conf.WarmupTime,
                        conf.AdditionalCLIArgs,
                        conf.EnabledServerModList,
                        conf.DiscordBotToken,
                        conf.DiscordAdminChannelId,
                        conf.DiscordGeneralChannelId,
                        conf.DiscordDashboardChannelId,
                        conf.DiscordEventLogChannelId,
                        conf.DiscordAdminRoleId,
                        conf.DiscordMentionAdmins,
                        conf.DesyncPatch,
                        conf.UseBackendBanlist,
                        conf.CensorMode,
                        conf.IniSettings,
                        conf.IniFingerprint
                    )
            ));


        public static ObservableCollection<ServerConfiguration> ToJsonType(
            ObservableCollection<ServerConfigurationVM> configurations) =>
            new ObservableCollection<ServerConfiguration>(
                configurations.Select(conf => conf.ToServerConfiguration())
            );

    }

    public record ServerConfiguration(
        string Name = "My Server",
        string Description = "My Server Description",
        string Password = "",
        string? LocalIp = null,
        int GamePort = 7777,
        int RconPort = 9001,
        int A2SPort = 7071,
        int PingPort = 3075,
        string NextMapPath = "FFA_Courtyard",
        bool ShowInServerBrowser = true,
        int? FFAScoreLimit = null,
        int? FFATimeLimit = null,
        int? TDMTicketCount = null,
        int? TDMTimeLimit = null,
        int? PlayerBotCount = null,
        int? WarmupTime = null,
        string AdditionalCLIArgs = "",
        [property: JsonConverter(typeof(ServerBlueprintSelectionsConverter))]
        ObservableCollection<BlueprintDto>? EnabledServerModList = null,
        string? DiscordBotToken = null,
        string? DiscordAdminChannelId = null,
        string? DiscordGeneralChannelId = null,
        string? DiscordDashboardChannelId = null,
        string? DiscordEventLogChannelId = null,
        string? DiscordAdminRoleId = null,
        bool DiscordMentionAdmins = true,
        bool DesyncPatch = false,
        bool UseBackendBanlist = true,
        CensorArg CensorMode = CensorArg.Standard) {

        public string SavedDirSuffix => ServerConfigurationVM.SavedDirSuffix(Name);
        public Chivalry2INI? IniSettings { get; init; }
        public string? IniFingerprint { get; init; }

        public override string ToString() {
            var modListStr = EnabledServerModList == null
                ? "null"
                : string.Join(", ", EnabledServerModList.Select(mod => mod?.ToString() ?? "null"));
            return
                $"ServerConfiguration({Name}, {Description}, {Password}, {LocalIp}, {GamePort}, {RconPort}, {A2SPort}, {PingPort}, {NextMapPath}, {ShowInServerBrowser}, [{modListStr}])";
        }
    }

    [AddINotifyPropertyChangedInterface]
    public partial class ServerConfigurationVM : INotifyPropertyChanged {
        private static readonly ILog Logger = LogManager.GetLogger(nameof(ServerConfigurationVM));

        public IpNetDriverSectionVM IpNetDriver { get; } = new();
        public GameSessionSectionVM GameSession { get; } = new();
        public TBLGameModeSectionVM GameMode { get; } = new();
        public LtsGameModeSectionVM LTS { get; } = new();
        public ArenaGameModeSectionVM Arena { get; } = new();
        public TBLGameUserSettingsSectionVM UserSettings { get; } = new();
        public FfaConfigurationSectionVM FFA { get; private set; }
        public TdmConfigurationSectionVM TDM { get; private set; }


        public BaseConfigurationSectionVM BaseConfigurationSection { get; }
        public AdvancedConfigurationSectionVM AdvancedConfigurationSection { get; }
        public BalanceSectionVM BalanceSection { get; }

        public bool IsDesyncPatchEnabled => BaseConfigurationSection.DesyncPatch;

        public string Name {
            get;
            set {
                if (string.IsNullOrWhiteSpace(Name)) {
                    field = value;
                    return;
                }

                var oldSuffix = SavedDirSuffix(Name);

                field = value.Trim();
                var newSuffix = SavedDirSuffix(Name);

                if (Directory.Exists(FilePaths.Chiv2ConfigPath(oldSuffix))) {
                    if (Directory.Exists(FilePaths.Chiv2ConfigPath(newSuffix))) {
                        // Replace the old one
                        Directory.Delete(FilePaths.Chiv2ConfigPath(newSuffix), true);
                    }

                    Directory.CreateDirectory(Directory.GetParent(FilePaths.Chiv2ConfigPath(newSuffix))!.FullName);
                    Directory.Move(FilePaths.Chiv2ConfigPath(oldSuffix), FilePaths.Chiv2ConfigPath(newSuffix));
                }
            }
        }

        public string Description { get; set; }
        public string Password { get; set; }
        public int GamePort { get; set; }
        public int RconPort { get; set; }
        public int A2SPort { get; set; }
        public int PingPort { get; set; }
        public string LocalIp { get; set; }
        public bool UseBackendBanlist { get; set; }

        public static string SavedDirSuffix(string name) {
            var validChars = "_0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
            var sb = new StringBuilder();
            name.ForEach(c => sb.Append(validChars.Contains(c) ? c : '_'));
            return sb.ToString();
        }


        public void LoadINI(string? name, bool desyncPatch) {
            var ini = Chivalry2INI.LoadINIProfile(SavedDirSuffix(name ?? Name));
            LoadINI(ini, desyncPatch);
            _iniFingerprint = ReadIniFingerprint(name ?? Name);
        }

        private string? _iniFingerprint;

        private static string ReadIniFingerprint(string name) {
            var directory = FilePaths.Chiv2ConfigPath(SavedDirSuffix(name));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var file in new[] { "Engine.ini", "Game.ini", "GameUserSettings.ini" }) {
                var path = Path.Combine(directory, file);
                hash.AppendData(new byte[] { File.Exists(path) ? (byte)1 : (byte)0 });
                if (File.Exists(path)) {
                    var bytes = File.ReadAllBytes(path);
                    hash.AppendData(BitConverter.GetBytes(bytes.LongLength));
                    hash.AppendData(bytes);
                }
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        private void LoadINI(Chivalry2INI ini, bool desyncPatch) {
            IpNetDriver.LoadFrom(ini.Engine.IpNetDriver);

            // This method is called during initialization, before the base configuration section is initialized.
            // Therefore, we cannot use the "IsDesyncPatchEnabled" property and must use the param passed in here.
            GameSession.LoadFrom(ini.Game.GameSession, desyncPatch);
            GameMode.DefaultMaxPlayers = GameSession.MaxPlayers;
            GameMode.LoadFrom(ini.Game.TBLGameMode, AvailableMaps);

            LTS.LoadFrom(ini.Game.LTSGameMode);
            Arena.LoadFrom(ini.Game.ArenaGameMode);
            UserSettings.LoadFrom(ini.GameUserSettings.TBLGameUserSettings);
        }

        public bool SaveINI() {
            var ini = ToChivalry2INI();
            return ini.SaveINIProfile(SavedDirSuffix(Name));
        }

        private Chivalry2INI ToChivalry2INI() {
            var engineIni = new EngineINI(IpNetDriver.ToModel());

            var gameSessionModel = GameSession.ToModel(IsDesyncPatchEnabled);

            var gameIni = new GameINI(
                gameSessionModel,
                GameMode.ToModel(),
                LTS.ToModel(),
                Arena.ToModel(),
                GameINI.Default.TBLTitleScreen,
                GameINI.Default.TBLGameInstance
            );

            var userSettingsIni = new GameUserSettingsINI(UserSettings.ToModel());
            return new Chivalry2INI(engineIni, gameIni, userSettingsIni);
        }

        public ObservableCollection<MapDto> AvailableMaps => _availableModsAndMaps.AvailableMaps;

        private readonly ObservableCollection<BlueprintDto> _enabledServerModList;
        private readonly IModManager _modManager;
        public ObservableCollection<BlueprintDto> EnabledServerModList {
            get {
                ResolveLegacyServerSelections();
                return _enabledServerModList;
            }
        }

        private void ResolveLegacyServerSelections() {
            if (_enabledServerModList is ServerBlueprintSelections selections)
                selections.ResolveLegacySelections(_modManager);
        }

        private void OnModMetadataRefreshed(object? sender, EventArgs args) => ResolveLegacyServerSelections();
        private void OnModStateChanged(object? sender, EventArgs args) => ReconcileServerBlueprintSelections();
        public ObservableCollection<BlueprintDto> AvailableServerModBlueprints => _availableModsAndMaps.AvailableServerModBlueprints;
        public ObservableCollection<ServerModActorVM> AvailableServerModActors => _availableModsAndMaps.AvailableServerModActors;
        public LocalModScanVM LocalModScan => _availableModsAndMaps.LocalModScan;

        private ModScanTabVM _modScanTab;
        private readonly AvailableModsAndMapsService _availableModsAndMaps;

        public ServerConfigurationVM(
            IModManager modManager,
            ModScanTabVM modScanTab,
            AvailableModsAndMapsService availableModsAndMaps,
            string name = "My Server",
            string description = "My Server Description",
            string password = "",
            string? localIp = null,
            int gamePort = 7777,
            int rconPort = 9001,
            int a2SPort = 7071,
            int pingPort = 3075,
            bool showInServerBrowser = true,
            int? ffaScoreLimit = null,
            int? ffaTimeLimit = null,
            int? tdmTicketCount = null,
            int? tdmTimeLimit = null,
            int? playerBotCount = null,
            int? warmupTime = null,
            string additionalCliArgs = "",
            ObservableCollection<BlueprintDto>? enabledServerModList = null,
            string? discordBotToken = null,
            string? discordAdminChannelId = null,
            string? discordGeneralChannelId = null,
            string? discordDashboardChannelId = null,
            string? discordEventLogChannelId = null,
            string? discordAdminRoleId = null,
            bool discordMentionAdmins = true,
            bool desyncPatch = false,
            bool useBackendBanlist = true,
            CensorArg censorMode = CensorArg.Standard,
            Chivalry2INI? iniSettings = null,
            string? iniFingerprint = null
        ) {
            _modScanTab = modScanTab;
            _availableModsAndMaps = availableModsAndMaps;
            Description = description;
            Password = password;
            RconPort = rconPort;
            A2SPort = a2SPort;
            PingPort = pingPort;
            GamePort = gamePort;
            UseBackendBanlist = useBackendBanlist;

            _modManager = modManager;
            _enabledServerModList = enabledServerModList ?? new ObservableCollection<BlueprintDto>();
            ResolveLegacyServerSelections();
            WeakEventManager<IModManager, EventArgs>.AddHandler(modManager, nameof(IModManager.MetadataRefreshed), OnModMetadataRefreshed);
            WeakEventManager<AvailableModsAndMapsService, EventArgs>.AddHandler(availableModsAndMaps,
                nameof(AvailableModsAndMapsService.ModStateChanged), OnModStateChanged);

            // We set the Name after loading INI, because there may be some existing config that we want to load first
            // And setting the name overwrites it.
            _iniFingerprint = ReadIniFingerprint(name);
            if (iniSettings == null || iniFingerprint != null && iniFingerprint != _iniFingerprint)
                LoadINI(name, desyncPatch);
            else LoadINI(iniSettings, desyncPatch);
            Name = name;


            LocalIp = localIp == null ? DetermineLocalIp() : localIp.Trim();


            BaseConfigurationSection = new BaseConfigurationSectionVM(
                GameMode,
                UserSettings,
                GameSession,
                AvailableMaps,
                desyncPatch,
                censorMode
            );

            AdvancedConfigurationSection = new AdvancedConfigurationSectionVM(
                IpNetDriver,
                GameMode,
                showInServerBrowser,
                playerBotCount,
                warmupTime,
                additionalCliArgs,
                discordBotToken,
                discordAdminChannelId,
                discordGeneralChannelId,
                discordDashboardChannelId,
                discordEventLogChannelId,
                discordAdminRoleId,
                discordMentionAdmins,
                useBackendBanlist
            );

            BalanceSection = new BalanceSectionVM(GameMode);

            TDM = new TdmConfigurationSectionVM(tdmTimeLimit, tdmTicketCount);
            FFA = new FfaConfigurationSectionVM(ffaTimeLimit, ffaScoreLimit);

        }

        public void EnableServerBlueprintMod(BlueprintDto blueprint) {
            var selections = EnabledServerModList;
            if (!selections.Any(selected => ServerBlueprintIdentity.Same(selected, blueprint))) selections.Add(blueprint);
        }

        public void DisableServerBlueprintMod(BlueprintDto blueprint) {
            var selections = EnabledServerModList;
            foreach (var selected in selections.Where(selected => ServerBlueprintIdentity.Same(selected, blueprint)).ToArray())
                selections.Remove(selected);
        }

        public async Task<BlueprintDto[]> PrepareServerBlueprintsForLaunch() {
            await _availableModsAndMaps.RefreshCatalogAsync();
            ReconcileServerBlueprintSelections();
            var selections = EnabledServerModList;
            var selectedPaths = selections.Select(actor => actor.ClassPath)
                .Where(path => !string.IsNullOrWhiteSpace(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var active = AvailableServerModBlueprints
                .Where(actor => actor.ClassPath != null && selectedPaths.Contains(actor.ClassPath))
                .DistinctBy(actor => actor.ClassPath, StringComparer.OrdinalIgnoreCase).ToArray();
            var normalized = selections.DistinctBy(ServerBlueprintIdentity.Key, StringComparer.OrdinalIgnoreCase)
                .Select(actor => active.FirstOrDefault(current => string.Equals(current.ClassPath, actor.ClassPath,
                    StringComparison.OrdinalIgnoreCase)) ?? actor).ToArray();
            selections.Clear();
            foreach (var actor in normalized) selections.Add(actor);
            return active;
        }

        private void ReconcileServerBlueprintSelections() {
            foreach (var actor in _availableModsAndMaps.GetConfirmedInactiveSelections(EnabledServerModList))
                _enabledServerModList.Remove(actor);
        }

        [RelayCommand]
        public void AutoFillIp() {
            LocalIp = DetermineLocalIp();
        }

        private string DetermineLocalIp() => GetAllLocalIPv4().FirstOrDefault("127.0.0.1");

        public static string[] GetAllLocalIPv4() =>
            NetworkInterface
                .GetAllNetworkInterfaces()
                .Where(x => x.OperationalStatus == OperationalStatus.Up)
                .SelectMany(x => x.GetIPProperties().UnicastAddresses)
                .Where(ip => ip.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(x => x.Address.ToString())
                .ToArray();

        public ServerConfiguration ToServerConfiguration() => new ServerConfiguration(
            Name,
            Description,
            Password,
            LocalIp,
            GamePort,
            RconPort,
            A2SPort,
            PingPort,
            DetermineNextMap(),
            AdvancedConfigurationSection.ShowInServerBrowser,
            FFA.FFAScoreLimit,
            FFA.FFATimeLimit,
            TDM.TDMTicketCount,
            TDM.TDMTimeLimit,
            AdvancedConfigurationSection.PlayerBotCount,
            AdvancedConfigurationSection.WarmupTime,
            AdvancedConfigurationSection.AdditionalCLIArgs,
            EnabledServerModList,
            AdvancedConfigurationSection.DiscordBotToken,
            AdvancedConfigurationSection.DiscordAdminChannelId,
            AdvancedConfigurationSection.DiscordGeneralChannelId,
            AdvancedConfigurationSection.DiscordDashboardChannelId,
            AdvancedConfigurationSection.DiscordEventLogChannelId,
            AdvancedConfigurationSection.DiscordAdminRoleId,
            AdvancedConfigurationSection.DiscordMentionAdmins,
            BaseConfigurationSection.DesyncPatch,
            AdvancedConfigurationSection.UseBackendBanlist,
            BaseConfigurationSection.CensorMode
        ) { IniSettings = ToChivalry2INI(), IniFingerprint = _iniFingerprint };

        private string DetermineNextMap() {
            // Prefer the selected rotation entry. If rotation is empty, fall back to a safe default.
            if (GameMode.MapList.Count == 0) return AvailableMaps.FirstOrDefault()?.TravelToMapString() ?? "FFA_Courtyard";

            var idx = GameMode.MapListIndex;
            if (idx < 0 || idx >= GameMode.MapList.Count) {
                idx = 0;
            }

            var selectedMap = GameMode.MapList[idx];

            return selectedMap.TravelString;
        }

        public override string ToString() {
            var enabledMods = string.Join(", ", EnabledServerModList.Select(mod => mod?.ToString() ?? "null"));
            return
                $"ServerConfigurationVM({Name}, {Description}, {Password}, {LocalIp}, {GamePort}, {RconPort}, {A2SPort}, {PingPort}, {DetermineNextMap()}, {AdvancedConfigurationSection.ShowInServerBrowser}, [{enabledMods}])";
        }


        [RelayCommand]
        private void OpenIniFolder() {
            try {
                var iniDir = FilePaths.Chiv2ConfigPath(SavedDirSuffix(Name));
                if (!SaveINI()) throw new IOException("Could not prepare the INI directory.");

                Process.Start(new ProcessStartInfo {
                    FileName = iniDir,
                    UseShellExecute = true
                });
            }
            catch (Exception ex) {
                Logger.Warn("Failed to open INI folder", ex);
            }
        }

        [RelayCommand]
        private void ReloadIni() {
            LoadINI(Name, IsDesyncPatchEnabled);
        }
    }
}