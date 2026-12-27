using PocketMC.Infrastructure.Configuration;
using PocketMC.Desktop.Features.Mods;
using PocketMC.Desktop.Localization;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Domain.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Core.Mvvm;

using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;

using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Infrastructure.Tunnel;
using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.OS;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Application.Services.Networking;
using PocketMC.Application.Services.Mods;
using PocketMC.Infrastructure.Mods;
using PocketMC.Infrastructure.Backups;
using PocketMC.Infrastructure.Java;

using PocketMC.Infrastructure.Instances.Updates;
using PocketMC.Desktop.Features.Intelligence;
using PocketMC.Infrastructure.Networking;
using PocketMC.Application.Interfaces.Backups;

namespace PocketMC.Desktop.Features.Settings
{
    public class ServerSettingsViewModel : ViewModelBase, IDisposable
    {
        private readonly InstanceManager _instanceManager;
        private readonly InstanceRegistry _registry;
        private readonly ServerConfigurationService _serverConfigurationService;
        private readonly ServerRuntimeSettingApplier _runtimeApplier;
        private readonly PortPreflightService _portPreflightService;
        private readonly IServerLifecycleService _lifecycleService;
        private readonly IDialogService _dialogService;
        private readonly IAppNavigationService _navigationService;
        private readonly Action<Guid, ServerState> _instanceStateChangedHandler;
        private readonly string _appRootPath;
        private readonly ApplicationState _applicationState;
        private readonly PocketMC.Application.Interfaces.Instances.IGeyserDetector _geyserDetector;
        private readonly PlayitApiClient _playitApiClient;

        public InstanceMetadata Metadata { get; }
        public ServerSettingsProfile Profile { get; }
        public string ServerDir { get; private set; }

        // Sub-ViewModels
        public SettingsGeneralVM General { get; }
        public SettingsWorldVM World { get; }
        public SettingsPerformanceVM Performance { get; }
        public SettingsBedrockVM Bedrock { get; }
        public SettingsBackupsVM Backups { get; }
        public SettingsAddonsVM Addons { get; }
        public SettingsVersionUpdatesVM VersionUpdates { get; }
        public SettingsAdvancedVM Advanced { get; }
        public SettingsSummariesVM Summaries { get; }
        public ServerCloudBackupViewModel CloudBackups { get; }

        public int InitialTabIndex { get; set; } = 0;

        private bool _isAiSummarizationAvailable;
        public bool IsAiSummarizationAvailable { get => _isAiSummarizationAvailable; set => SetProperty(ref _isAiSummarizationAvailable, value); }

        private bool _isLoading = true;
        public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }

        private bool _isRunning;
        public bool IsRunning { get => _isRunning; set => SetProperty(ref _isRunning, value); }

        private bool _isTransientState;
        public bool IsTransientState { get => _isTransientState; set => SetProperty(ref _isTransientState, value); }

        private bool _hasUnsavedChanges;
        public bool HasUnsavedChanges { get => _hasUnsavedChanges; set => SetProperty(ref _hasUnsavedChanges, value); }

        private bool _isRestartRequired;
        public bool IsRestartRequired { get => _isRestartRequired; set => SetProperty(ref _isRestartRequired, value); }

        private bool _isVersionUpdatesTabActive;
        public bool IsVersionUpdatesTabActive { get => _isVersionUpdatesTabActive; set => SetProperty(ref _isVersionUpdatesTabActive, value); }

        private string _playitAddress = "Resolving tunnel...";
        public string PlayitAddress { get => _playitAddress; set => SetProperty(ref _playitAddress, value); }

        private string _playitBedrockAddress = "Resolving Bedrock tunnel...";
        public string PlayitBedrockAddress { get => _playitBedrockAddress; set => SetProperty(ref _playitBedrockAddress, value); }

        public bool HasGeyser => _geyserDetector.IsGeyserInstalled(ServerDir);
        public bool IsJavaSettings => Profile.IsJava;
        public bool IsBedrockSettings => Profile.SupportsBedrockRules;
        public bool IsBedrockDedicatedSettings => Profile.IsBedrockDedicated;
        public string BedrockOnlinePlayLabel => Metadata.BedrockNetherNetEnabled
            ? L.T("Reconfigure Bedrock Online Play (Beta)")
            : L.T("Enable Bedrock Online Play (Beta)");
        private bool _bedrockSetupInFlight;
        public bool SupportsJavaRuntimeSettings => Profile.SupportsJavaRuntimeSettings;
        public bool SupportsJavaWorldGenerator => Profile.SupportsJavaWorldGenerator;
        public bool SupportsGeyserSettings => Profile.SupportsGeyserSettings;
        public bool SupportsNether => Profile.SupportsNether;
        public string DisplayNameLabel => Profile.DisplayNameLabel;
        public string DefaultServerPortText => Profile.DefaultServerPort;
        public string WorldNavLabel => Profile.IsJava ? L.T("World & Data Packs") : L.T("World & Files");

        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand ResolvePlayitCommand { get; }
        public ICommand EnableBedrockOnlinePlayCommand { get; }

        public ServerSettingsViewModel(
            InstanceMetadata metadata,
            InstanceManager instanceManager,
            InstanceRegistry registry,
            ServerConfigurationService serverConfigurationService,
            PortPreflightService portPreflightService,
            IServerLifecycleService lifecycleService,
            WorldManager worldManager,
            BackupService backupService,
            PlayitAgentService playitAgentService,
            PlayitApiClient playitApiClient,
            ModpackService modpackService,
            IDialogService dialogService,
            IAppNavigationService navigationService,
            IAppDispatcher dispatcher,
            IServiceProvider serviceProvider,
            PocketMC.Application.Interfaces.Instances.IGeyserDetector geyserDetector)
        {
            Metadata = metadata;
            _instanceManager = instanceManager;
            _registry = registry;
            _serverConfigurationService = serverConfigurationService;
            _runtimeApplier = (ServerRuntimeSettingApplier)serviceProvider.GetService(typeof(ServerRuntimeSettingApplier))!;
            _portPreflightService = portPreflightService;
            _lifecycleService = lifecycleService;
            _dialogService = dialogService;
            _navigationService = navigationService;
            _applicationState = (ApplicationState)serviceProvider.GetService(typeof(ApplicationState))!;
            _appRootPath = _applicationState.GetRequiredAppRootPath();
            _geyserDetector = geyserDetector;
            ServerDir = _registry.GetPath(metadata.Id) ?? throw new InvalidOperationException();
            Profile = ServerSettingsProfile.FromMetadata(metadata, _geyserDetector.IsGeyserInstalled(ServerDir));

            _instanceStateChangedHandler = (id, state) => { if (id == Metadata.Id) dispatcher.Invoke(UpdateRunningState); };
            _lifecycleService.OnInstanceStateChanged += _instanceStateChangedHandler;

            var updateService = (UpdateService)serviceProvider.GetService(typeof(UpdateService))!;
            var imageProcessingService = (PocketMC.Desktop.Infrastructure.IImageProcessingService)serviceProvider.GetService(typeof(PocketMC.Desktop.Infrastructure.IImageProcessingService))!;
            General = new SettingsGeneralVM(ServerDir, updateService, dialogService, navigationService, MarkChanged, imageProcessingService)
            {
                InstanceName = metadata.Name,
                InstanceDescription = metadata.Description
            };
            World = new SettingsWorldVM(ServerDir, worldManager, serverConfigurationService, metadata, dialogService, dispatcher, navigationService, serviceProvider, metadata.MinecraftVersion, Profile, () => IsRunning, MarkChanged, SyncAdvancedProperty, () => { if (Addons != null) _ = Addons.LoadAddonsAsync(); });
            Performance = new SettingsPerformanceVM(dialogService, MarkChanged);
            Bedrock = new SettingsBedrockVM(Profile, MarkChanged);
            Backups = new SettingsBackupsVM(metadata, ServerDir, backupService, dialogService, dispatcher, () => IsRunning, MarkChanged);
            Addons = new SettingsAddonsVM(metadata, ServerDir, modpackService, dialogService, navigationService, serviceProvider, () => IsRunning, MarkChanged);
            VersionUpdates = new SettingsVersionUpdatesVM(
                metadata,
                ServerDir,
                serviceProvider.GetRequiredService<InstanceUpdateService>(),
                serviceProvider.GetRequiredService<InstanceVersionTargetService>(),
                dialogService,
                () => IsRunning,
                serviceProvider.GetRequiredService<PocketMC.Infrastructure.Java.JavaProvisioningService>(),
                _applicationState,
                (SettingsManager)serviceProvider.GetService(typeof(SettingsManager))!,
                async (bool isMinecraftUpdate) => 
                {
                    if (isMinecraftUpdate)
                    {
                        await Addons.UpdateAllAddonsAsync(null, true);
                        await World.UpdateAllDataPacksAsync(suppressEmptyMessage: true);
                    }
                    ReloadCurrentInstance(serviceProvider);
                });
            Advanced = new SettingsAdvancedVM(ServerDir, serverConfigurationService, MarkChanged);

            var summaryStorage = (SummaryStorageService)serviceProvider.GetService(typeof(SummaryStorageService))!;
            Summaries = new SettingsSummariesVM(ServerDir, summaryStorage, dialogService);

            var cloudProviders = serviceProvider.GetService(typeof(IEnumerable<ICloudBackupProvider>)) as IEnumerable<ICloudBackupProvider>;
            var settingsManager = (SettingsManager)serviceProvider.GetService(typeof(SettingsManager))!;
            CloudBackups = new ServerCloudBackupViewModel(
                settingsManager,
                cloudProviders ?? Array.Empty<ICloudBackupProvider>(),
                dialogService,
                metadata,
                backupService,
                () => ServerDir,
                () => IsRunning);

            _playitApiClient = playitApiClient;
            SaveCommand = new RelayCommand(_ => SaveConfigurations(), _ => !IsTransientState);
            CancelCommand = new RelayCommand(async _ => await CancelAsync());
            ResolvePlayitCommand = new RelayCommand(_ => _ = ResolveTunnelAddressAsync(playitApiClient));
            EnableBedrockOnlinePlayCommand = new RelayCommand(async _ => await EnableBedrockOnlinePlayAsync());
        }

        private bool CanConfigureStoppedBedrock() =>
            Profile.IsBedrockDedicated && !_lifecycleService.IsRunning(Metadata.Id) &&
            !_lifecycleService.IsWaitingToRestart(Metadata.Id) &&
            (_lifecycleService.GetProcess(Metadata.Id)?.State ?? ServerState.Stopped) == ServerState.Stopped;

        private async Task EnableBedrockOnlinePlayAsync()
        {
            if (_bedrockSetupInFlight) return;
            _bedrockSetupInFlight = true;
            try
            {
                if (!CanConfigureStoppedBedrock() || HasUnsavedChanges)
                {
                    _dialogService.ShowMessage(L.T("Bedrock online play"), L.T("Stop the server and save any settings before enabling Bedrock online play."));
                    return;
                }
                if (!Metadata.AutoCreatePlayitTunnel || !string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress))
                {
                    _dialogService.ShowMessage(L.T("Bedrock online play"), L.T("Enable automatic Playit tunnel generation and save your settings first."));
                    return;
                }
                if (!int.TryParse(General.ServerPort, out int port) || port is < 1024 or > 65535)
                {
                    _dialogService.ShowMessage(L.T("Bedrock online play"), L.T("Choose a valid server port first."));
                    return;
                }

                var confirmed = await _dialogService.ShowDialogAsync(
                    L.T("Bedrock online play"),
                    L.T("Enable experimental NetherNet online play for this server? PocketMC will back up server.properties and set both TCP and UDP to the saved server port. When you start this server, it may create a free public Playit tunnel. Your authentication, worlds, and existing tunnels will not be changed."),
                    DialogType.Question, primaryButtonText: L.T("Enable (Beta)"), secondaryButtonText: L.T("Cancel"));
                if (confirmed != DialogResult.Yes && confirmed != DialogResult.Ok) return;
                if (!CanConfigureStoppedBedrock() || HasUnsavedChanges || !Metadata.AutoCreatePlayitTunnel)
                    return;

                string? registeredPath = _registry.GetPath(Metadata.Id);
                if (string.IsNullOrWhiteSpace(registeredPath) || !string.Equals(Path.GetFullPath(registeredPath), Path.GetFullPath(ServerDir), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Server location changed. Reopen Settings and try again.");

                string backup = BedrockTunnelCompatibility.PrepareNetherNetConfiguration(ServerDir, port);
                bool wasEnabled = Metadata.BedrockNetherNetEnabled;
                try
                {
                    Metadata.BedrockNetherNetEnabled = true;
                    _instanceManager.SaveMetadata(Metadata, ServerDir);
                }
                catch
                {
                    Metadata.BedrockNetherNetEnabled = wasEnabled;
                    File.Copy(backup, Path.Combine(ServerDir, "server.properties"), overwrite: true);
                    throw;
                }

                _applicationState.ClearTunnelAddress(Metadata.Id);
                OnPropertyChanged(nameof(BedrockOnlinePlayLabel));
                LoadAll(_playitApiClient);
                _dialogService.ShowMessage(L.T("Bedrock online play"), L.T("NetherNet is configured. Start the server to create its free Playit tunnel. A backup of server.properties was saved beside the original file."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _dialogService.ShowMessage(L.T("Bedrock online play"), L.T(ex is InvalidOperationException ? ex.Message : "Unable to save the NetherNet configuration. Your server was not started."), DialogType.Information);
            }
            finally { _bedrockSetupInFlight = false; }
        }

        private void ReloadCurrentInstance(IServiceProvider serviceProvider)
        {
            _registry.Refresh();
            var updatedMetadata = _registry.GetById(Metadata.Id);
            if (updatedMetadata == null) return;

            var settingsViewModel = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<ServerSettingsViewModel>(serviceProvider, updatedMetadata);
            settingsViewModel.InitialTabIndex = CurrentTabIndex;

            var settingsPage = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<ServerSettingsPage>(serviceProvider, settingsViewModel);
            _navigationService.NavigateToDetailPage(settingsPage, $"Settings: {updatedMetadata.Name}", DetailRouteKind.ServerSettings, DetailBackNavigation.Dashboard, true);
        }

        public void LoadAll(PlayitApiClient? playitApiClient = null)
        {
            var client = playitApiClient ?? _playitApiClient;
            IsLoading = true;
            UpdateRunningState();

            var cfg = _serverConfigurationService.Load(Metadata, ServerDir);

            // General
            General.Motd = cfg.Motd;
            General.ServerPort = cfg.ServerPort;
            General.ServerIp = cfg.ServerIp;
            General.GeyserBedrockPort = Metadata.GeyserBedrockPort?.ToString() ?? "19132";
            General.AutoStartWithApp = Metadata.AutoStartWithApp;
            General.AutoCreatePlayitTunnel = Metadata.AutoCreatePlayitTunnel;
            General.CustomTunnelAddress = Metadata.CustomTunnelAddress ?? string.Empty;
            Addons.AutoUpdateAddons = Metadata.AutoUpdateAddons;
            World.AutoUpdateDataPacks = Metadata.AutoUpdateDataPacks;
            World.AutoUpdateResourcePack = Metadata.AutoUpdateResourcePack;
            General.LoadIcon();
            Bedrock.ServerPortV6 = cfg.ServerPortV6;
            Bedrock.AllowCheats = cfg.AllowCheats;
            Bedrock.TexturepackRequired = cfg.TexturepackRequired;
            Bedrock.ForceGamemode = cfg.ForceGamemode;
            Bedrock.DefaultPlayerPermissionLevel = cfg.DefaultPlayerPermissionLevel;
            Bedrock.TickDistance = cfg.TickDistance;

            // World
            World.Seed = cfg.Seed;
            World.LevelType = cfg.LevelType;
            World.Gamemode = cfg.Gamemode;
            World.Difficulty = cfg.Difficulty;
            World.Pvp = cfg.Pvp;
            World.WhiteList = cfg.WhiteList;
            World.OnlineMode = cfg.OnlineMode;
            World.AllowFlight = cfg.AllowFlight;
            World.AllowNether = cfg.AllowNether;
            World.AllowCommandBlock = cfg.AllowCommandBlock;
            World.MaxPlayers = cfg.MaxPlayers;
            World.SpawnProtection = cfg.SpawnProtection;
            World.LoadWorldState();

            // View/Simulation distance
            World.ViewDistance = int.TryParse(cfg.ViewDistance, out var vd) ? vd : 10;
            World.SimulationDistance = int.TryParse(cfg.SimulationDistance, out var sd) ? sd : 10;
            Bedrock.ViewDistance = int.TryParse(cfg.ViewDistance, out var bvd) ? bvd : 32;

            // Performance
            Performance.MinRam = cfg.MinRamMb;
            Performance.MaxRam = cfg.MaxRamMb;
            Performance.JavaPath = cfg.CustomJavaPath;
            Performance.AdvancedJvmArgs = cfg.AdvancedJvmArgs;

            // Advanced
            Advanced.EnableAutoRestart = cfg.EnableAutoRestart;
            Advanced.MaxAutoRestarts = cfg.MaxAutoRestarts.ToString();
            Advanced.AutoRestartDelay = cfg.AutoRestartDelaySeconds.ToString();
            Advanced.EnableScheduledReboot = cfg.EnableScheduledReboot;
            Advanced.ScheduledRebootMode = string.IsNullOrWhiteSpace(cfg.ScheduledRebootMode) ? "Daily" : cfg.ScheduledRebootMode;
            Advanced.ScheduledRebootTime = string.IsNullOrWhiteSpace(cfg.ScheduledRebootTime) ? "04:00" : cfg.ScheduledRebootTime;
            Advanced.ScheduledRebootIntervalHours = (cfg.ScheduledRebootIntervalHours > 0 ? cfg.ScheduledRebootIntervalHours : 24).ToString();
            Advanced.ScheduledRebootWarning = cfg.ScheduledRebootWarning;
            Advanced.ScheduledRebootWarningSeconds = (cfg.ScheduledRebootWarningSeconds > 0 ? cfg.ScheduledRebootWarningSeconds : 60).ToString();
            Advanced.LoadRawProperties();
            Advanced.AdvancedProperties.Clear();
            foreach (var kvp in cfg.AllProperties) Advanced.AdvancedProperties.Add(Advanced.CreatePropertyItem(kvp.Key, kvp.Value));

            Addons.LoadAddons();
            Backups.EnableAutomatedBackupRetention = Metadata.EnableAutomatedBackupRetention;
            Backups.ExcludeManualBackupsFromKeepLimit = Metadata.ExcludeManualBackupsFromKeepLimit;
            Backups.BackupIntervalHours = Metadata.BackupIntervalHours;
            Backups.MaxBackupsToKeep = Metadata.MaxBackupsToKeep;
            Backups.CustomBackupDirectory = Metadata.CustomBackupDirectory;
            Backups.LoadBackups();

            // AI Summaries
            bool hasApiKey = _applicationState.Settings.IsAiConfigured();
            IsAiSummarizationAvailable = hasApiKey;
            Summaries.Load(hasApiKey);

            if (client != null)
            {
                _ = ResolveTunnelAddressAsync(client);
            }

            IsLoading = false;
            string? initialJavaPath = cfg.CustomJavaPath;
            if (string.IsNullOrWhiteSpace(initialJavaPath))
            {
                int requiredVersion = JavaRuntimeResolver.GetRequiredJavaVersion(Metadata);
                initialJavaPath = JavaRuntimeResolver.GetExpectedBundledJavaPath(_appRootPath, requiredVersion);
            }
            Performance.JavaPath = initialJavaPath;
            HasUnsavedChanges = false;
        }

        private void UpdateRunningState()
        {
            bool running = _lifecycleService.IsRunning(Metadata.Id);
            bool waiting = _lifecycleService.IsWaitingToRestart(Metadata.Id);

            IsRunning = running;
            IsTransientState = waiting;

            if (!running && !waiting)
            {
                IsRestartRequired = false;
            }

            Addons?.RefreshRunningState();
            World?.RefreshRunningState();
        }

        private void MarkChanged() { if (!IsLoading) HasUnsavedChanges = true; }

        private async Task ResolveTunnelAddressAsync(PlayitApiClient client)
        {
            if (!Metadata.AutoCreatePlayitTunnel && !string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress))
            {
                PlayitAddress = Metadata.CustomTunnelAddress.Trim();
                if (!HasGeyser)
                {
                    return;
                }
            }

            if (!int.TryParse(General.ServerPort, out int port))
            {
                PlayitAddress = L.T("⚠ Invalid port number.");
                if (HasGeyser) PlayitBedrockAddress = L.T("⚠ Invalid port number.");
                return;
            }
            if (Metadata.AutoCreatePlayitTunnel || string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress))
            {
                PlayitAddress = L.T("⏳ Resolving tunnel...");
            }
            if (HasGeyser) PlayitBedrockAddress = L.T("⏳ Resolving Bedrock tunnel...");
            try
            {
                IReadOnlyList<PortCheckRequest> requests = BuildPortRequestsForSettings(port);
                PortCheckRequest primaryRequest = requests.FirstOrDefault(IsPrimaryTunnelRequest)
                    ?? new PortCheckRequest(
                        port,
                        GetDefaultProtocol(Metadata),
                        instanceId: Metadata.Id,
                        instanceName: Metadata.Name,
                        instancePath: ServerDir,
                        engine: Profile.IsBedrockDedicated ? PortEngine.BedrockDedicated : PortEngine.Unknown,
                        useBedrockNetherNet: Profile.IsBedrockDedicated && Metadata.BedrockNetherNetEnabled);
                PortCheckRequest? geyserRequest = requests.FirstOrDefault(IsGeyserBedrockRequest);

                // A legacy UDP address is not a valid NetherNet readiness signal.
                if ((Metadata.AutoCreatePlayitTunnel || string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress)) &&
                    Metadata.ServerType?.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase) == true &&
                    BedrockTunnelCompatibility.GetTunnelWarning(primaryRequest) is string transportWarning)
                {
                    PlayitAddress = transportWarning;
                    return;
                }
                var result = await client.GetTunnelsAsync();
                if (!result.Success)
                {
                    string failureText = BuildPlayitFailureText(result);
                    if (Metadata.AutoCreatePlayitTunnel || string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress))
                    {
                        PlayitAddress = failureText;
                    }
                    if (HasGeyser) PlayitBedrockAddress = failureText;
                    return;
                }
                if (Metadata.AutoCreatePlayitTunnel || string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress))
                {
                    var match = PlayitApiClient.FindTunnelForRequest(result.Tunnels, primaryRequest, client.GetAgentId());
                    PlayitAddress = match != null
                        ? match.PublicAddress
                        : Metadata.AutoCreatePlayitTunnel
                            ? L.F("No {0} tunnel found for port {1}. Please create one.", FormatProtocol(primaryRequest.Protocol), primaryRequest.Port)
                            : L.F("No matching {0} tunnel found (auto-create disabled).", FormatProtocol(primaryRequest.Protocol));
                }

                if (HasGeyser)
                {
                    int geyserPort = Metadata.GeyserBedrockPort ?? 19132;
                    geyserRequest ??= new PortCheckRequest(
                        geyserPort,
                        PortProtocol.Udp,
                        PortIpMode.IPv4,
                        instanceId: Metadata.Id,
                        instanceName: Metadata.Name,
                        instancePath: ServerDir,
                        bindingRole: PortBindingRole.GeyserBedrock,
                        engine: PortEngine.Geyser,
                        displayName: "Geyser Bedrock");

                    var bedrockMatch = PlayitApiClient.FindTunnelForRequest(result.Tunnels, geyserRequest);
                    PlayitBedrockAddress = bedrockMatch != null
                        ? bedrockMatch.PublicAddress
                        : L.F("No Bedrock UDP tunnel found for port {0}. Please create one.", geyserRequest.Port);
                }
            }
            catch
            {
                PlayitAddress = L.T("⚠ Connection failed. Check your internet.");
                if (HasGeyser) PlayitBedrockAddress = L.T("⚠ Connection failed. Check your internet.");
            }
        }

        private IReadOnlyList<PortCheckRequest> BuildPortRequestsForSettings(int currentPrimaryPort)
        {
            try
            {
                var requests = _portPreflightService.BuildRequests(Metadata, ServerDir).ToArray();
                PortCheckRequest? primary = requests.FirstOrDefault(IsPrimaryTunnelRequest);
                if (primary == null || primary.Port == currentPrimaryPort)
                {
                    return requests;
                }

                return requests
                    .Select(request => ReferenceEquals(request, primary)
                        ? new PortCheckRequest(
                            currentPrimaryPort,
                            request.Protocol,
                            request.IpMode,
                            request.BindAddress,
                            request.InstanceId,
                            request.InstanceName,
                            request.InstancePath,
                            request.CheckTunnelAvailability,
                            request.CheckPublicReachability,
                            request.BindingRole,
                            request.Engine,
                            request.DisplayName,
                            request.UseBedrockNetherNet)
                        : request)
                    .ToArray();
            }
            catch
            {
                return Array.Empty<PortCheckRequest>();
            }
        }

        private static bool IsPrimaryTunnelRequest(PortCheckRequest request)
        {
            return request.BindingRole != PortBindingRole.GeyserBedrock &&
                   request.IpMode != PortIpMode.IPv6;
        }

        private static bool IsGeyserBedrockRequest(PortCheckRequest request)
        {
            return request.BindingRole == PortBindingRole.GeyserBedrock ||
                   request.Engine == PortEngine.Geyser;
        }

        private static PortProtocol GetDefaultProtocol(InstanceMetadata metadata)
        {
            return metadata.ServerType?.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase) == true ||
                   metadata.ServerType?.StartsWith("Pocketmine", StringComparison.OrdinalIgnoreCase) == true
                ? PortProtocol.Udp
                : PortProtocol.Tcp;
        }

        private static string BuildPlayitFailureText(TunnelListResult result)
        {
            if (result.RequiresClaim)
            {
                return "⚠ Connect Playit first.";
            }

            if (result.IsTokenInvalid)
            {
                return "⚠ Reconnect Playit.";
            }

            return "⚠ Failed to reach Playit API.";
        }

        private static string FormatProtocol(PortProtocol protocol)
        {
            return protocol switch
            {
                PortProtocol.Udp => "UDP",
                PortProtocol.TcpAndUdp => "TCP/UDP",
                _ => "TCP"
            };
        }

        public void UpdateServerDir(string newDir)
        {
            if (ServerDir == newDir) return;

            ServerDir = newDir;

            General.UpdateServerDir(newDir);
            World.UpdateServerDir(newDir);
            Backups.UpdateServerDir(newDir);
            Addons.UpdateServerDir(newDir);
            VersionUpdates.UpdateServerDir(newDir);
            Advanced.UpdateServerDir(newDir);
            Summaries.UpdateServerDir(newDir);
        }

        public int CurrentTabIndex { get; set; }

        public void SetActiveSettingsTab(int selectedIndex)
        {
            CurrentTabIndex = selectedIndex;
            IsVersionUpdatesTabActive = selectedIndex == 1;
        }

        private void SaveConfigurations()
        {
            bool nameChanged = !string.Equals(Metadata.Name, General.InstanceName, StringComparison.Ordinal);

            if (nameChanged && IsRunning)
            {
                _dialogService.ShowMessage(L.T("Cannot Rename"), L.T("Cannot rename a running server. Please stop the server first."), DialogType.Warning);
                return;
            }

            string currentServerDir = ServerDir;

            if (nameChanged)
            {
                try
                {
                    currentServerDir = _instanceManager.RenameInstance(Metadata.Id, General.InstanceName, General.InstanceDescription);
                    UpdateServerDir(currentServerDir);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage("Rename Failed", ex.Message, DialogType.Error);
                    return;
                }
            }

            string? customJavaPathToSave = Performance.JavaPath;
            if (string.IsNullOrWhiteSpace(customJavaPathToSave))
            {
                int requiredVersion = PocketMC.Infrastructure.Java.JavaRuntimeResolver.GetRequiredJavaVersion(Metadata);
                customJavaPathToSave = PocketMC.Infrastructure.Java.JavaRuntimeResolver.GetExpectedBundledJavaPath(_appRootPath, requiredVersion);
            }

            var cfg = new ServerConfiguration
            {
                MinRamMb = (int)Performance.MinRam,
                MaxRamMb = (int)Performance.MaxRam,
                CustomJavaPath = customJavaPathToSave,
                AdvancedJvmArgs = Performance.AdvancedJvmArgs,
                EnableAutoRestart = Advanced.EnableAutoRestart,
                MaxAutoRestarts = int.TryParse(Advanced.MaxAutoRestarts, out int mr) ? mr : Metadata.MaxAutoRestarts,
                AutoRestartDelaySeconds = int.TryParse(Advanced.AutoRestartDelay, out int rd) ? rd : Metadata.AutoRestartDelaySeconds,
                EnableScheduledReboot = Advanced.EnableScheduledReboot,
                ScheduledRebootMode = Advanced.ScheduledRebootMode,
                ScheduledRebootTime = string.IsNullOrWhiteSpace(Advanced.ScheduledRebootTime) ? "04:00" : Advanced.ScheduledRebootTime.Trim(),
                ScheduledRebootIntervalHours = int.TryParse(Advanced.ScheduledRebootIntervalHours, out int srh) && srh > 0 ? srh : 24,
                ScheduledRebootWarning = Advanced.ScheduledRebootWarning,
                ScheduledRebootWarningSeconds = int.TryParse(Advanced.ScheduledRebootWarningSeconds, out int rws) && rws >= 0 ? rws : 60,
                EnableAutomatedBackupRetention = Backups.EnableAutomatedBackupRetention,
                ExcludeManualBackupsFromKeepLimit = Backups.ExcludeManualBackupsFromKeepLimit,
                BackupIntervalHours = Backups.BackupIntervalHours,
                MaxBackupsToKeep = Backups.MaxBackupsToKeep,
                Motd = General.Motd ?? "",
                Seed = World.Seed ?? "",
                SpawnProtection = World.SpawnProtection,
                MaxPlayers = World.MaxPlayers,
                ServerPort = General.ServerPort,
                ServerIp = General.ServerIp ?? "",
                LevelType = World.LevelType,
                OnlineMode = World.OnlineMode,
                Pvp = World.Pvp,
                WhiteList = World.WhiteList,
                Gamemode = World.Gamemode,
                Difficulty = World.Difficulty,
                AllowCommandBlock = World.AllowCommandBlock,
                AllowFlight = World.AllowFlight,
                AllowNether = World.AllowNether,
                ServerPortV6 = Bedrock.ServerPortV6,
                AllowCheats = Bedrock.AllowCheats,
                TexturepackRequired = Bedrock.TexturepackRequired,
                ForceGamemode = Bedrock.ForceGamemode,
                DefaultPlayerPermissionLevel = Bedrock.DefaultPlayerPermissionLevel,
                TickDistance = Bedrock.TickDistance,
                ViewDistance = Profile.IsJava
                    ? World.ViewDistance.ToString()
                    : (Profile.SupportsBedrockRules ? Bedrock.ViewDistance.ToString() : World.ViewDistance.ToString()),
                SimulationDistance = World.SimulationDistance.ToString()
            };

            foreach (var item in Advanced.AdvancedProperties)
            {
                if (!string.IsNullOrWhiteSpace(item.Key) && (!ServerConfigurationService.IsCoreProperty(item.Key) || item.IsDirty))
                    cfg.AdvancedProperties[item.Key] = item.Value;
            }

            if (!ServerConfigurationService.TryValidateConfiguration(cfg, out string? validationError))
            {
                _dialogService.ShowMessage(L.T("Invalid Settings"), validationError!, DialogType.Error);
                return;
            }

            Metadata.GeyserBedrockPort = int.TryParse(General.GeyserBedrockPort, out int gPort) && gPort is >= 1 and <= 65535
                ? gPort
                : 19132;
            Metadata.Name = General.InstanceName;
            Metadata.Description = General.InstanceDescription;
            Metadata.AutoStartWithApp = General.AutoStartWithApp;
            Metadata.AutoCreatePlayitTunnel = General.AutoCreatePlayitTunnel;
            Metadata.CustomTunnelAddress = !Metadata.AutoCreatePlayitTunnel && !string.IsNullOrWhiteSpace(General.CustomTunnelAddress)
                ? General.CustomTunnelAddress.Trim()
                : null;
            Metadata.AutoUpdateAddons = Addons.AutoUpdateAddons;
            Metadata.AutoUpdateDataPacks = World.AutoUpdateDataPacks;
            Metadata.AutoUpdateResourcePack = World.AutoUpdateResourcePack;
            Metadata.CustomBackupDirectory = Backups.CustomBackupDirectory;
            Metadata.EnableAutomatedBackupRetention = Backups.EnableAutomatedBackupRetention;
            Metadata.ExcludeManualBackupsFromKeepLimit = Backups.ExcludeManualBackupsFromKeepLimit;
            Metadata.BackupIntervalHours = Backups.BackupIntervalHours;
            Metadata.MaxBackupsToKeep = Backups.MaxBackupsToKeep;

            if (Advanced.IsRawServerPropertiesDirty)
            {
                // Persist metadata changes without overwriting raw properties, then commit raw properties
                // and reload structured GUI fields so both views remain synchronized.
                _serverConfigurationService.SaveMetadataOnly(Metadata, currentServerDir, cfg);
                _serverConfigurationService.SaveRawProperties(currentServerDir, Advanced.RawServerProperties);
                Advanced.ClearDirtyRaw();
                LoadAll(_playitApiClient);
            }
            else
            {
                _serverConfigurationService.Save(Metadata, currentServerDir, cfg);
                Advanced.LoadRawProperties();
            }
            if (!Metadata.AutoCreatePlayitTunnel && !string.IsNullOrWhiteSpace(Metadata.CustomTunnelAddress))
            {
                _applicationState.SetTunnelAddress(Metadata.Id, Metadata.CustomTunnelAddress);
            }
            else if (!Metadata.AutoCreatePlayitTunnel)
            {
                _applicationState.ClearTunnelAddress(Metadata.Id);
            }
            if (_playitApiClient != null)
            {
                _ = ResolveTunnelAddressAsync(_playitApiClient);
            }

            if (IsRunning)
            {
                IsRestartRequired = true;
            }
            else
            {
                IsRestartRequired = false;
            }

            HasUnsavedChanges = false;
            _dialogService.ShowMessage(L.T("Saved"), L.T("Configurations saved successfully."));
        }

        private async Task CancelAsync()
        {
            if (HasUnsavedChanges && await _dialogService.ShowDialogAsync("Discard Changes", "You have unsaved changes. Discard them?", DialogType.Warning, false) != DialogResult.Yes) return;
            if (!_navigationService.NavigateBack()) _navigationService.NavigateToDashboard();
        }

        public void Dispose() => _lifecycleService.OnInstanceStateChanged -= _instanceStateChangedHandler;
    
        private void SyncAdvancedProperty(string key, string value)
        {
            var item = Advanced.AdvancedProperties.FirstOrDefault(p => p.Key == key);
            if (item == null) Advanced.AdvancedProperties.Add(Advanced.CreatePropertyItem(key, value));
            else item.Value = value;
        }
    }
}
