using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Desktop.Localization;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Application.Services.Shell;

namespace PocketMC.Desktop.Features.Dashboard
{
    public class DashboardInstanceListViewModel : ViewModelBase
    {
        private readonly InstanceRegistry _registry;
        private readonly ServerProcessManager _serverProcessManager;
        private readonly IServerLifecycleService _lifecycleService;
        private readonly ApplicationState _applicationState;
        private readonly PocketMC.Application.Interfaces.Instances.IGeyserDetector _geyserDetector;
        private readonly PocketMC.Application.Services.Networking.ISimpleVoiceChatDetector _voiceChatDetector;
        private readonly PocketMC.Application.Interfaces.Networking.ILocalNetworkAddressService _localNetworkAddressService;

        private bool _isLoading = true;
        private bool _hasLoadedOnce;
        private bool _showAllInstances;
        private readonly List<InstanceCardViewModel> _allCards = new();

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (SetProperty(ref _isLoading, value))
                {
                    NotifyVisibilityProperties();
                }
            }
        }

        public bool ShowAllInstances
        {
            get => _showAllInstances;
            set
            {
                if (SetProperty(ref _showAllInstances, value))
                {
                    ApplyFilter();
                }
            }
        }

        public int TotalCount => _allCards.Count;
        public int HiddenCount => _allCards.Count(c => c.IsHidden);
        public bool HasHiddenInstances => HiddenCount > 0;
        public Visibility ShowAllFilterVisibility => HasHiddenInstances || ShowAllInstances ? Visibility.Visible : Visibility.Collapsed;
        public string ShowAllLabel => HiddenCount > 0 ? L.F("Show All ({0} hidden)", HiddenCount) : L.T("Show All");
        public bool HasNoInstances => !IsLoading && _allCards.Count == 0;
        public bool HasOnlyHiddenInstances => !IsLoading && _allCards.Count > 0 && Instances.Count == 0;
        public string AllHiddenDescriptionText => HiddenCount == 1
            ? L.T("1 server is currently hidden from the dashboard.")
            : L.F("{0} servers are currently hidden from the dashboard.", HiddenCount);

        public IReadOnlyList<InstanceCardViewModel> AllInstances => _allCards;
        public ObservableCollection<InstanceCardViewModel> Instances { get; } = new();

        public DashboardInstanceListViewModel(
            InstanceRegistry registry,
            ServerProcessManager serverProcessManager,
            IServerLifecycleService lifecycleService,
            ApplicationState applicationState,
            PocketMC.Application.Interfaces.Instances.IGeyserDetector geyserDetector,
            PocketMC.Application.Services.Networking.ISimpleVoiceChatDetector voiceChatDetector,
            PocketMC.Application.Interfaces.Networking.ILocalNetworkAddressService? localNetworkAddressService = null)
        {
            _registry = registry;
            _serverProcessManager = serverProcessManager;
            _lifecycleService = lifecycleService;
            _applicationState = applicationState;
            _geyserDetector = geyserDetector;
            _voiceChatDetector = voiceChatDetector;
            _localNetworkAddressService = localNetworkAddressService ?? new PocketMC.Infrastructure.Networking.LocalNetworkAddressService();
        }

        public async Task LoadInstancesAsync()
        {
            if (!_applicationState.IsConfigured)
            {
                IsLoading = false;
                return;
            }

            if (!_hasLoadedOnce && _allCards.Count == 0)
            {
                IsLoading = true;
            }

            var metas = await Task.Run(() =>
            {
                var list = _registry.GetAll()
                    .OrderByDescending(m => m.PinnedAt.HasValue)
                    .ThenBy(m => m.PinnedAt)
                    .ThenByDescending(m => m.CreatedAt)
                    .ToList();

                foreach (var meta in list)
                {
                    if (meta.ServerPort == null)
                    {
                        string? path = _registry.GetPath(meta.Id);
                        if (!string.IsNullOrEmpty(path))
                        {
                            string propsFile = System.IO.Path.Combine(path, "server.properties");
                            if (System.IO.File.Exists(propsFile))
                            {
                                var props = PocketMC.Application.Services.Instances.ServerPropertiesParser.Read(propsFile);
                                if (props.TryGetValue("server-port", out var pPort) && int.TryParse(pPort, out int parsedPort))
                                {
                                    meta.ServerPort = parsedPort;
                                }
                            }
                        }
                    }
                }
                return list;
            });

            if (metas.Count == 0)
            {
                _allCards.Clear();
                Instances.Clear();
                _hasLoadedOnce = true;
                IsLoading = false;
                NotifyVisibilityProperties();
                return;
            }

            var existingVms = _allCards.ToList();
            var updatedVms = new List<InstanceCardViewModel>();

            foreach (var meta in metas)
            {
                var existing = existingVms.FirstOrDefault(v => v.Id == meta.Id);
                if (existing != null)
                {
                    existing.UpdateFromMetadata(meta);
                    updatedVms.Add(existing);
                }
                else
                {
                    var newVm = new InstanceCardViewModel(meta, _serverProcessManager, _lifecycleService, _applicationState, _registry, _geyserDetector, _voiceChatDetector, _localNetworkAddressService);
                    updatedVms.Add(newVm);
                }
            }

            foreach (var vm in updatedVms)
            {
                var process = _serverProcessManager.GetProcess(vm.Id);
                if (process != null) vm.UpdateState(process.State);
            }

            _allCards.Clear();
            _allCards.AddRange(updatedVms);

            _hasLoadedOnce = true;
            ApplyFilter();
            IsLoading = false;
        }

        public void ApplyFilter()
        {
            var visibleVms = ShowAllInstances
                ? _allCards
                : _allCards.Where(vm => !vm.IsHidden).ToList();

            bool hasChanged = Instances.Count != visibleVms.Count || !Instances.SequenceEqual(visibleVms);
            if (hasChanged)
            {
                Instances.Clear();
                foreach (var vm in visibleVms)
                {
                    Instances.Add(vm);
                }
            }

            NotifyVisibilityProperties();
        }

        private void NotifyVisibilityProperties()
        {
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(HiddenCount));
            OnPropertyChanged(nameof(HasHiddenInstances));
            OnPropertyChanged(nameof(ShowAllFilterVisibility));
            OnPropertyChanged(nameof(ShowAllLabel));
            OnPropertyChanged(nameof(HasNoInstances));
            OnPropertyChanged(nameof(HasOnlyHiddenInstances));
            OnPropertyChanged(nameof(AllHiddenDescriptionText));
        }

        public void LoadInstances()
        {
            _ = LoadInstancesAsync();
        }

        public InstanceCardViewModel? GetById(Guid id) => _allCards.FirstOrDefault(i => i.Id == id) ?? Instances.FirstOrDefault(i => i.Id == id);
    }
}

