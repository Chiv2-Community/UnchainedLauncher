using CommunityToolkit.Mvvm.Input;
using LanguageExt;
using LanguageExt.Pipes;
using log4net;
using PropertyChanged;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using UnchainedLauncher.Core.Extensions;
using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Services.Mods;
using UnchainedLauncher.Core.Services.Processes;
using UnchainedLauncher.Core.Services.Processes.Chivalry;
using UnchainedLauncher.Core.Services.Server;
using UnchainedLauncher.Core.Services.Server.A2S;
using UnchainedLauncher.Core.Utilities;
using UnchainedLauncher.GUI.Services;
using UnchainedLauncher.UnrealModScanner.GUI.ViewModels;
using UnchainedLauncher.UnrealModScanner.JsonModels;

// using Unchained.ServerBrowser.Client; // avoid Option<> name collision with LanguageExt

namespace UnchainedLauncher.GUI.ViewModels.ServersTab {
    using static LanguageExt.Prelude;
    using static Successors;

    public class ServerTabCodec : DerivedJsonCodec<ServersTabMetadata, ServersTabVM> {

        public ServerTabCodec(SettingsVM settings,
            IModManager modManager,
            ModScanTabVM modScanTab,
            IUserDialogueSpawner dialogueSpawner,
            IChivalry2Launcher launcher,
            ObservableCollection<ServerConfigurationVM> serverConfigs,
            IChivalryProcessWatcher processWatcher,
            AvailableModsAndMapsService availableModsAndMaps) : base(
            ToJsonType,
            conf => ToClassType(conf, settings, modManager, modScanTab, dialogueSpawner, launcher, serverConfigs, processWatcher, availableModsAndMaps)
        ) { }

        public static ServersTabVM ToClassType(
            ServersTabMetadata serversTabMetadata,
            SettingsVM settings,
            IModManager modManager,
            ModScanTabVM modScanTab,
            IUserDialogueSpawner dialogueSpawner,
            IChivalry2Launcher launcher,
            ObservableCollection<ServerConfigurationVM> serverConfigs,
            IChivalryProcessWatcher processWatcher,
            AvailableModsAndMapsService availableModsAndMaps
        ) {
            var vm = new ServersTabVM(settings, modManager, modScanTab, dialogueSpawner, launcher, serverConfigs, processWatcher, availableModsAndMaps);
            serversTabMetadata.ConfigNameToProcessIDMap.ForEach(pair => {
                var (confName, pid) = pair;
                var config = serverConfigs.FirstOrDefault(conf => conf.Name == confName);
                if (config == null) return;
                vm.AttachRunningServerByPid(config, pid);
            });
            vm.SetSelectedConfigurationByName(serversTabMetadata.SelectedConfigurationName);

            return vm;
        }


        public static ServersTabMetadata ToJsonType(ServersTabVM serversTabVM) {
            var selectedConfig =
                serversTabVM.SelectedConfiguration ?? serversTabVM.ServerConfigs.FirstOrDefault();

            var procMap =
                serversTabVM.RunningServers.Select(conf => (conf.configuration.Name, conf.live.Server.ServerProcess.Id));

            return new ServersTabMetadata(selectedConfig?.Name ?? "", procMap.ToDictionary());
        }

    }

    public record ServersTabMetadata(
        string SelectedConfigurationName,
        Dictionary<string, int> ConfigNameToProcessIDMap
    );


    [AddINotifyPropertyChangedInterface]
    public partial class ServersTabVM : IDisposable {
        private static readonly ILog Logger = LogManager.GetLogger(nameof(ServersTabVM));
        private static Dispatcher UiDispatcher => Application.Current.Dispatcher;

        private static Task UiInvokeAsync(Action action) => UiDispatcher.InvokeAsync(action).Task;

        private static Task<T> UiInvokeAsync<T>(Func<Task<T>> func) => UiDispatcher.InvokeAsync(func).Task.Unwrap();

        public SettingsVM Settings { get; }
        public readonly IChivalry2Launcher Launcher;
        public IModManager ModManager { get; }
        public IUserDialogueSpawner DialogueSpawner;
        public ObservableCollection<ServerConfigurationVM> ServerConfigs { get; }
        public ObservableCollection<(ServerConfigurationVM configuration, ServerVM live)> RunningServers { get; } = new();
        private IChivalryProcessWatcher ProcessWatcher { get; }
        private readonly Action Shutdown;

        [DependsOn(nameof(SelectedConfiguration), "SelectedConfiguration.IsDesyncPatchEnabled", "Settings.CanLaunch")]
        public bool CanLaunchNonHeadless => Settings.CanLaunch && !(SelectedConfiguration?.IsDesyncPatchEnabled ?? false);

        [DependsOn(nameof(SelectedConfiguration), "SelectedConfiguration.IsDesyncPatchEnabled")]
        public string LaunchServerToolTip => (SelectedConfiguration?.IsDesyncPatchEnabled ?? false)
            ? "Launch Server is disabled because Desync Patch is enabled. Only headless launches work with Desync Patch."
            : "For debugging purposes only. Does not work with the desync patch";

        public ServerConfigurationVM? SelectedConfiguration {
            get;
            set {
                field = value;
                UpdateVisibility();
            }
        }

        public ServerVM? SelectedServer { get; private set; }

        public Visibility ConfigurationEditorVisibility { get; private set; }
        public Visibility LiveServerVisibility { get; private set; }

        private AvailableModsAndMapsService _availableModsAndMaps;
        private ModScanTabVM _modScanTab;

        public ServersTabVM(SettingsVM settings,
                            IModManager modManager,
                            ModScanTabVM modScanTab,
                            IUserDialogueSpawner dialogueSpawner,
                            IChivalry2Launcher launcher,
                            ObservableCollection<ServerConfigurationVM> serverConfigs,
                            IChivalryProcessWatcher processWatcher,
                            AvailableModsAndMapsService availableModsAndMaps,
                            Action? shutdown = null) {
            ServerConfigs = serverConfigs;
            _availableModsAndMaps = availableModsAndMaps;
            _modScanTab = modScanTab;

            ServerConfigs.CollectionChanged += (_, _) => {
                UpdateVisibility();
            };

            RunningServers.CollectionChanged += (_, _) => UpdateVisibility();
            Settings = settings;
            Launcher = launcher;
            DialogueSpawner = dialogueSpawner;
            ModManager = modManager;
            ProcessWatcher = processWatcher;
            Shutdown = shutdown ?? (() => Application.Current.Shutdown(0));

            if (ServerConfigs?.Count == 0) {
                CreateNewConfig();
            }

            SelectedConfiguration = ServerConfigs?.FirstOrDefault();
            UpdateVisibility();
        }

        [RelayCommand]
        public async Task LaunchHeadless() => await LaunchSelected(true);

        [RelayCommand]
        public async Task LaunchServer() => await LaunchSelected(false);

        [RelayCommand]
        public Task ShutdownServer() {
            if (SelectedServer == null) return Task.CompletedTask;
            return Task.Run(() => SelectedServer.DisposeServer());
        }

        [RelayCommand]
        public void CreateNewConfig() {
            var newConfig = new ServerConfigurationVM(ModManager, _modScanTab, _availableModsAndMaps);

            var occupiedPorts = new Set<int>().AddRange(
                ServerConfigs.SelectMany(conf => new[] { conf.A2SPort, conf.GamePort, conf.PingPort, conf.RconPort })
            );

            // try to make the new template nice
            if (SelectedConfiguration != null) {
                // increment ports so that added server is not incompatible with other templates
                var oldConfig = SelectedConfiguration;
                (newConfig.GamePort, occupiedPorts) = ReserveRestrictedSuccessor(oldConfig.GamePort, occupiedPorts);
                (newConfig.PingPort, occupiedPorts) = ReserveRestrictedSuccessor(oldConfig.PingPort, occupiedPorts);
                (newConfig.A2SPort, occupiedPorts) = ReserveRestrictedSuccessor(oldConfig.A2SPort, occupiedPorts);
                (newConfig.RconPort, _) = ReserveRestrictedSuccessor(oldConfig.RconPort, occupiedPorts);

                newConfig.Name = TextualSuccessor(oldConfig.Name);
            }

            ServerConfigs.Add(newConfig);
            SelectedConfiguration = newConfig;
        }

        [RelayCommand]
        public void RemoveConfiguration() {
            if (SelectedConfiguration != null) {
                ServerConfigs.Remove(SelectedConfiguration);
            }
            SelectedConfiguration = ServerConfigs.FirstOrDefault();
        }

        public async Task LaunchSelected(bool headless = false) {
            var configuration = SelectedConfiguration;
            if (configuration == null) return;

            var enabledServerBlueprintDtos = await configuration.PrepareServerBlueprintsForLaunch();
            var requestedServerBlueprintDtos = configuration.EnabledServerModList.ToArray();
            var formData = configuration.ToServerConfiguration();

            var maybeProcess = await LaunchServerWithOptions(formData, headless, enabledServerBlueprintDtos);
            maybeProcess.IfSome(process => {
                var server = CreateServer(process, formData, headless, enabledServerBlueprintDtos);
                var serverVm = new ServerVM(server, formData.Name, configuration.AvailableMaps);
                serverVm.StartUpdateLoop();
                var runningTuple = (configuration, serverVm);
                UiDispatcher.Invoke(() => RunningServers.Add(runningTuple));

                _ = AttachServerExitWatcher(process, formData, requestedServerBlueprintDtos, headless, runningTuple);
            });
        }

        public void AttachRunningServerByPid(ServerConfigurationVM conf, int pid) {
            var proc = FindExistingRunningServer(conf, pid);

            if (proc == null) {
                Logger.Debug($"Failed to find existing server process with PID {pid}. It has probably been shutdown since the launcher was last launched.");
                return;
            }

            var serverModArray = conf.EnabledServerModList
                .DistinctBy(ServerBlueprintIdentity.Key, StringComparer.OrdinalIgnoreCase).ToArray();

            var formData = conf.ToServerConfiguration();
            var server = CreateServer(proc, formData, false, serverModArray);
            var serverVm = new ServerVM(server, conf.Name, conf.AvailableMaps);
            serverVm.StartUpdateLoop();
            RunningServers.Add((conf, serverVm));
            _ = AttachServerExitWatcher(proc, formData, serverModArray, false, (conf, serverVm));
        }

        public void AttachServerExitWatcher(Process process, ServerConfigurationVM config, ObservableCollection<BlueprintDto>? enabledServerModBlueprintDtos, bool headless, (ServerConfigurationVM, ServerVM) runningTuple) {
            process.EnableRaisingEvents = true;
            process.Exited += (sender, args) => {
                RunningServers.Remove(runningTuple);
                Logger.Debug($"Server process with PID {process.Id} has exited. Removing from running servers list.");
            };
        }

        public void SetSelectedConfigurationByName(string name) {
            SelectedConfiguration = ServerConfigs.FirstOrDefault(conf => conf.Name == name);
        }

        private static Process? FindProcessByID(int pid) {
            try { return Process.GetProcessById(pid); }
            catch (ArgumentException) { return null; }
        }

        private Process? FindExistingRunningServer(ServerConfigurationVM config, int pid) {
            var proc = FindProcessByID(pid);

            if (proc == null) return null;

            // We just check if it has all the ports in the arg list somewhere. Don't really want to bother
            // with making sure the args are all correct. This should be good enough for a presumptive check.
            string[] argsToFind = [
                config.A2SPort.ToString(),
                config.RconPort.ToString(),
                config.GamePort.ToString(),
                config.PingPort.ToString(),
            ];

            ExternalProcess.Retrieve(proc, out var procCmdLine);
            return argsToFind.Any(arg => !procCmdLine.Contains(arg)) ? null : proc;
        }


        public void UpdateVisibility() {
            SelectedServer = RunningServers.FirstOrDefault(e => e.configuration == SelectedConfiguration).live;
            var isSelectedRunning = SelectedServer != null;

            ConfigurationEditorVisibility = isSelectedRunning || ServerConfigs.Length() == 0 ? Visibility.Hidden : Visibility.Visible;
            LiveServerVisibility = !isSelectedRunning ? Visibility.Hidden : Visibility.Visible;
        }

        private ServerLaunchOptions BuildServerLaunchOptions(ServerConfiguration formData, bool headless, IEnumerable<BlueprintDto> enabledServerModBlueprints) {
            // Build DiscordIntegrationLaunchOptions only if both required fields are present
            var discordBotToken = formData.DiscordBotToken?.Trim();
            var adminChannelId = formData.DiscordAdminChannelId?.Trim();
            var generalChannelId = formData.DiscordGeneralChannelId?.Trim();
            var dashboardChannelId = formData.DiscordDashboardChannelId?.Trim();
            var eventLogChannelId = formData.DiscordEventLogChannelId?.Trim();

            var hasAtLeastOneChannelId = !string.IsNullOrEmpty(adminChannelId) ||
                                         !string.IsNullOrEmpty(generalChannelId) ||
                                         !string.IsNullOrEmpty(dashboardChannelId) ||
                                         !string.IsNullOrEmpty(eventLogChannelId);

            var discordIntegration = (
                !string.IsNullOrEmpty(discordBotToken) &&
                hasAtLeastOneChannelId
            )
                ? Some(new DiscordIntegrationLaunchOptions(
                    discordBotToken,
                    Optional(adminChannelId).Filter(s => s.Length > 0),
                    Optional(generalChannelId).Filter(s => s.Length > 0),
                    Optional(dashboardChannelId).Filter(s => s.Length > 0),
                    Optional(eventLogChannelId).Filter(s => s.Length > 0),
                    Optional(formData.DiscordAdminRoleId?.Trim()).Filter(s => s.Length > 0),
                    formData.DiscordMentionAdmins
                ))
                : None;

            return new ServerLaunchOptions(
                headless,
                formData.Name,
                formData.Description,
                formData.ShowInServerBrowser,
                Optional(formData.Password.Trim()).Filter(pw => pw.Length != 0),
                formData.NextMapPath,
                formData.GamePort,
                formData.PingPort,
                formData.A2SPort,
                formData.RconPort,
                formData.FFATimeLimit,
                formData.FFAScoreLimit,
                formData.TDMTimeLimit,
                formData.TDMTicketCount,
                formData.PlayerBotCount,
                formData.WarmupTime,
                formData.LocalIp,
                enabledServerModBlueprints.Select(bp => bp.ClassPath!),
                discordIntegration,
                formData.DesyncPatch,
                formData.UseBackendBanlist,
                formData.CensorMode
            );
        }

        private LaunchOptions BuildLaunchOptions(ServerConfiguration formData, bool headless, BlueprintDto[] enabledServerBlueprintDtos) {
            var serverLaunchOptions = BuildServerLaunchOptions(formData, headless, enabledServerBlueprintDtos);
            return new LaunchOptions(
                ModManager.EnabledModReleaseCoordinates,
                Settings.ServerBrowserBackend,
                (Settings.CLIArgs + " " + formData.AdditionalCLIArgs).Trim(),
                Settings.EnablePluginAutomaticUpdates,
                Settings.AllowUnstablePluginReleases,
                Some(formData.SavedDirSuffix),
                Some(serverLaunchOptions)
            ) {
                IniPreparations = formData.IniSettings == null ? [] : [
                    UnchainedLauncher.Core.INIModels.IniPreparation.FromModel(
                        FilePaths.Chiv2ConfigPath(formData.SavedDirSuffix), formData.IniSettings)
                ]
            };
        }

        private Chivalry2Server CreateServer(Process process,
                                             ServerConfiguration formData,
                                             bool headless,
                                             BlueprintDto[] enabledCoordinates) {
            var serverLaunchOptions = BuildServerLaunchOptions(formData, headless, enabledCoordinates);
            var a2s = new A2S(new IPEndPoint(IPAddress.Loopback, formData.A2SPort));
            var rcon = new RCON(new IPEndPoint(IPAddress.Loopback, formData.RconPort));
            return new Chivalry2Server(process, serverLaunchOptions, a2s, rcon);
        }

        private async Task AttachServerExitWatcher(
            Process process,
            ServerConfiguration formData,
            BlueprintDto[] enabledServerBlueprintDtos,
            bool headless,
            (ServerConfigurationVM configuration, ServerVM live) runningTuple) {
            var attached = await ProcessWatcher.OnExit(process, async (exitCode, acceptable) => {
                if (acceptable || !Settings.IsLauncherReusable()) {
                    await UiInvokeAsync(() => {
                        RunningServers.Remove(runningTuple);
                        runningTuple.live.DisposeServer();
                        if (!Settings.IsLauncherReusable()) {
                            Logger.Debug("Server exited. Launcher is not reusable. Exiting.");
                            Shutdown();
                        }
                    });
                    return;
                }

                // Keep the existing ServerVM around so UI can show downtime + restart timeline.
                await UiInvokeAsync(() => { runningTuple.live.IsUp = false; });

                if (exitCode == -67) {
                    Logger.Warn($"Server exited with -67 (patching failure). Attempting a single re-launch.");
                }
                else {
                    Logger.Error($"Server exited unexpectedly with code {exitCode}. Attempting automatic restart...");
                }

                if (!Settings.CanLaunch) return; // EGS can't restart automatically.

                // Small delay to avoid tight restart loops
                await Task.Delay(2000);


                var restartActors = await (await UiDispatcher.InvokeAsync(async () => {
                    await _availableModsAndMaps.RefreshCatalogAsync();
                    return _availableModsAndMaps.AvailableServerModBlueprints
                        .Where(actor => enabledServerBlueprintDtos.Any(selected => ServerBlueprintIdentity.Same(selected, actor)))
                        .Where(actor => !string.IsNullOrWhiteSpace(actor.ClassPath))
                        .DistinctBy(ServerBlueprintIdentity.Key, StringComparer.OrdinalIgnoreCase).ToArray();
                }));
                var relaunched = await LaunchServerWithOptions(formData, headless, restartActors);
                relaunched.IfSome(newProc => {
                    var newServer = CreateServer(newProc, formData, headless, restartActors);
                    UiDispatcher.Invoke(() => runningTuple.live.ReplaceServer(newServer, countAsRestart: true));
                    // Availability is per launch; a temporarily unavailable requested actor may return later.
                    _ = AttachServerExitWatcher(newProc, formData, enabledServerBlueprintDtos, headless, runningTuple);
                });
            });

            if (!attached) {
                Logger.Warn($"Failed to attach exit watcher to server process. No automatic restart will occur.");
            }
        }

        private async Task<Option<Process>> LaunchServerWithOptions(ServerConfiguration formData, bool headless, BlueprintDto[] enabledServerBlueprintDto) {
            var options = BuildLaunchOptions(formData, headless, enabledServerBlueprintDto);
            return await UiInvokeAsync(async () => {
                Settings.HasLaunched = true;
                var launchResult = await Launcher.Launch(options);
                return launchResult.Match(
                    Left: _ => {
                        Logger.Error("Failed to launch server. Check logs for details.");
                        DialogueSpawner.DisplayMessage("Failed to launch server. Check logs for details.");
                        return None;
                    },
                    Right: process => Some(process)
                );
            });
        }

        public void Dispose() {
            SelectedServer?.DisposeServer();
            foreach (var runningServer in RunningServers) {
                runningServer.live.DisposeServer();
            }

            GC.SuppressFinalize(this);
        }
    }
}