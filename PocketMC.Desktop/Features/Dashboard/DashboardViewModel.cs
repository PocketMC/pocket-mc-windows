using PocketMC.Application.Services.Networking;
using PocketMC.Desktop.Core.Interfaces;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Desktop.Features.InstanceCreation;
using PocketMC.Infrastructure.Backups;
using PocketMC.Infrastructure.Tunnel;
using PocketMC.Desktop.Features.Tunnel;
using System.Threading.Tasks;
using PocketMC.Desktop.Localization;

namespace PocketMC.Desktop.Features.Dashboard
{
    public class DashboardViewModel : ViewModelBase
    {
        private readonly DashboardInstanceListViewModel _listVm;
        private readonly DashboardMetricsViewModel _metricsVm;
        private readonly DashboardActionsViewModel _actionsVm;
        private readonly InstanceTunnelOrchestrator _tunnelOrchestrator;

        private readonly InstanceRegistry _registry;
        private readonly IServerLifecycleService _lifecycleService;
        private readonly IResourceMonitorService _resourceMonitorService;
        private readonly IAppNavigationService _navigationService;
        private readonly IAppDispatcher _dispatcher;
        private readonly IServiceProvider _serviceProvider;
        private readonly ApplicationState _applicationState;
        private readonly PlayitApiClient _playitApiClient;

        private bool _isActive;

        public bool IsLoading => _listVm.IsLoading;
        public bool ShowAllInstances
        {
            get => _listVm.ShowAllInstances;
            set => _listVm.ShowAllInstances = value;
        }
        public System.Windows.Visibility ShowAllFilterVisibility => _listVm.ShowAllFilterVisibility;
        public string ShowAllLabel => _listVm.ShowAllLabel;
        public bool HasNoInstances => _listVm.HasNoInstances;
        public bool HasOnlyHiddenInstances => _listVm.HasOnlyHiddenInstances;
        public string AllHiddenDescriptionText => _listVm.AllHiddenDescriptionText;
        public ObservableCollection<InstanceCardViewModel> Instances => _listVm.Instances;
        public ICommand NewInstanceCommand { get; }
        public ICommand RefreshInstancesCommand { get; }
        public ICommand StartServerCommand { get; }
        public ICommand StopServerCommand { get; }
        public ICommand RestartServerCommand { get; }
        public ICommand DeleteInstanceCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand CopyCrashReportCommand { get; }
        public ICommand ExportInstanceCommand { get; }
        public ICommand ServerSettingsCommand { get; }
        public ICommand OpenConsoleCommand { get; }
        public ICommand OpenPlayersCommand { get; }
        public ICommand TogglePinCommand { get; }
        public ICommand ToggleHiddenCommand { get; }
        public ICommand ShowAllServersCommand { get; }
        public DashboardViewModel(
            DashboardInstanceListViewModel listVm,
            DashboardMetricsViewModel metricsVm,
            DashboardActionsViewModel actionsVm,
            InstanceTunnelOrchestrator tunnelOrchestrator,
            InstanceRegistry registry,
            IServerLifecycleService lifecycleService,
            IResourceMonitorService resourceMonitorService,
            IAppNavigationService navigationService,
            IAppDispatcher dispatcher,
            IServiceProvider serviceProvider,
            ApplicationState applicationState,
            PlayitApiClient playitApiClient)
        {
            _listVm = listVm;
            _listVm.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName is
                    nameof(DashboardInstanceListViewModel.IsLoading) or
                    nameof(DashboardInstanceListViewModel.ShowAllInstances) or
                    nameof(DashboardInstanceListViewModel.ShowAllFilterVisibility) or
                    nameof(DashboardInstanceListViewModel.ShowAllLabel) or
                    nameof(DashboardInstanceListViewModel.HasNoInstances) or
                    nameof(DashboardInstanceListViewModel.HasOnlyHiddenInstances) or
                    nameof(DashboardInstanceListViewModel.AllHiddenDescriptionText))
                {
                    OnPropertyChanged(e.PropertyName);
                }
            };
            _metricsVm = metricsVm;
            _actionsVm = actionsVm;
            _tunnelOrchestrator = tunnelOrchestrator;
            _registry = registry;
            _lifecycleService = lifecycleService;
            _resourceMonitorService = resourceMonitorService;
            _navigationService = navigationService;
            _dispatcher = dispatcher;
            _serviceProvider = serviceProvider;
            _applicationState = applicationState;
            _playitApiClient = playitApiClient;

            NewInstanceCommand = new RelayCommand(_ => NavigateToNewInstance());
            RefreshInstancesCommand = new RelayCommand(_ => _listVm.LoadInstances());
            StartServerCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.StartServer(vm, _metricsVm.ApplyLiveMetrics); });
            StopServerCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.StopServer(vm, _metricsVm.ApplyLiveMetrics); });
            RestartServerCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.RestartServer(vm, _metricsVm.ApplyLiveMetrics); });
            DeleteInstanceCommand = new AsyncRelayCommand(async p => { if (p is InstanceCardViewModel vm) await _actionsVm.DeleteInstanceAsync(vm); });
            OpenFolderCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.OpenFolder(vm); });
            CopyCrashReportCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.CopyCrashReport(vm); });
            ExportInstanceCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.OpenExportPage(vm); });
            ServerSettingsCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.OpenSettings(vm); });
            OpenConsoleCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.OpenConsole(vm); });
            OpenPlayersCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.OpenPlayers(vm); });
            TogglePinCommand = new RelayCommand(p => { if (p is InstanceCardViewModel vm) _actionsVm.TogglePin(vm); });
            ToggleHiddenCommand = new RelayCommand(p =>
            {
                if (p is InstanceCardViewModel vm)
                {
                    _actionsVm.ToggleHidden(vm);
                    _listVm.ApplyFilter();
                }
            });
            ShowAllServersCommand = new RelayCommand(_ => ShowAllInstances = true);
        }

        public void Activate()
        {
            if (_isActive)
            {
                _listVm.LoadInstances();
                ResolveTunnelsForRunningInstances();
                _ = Task.Run(ResolveAllTunnelsInBackgroundAsync);
                return;
            }

            _registry.InstancesChanged += OnInstancesChanged;
            _lifecycleService.OnInstanceStateChanged += OnInstanceStateChanged;
            _lifecycleService.OnRestartCountdownTick += OnRestartCountdownTick;
            _resourceMonitorService.InstanceMetricsUpdated += OnInstanceMetricsUpdated;
            _resourceMonitorService.GlobalMetricsUpdated += OnGlobalMetricsUpdated;

            _isActive = true;
            _listVm.LoadInstances();
            UpdateAllLiveMetrics();
            ResolveTunnelsForRunningInstances();
            _ = Task.Run(ResolveAllTunnelsInBackgroundAsync);
        }

        public void Deactivate()
        {
            if (!_isActive) return;
            _registry.InstancesChanged -= OnInstancesChanged;
            _lifecycleService.OnInstanceStateChanged -= OnInstanceStateChanged;
            _lifecycleService.OnRestartCountdownTick -= OnRestartCountdownTick;
            _resourceMonitorService.InstanceMetricsUpdated -= OnInstanceMetricsUpdated;
            _resourceMonitorService.GlobalMetricsUpdated -= OnGlobalMetricsUpdated;
            _isActive = false;
        }

        private void OnInstancesChanged(object? sender, EventArgs e) => _dispatcher.InvokeAsync(_listVm.LoadInstances);

        private void OnInstanceStateChanged(Guid instanceId, ServerState state)
        {
            _dispatcher.InvokeAsync(() =>
            {
                var vm = _listVm.GetById(instanceId);
                if (vm == null) return;
                vm.UpdateState(state);
                _metricsVm.ApplyLiveMetrics(vm);
                if (state is ServerState.Starting or ServerState.Online)
                {
                    _ = _tunnelOrchestrator.EnsureTunnelFlowAsync(vm);
                }
            });
        }

        private void ResolveTunnelsForRunningInstances()
        {
            foreach (var vm in _listVm.AllInstances.Where(instance => instance.IsRunning))
            {
                _ = _tunnelOrchestrator.EnsureTunnelFlowAsync(vm);
            }
        }

        private void OnInstanceMetricsUpdated(object? sender, InstanceMetricsUpdatedEventArgs e)
        {
            _dispatcher.InvokeAsync(() =>
            {
                var vm = _listVm.GetById(e.InstanceId);
                if (vm != null)
                {
                    _metricsVm.ApplyLiveMetrics(vm);
                }
            });
        }

        private void OnGlobalMetricsUpdated(object? sender, EventArgs e)
        {
            // Update global metrics if there are any bound properties. 
            // For now, we update all instances to be safe, but we could be more granular.
            _dispatcher.InvokeAsync(UpdateAllLiveMetrics);
        }

        private void OnRestartCountdownTick(Guid instanceId, int secondsRemaining)
        {
            _dispatcher.InvokeAsync(() =>
            {
                var vm = _listVm.GetById(instanceId);
                if (vm == null) return;
                vm.UpdateCountdown(secondsRemaining);
                _metricsVm.ApplyLiveMetrics(vm);
            });
        }

        private void NavigateToNewInstance()
        {
            var page = ActivatorUtilities.CreateInstance<NewInstancePage>(_serviceProvider);
            _navigationService.NavigateToDetailPage(page, L.T("New Instance"), DetailRouteKind.NewInstance, DetailBackNavigation.Dashboard, true);
        }

        private void UpdateAllLiveMetrics()
        {
            foreach (var vm in _listVm.AllInstances) _metricsVm.ApplyLiveMetrics(vm);
        }

        private async Task ResolveAllTunnelsInBackgroundAsync()
        {
            try
            {
                var result = await _playitApiClient.GetTunnelsAsync();
                if (!result.Success) return;

                foreach (var vm in _listVm.AllInstances)
                {
                    bool isBedrock = vm.IsBedrockServer;
                    int mainPort = vm.Metadata.ServerPort ?? (isBedrock ? 19132 : 25565);

                    // 1. Match Main Port (honoring per-instance custom public address)
                    if (!vm.Metadata.AutoCreatePlayitTunnel && !string.IsNullOrWhiteSpace(vm.Metadata.CustomTunnelAddress))
                    {
                        string customAddress = vm.Metadata.CustomTunnelAddress.Trim();
                        _applicationState.SetTunnelAddress(vm.Id, customAddress);
                        _ = _dispatcher.InvokeAsync(() =>
                        {
                            vm.TunnelAddress = customAddress;
                            vm.NumericTunnelAddress = null;
                        });
                    }
                    else
                    {
                        if (vm.Metadata.ServerType?.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase) == true &&
                            BedrockTunnelCompatibility.GetTunnelWarning(new PortCheckRequest(mainPort, PortProtocol.Udp,
                                instancePath: _registry.GetPath(vm.Id), engine: PortEngine.BedrockDedicated,
                                useBedrockNetherNet: vm.Metadata.BedrockNetherNetEnabled)) is string transportWarning)
                        {
                            _applicationState.ClearTunnelAddress(vm.Id);
                            _ = _dispatcher.InvokeAsync(() =>
                            {
                                vm.TunnelAddress = null;
                                vm.NumericTunnelAddress = null;
                                vm.SetPortIssue(L.T("Bedrock transport"), transportWarning);
                            });
                            continue;
                        }
                        var mainTunnel = vm.Metadata.BedrockNetherNetEnabled &&
                            vm.Metadata.ServerType?.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase) == true
                            ? PlayitApiClient.FindTunnelForRequest(result.Tunnels,
                                new PortCheckRequest(mainPort, PortProtocol.TcpAndUdp, instanceId: vm.Id, engine: PortEngine.BedrockDedicated,
                                    useBedrockNetherNet: true), _playitApiClient.GetAgentId())
                            : result.Tunnels.FirstOrDefault(t =>
                                t.Port == mainPort && t.TunnelType == (isBedrock ? "minecraft-bedrock" : "minecraft-java"));
                        if (vm.Metadata.BedrockNetherNetEnabled && mainTunnel == null)
                        {
                            _applicationState.ClearTunnelAddress(vm.Id);
                            _ = _dispatcher.InvokeAsync(() => { vm.TunnelAddress = null; vm.NumericTunnelAddress = null; });
                        }

                        if (mainTunnel != null && !string.IsNullOrEmpty(mainTunnel.PublicAddress))
                        {
                            _applicationState.SetTunnelAddress(vm.Id, mainTunnel.PublicAddress);
                            if (mainTunnel.NumericAddress != null || vm.Metadata.BedrockNetherNetEnabled)
                            {
                                _applicationState.SetNumericTunnelAddress(vm.Id, mainTunnel.NumericAddress);
                            }
                            _ = _dispatcher.InvokeAsync(() =>
                            {
                                vm.TunnelAddress = mainTunnel.PublicAddress;
                                vm.NumericTunnelAddress = mainTunnel.NumericAddress;
                            });
                        }
                    }

                    // 2. Match Geyser/Bedrock Port (for Java servers)
                    if (!isBedrock && vm.HasGeyser)
                    {
                        int geyserPort = vm.Metadata.GeyserBedrockPort ?? 19132;
                        var geyserTunnel = result.Tunnels.FirstOrDefault(t =>
                            t.Port == geyserPort &&
                            t.TunnelType == "minecraft-bedrock");

                        if (geyserTunnel != null && !string.IsNullOrEmpty(geyserTunnel.PublicAddress))
                        {
                            _applicationState.SetBedrockTunnelAddress(vm.Id, geyserTunnel.PublicAddress);
                            if (geyserTunnel.NumericAddress != null)
                            {
                                _applicationState.SetBedrockNumericTunnelAddress(vm.Id, geyserTunnel.NumericAddress);
                            }
                            _ = _dispatcher.InvokeAsync(() =>
                            {
                                vm.BedrockTunnelAddress = geyserTunnel.PublicAddress;
                                vm.BedrockNumericTunnelAddress = geyserTunnel.NumericAddress;
                            });
                        }
                    }

                    // 3. Match Simple Voice Chat Port
                    if (vm.Metadata.SimpleVoiceChatDetected && vm.Metadata.SimpleVoiceChatPort.HasValue)
                    {
                        int voicePort = vm.Metadata.SimpleVoiceChatPort.Value;
                        var voiceTunnel = result.Tunnels.FirstOrDefault(t =>
                            t.Port == voicePort &&
                            t.TunnelType == "mc-simple-voice-chat");

                        if (voiceTunnel != null && !string.IsNullOrEmpty(voiceTunnel.PublicAddress))
                        {
                            _applicationState.SetVoiceChatTunnelAddress(vm.Id, voiceTunnel.PublicAddress);
                            if (voiceTunnel.NumericAddress != null)
                            {
                                _applicationState.SetVoiceChatNumericTunnelAddress(vm.Id, voiceTunnel.NumericAddress);
                            }
                            _ = _dispatcher.InvokeAsync(() =>
                            {
                                vm.VoiceChatTunnelAddress = voiceTunnel.PublicAddress;
                                vm.VoiceChatNumericTunnelAddress = voiceTunnel.NumericAddress;
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(L.F("Failed to pre-resolve offline tunnels on dashboard load: {0}", ex.Message));
            }
        }
    }
}

