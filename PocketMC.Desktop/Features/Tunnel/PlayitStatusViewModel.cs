using System;
using PocketMC.Desktop.Localization;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PocketMC.Application.Interfaces.Tunnels;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Domain.Models.Tunnel;

namespace PocketMC.Desktop.Features.Tunnel
{
    public partial class PlayitStatusViewModel : ViewModelBase
    {
        private readonly IPlayitStatusService _playitStatusService;
        private readonly IAppNavigationService _navigationService;

        public ObservableCollection<PlayitStatusMonitorViewModel> Monitors { get; } = new();

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        private string? _lastUpdated;
        public string? LastUpdated
        {
            get => _lastUpdated;
            set => SetProperty(ref _lastUpdated, value);
        }

        public ICommand RefreshCommand { get; }
        public ICommand GoBackCommand { get; }

        public PlayitStatusViewModel(IPlayitStatusService playitStatusService, IAppNavigationService navigationService)
        {
            _playitStatusService = playitStatusService;
            _navigationService = navigationService;
            RefreshCommand = new AsyncRelayCommand(async (o) => await LoadStatusAsync());
            GoBackCommand = new RelayCommand((o) => GoBack());
        }

        public async Task LoadStatusAsync()
        {
            if (IsLoading) return;
            IsLoading = true;

            try
            {
                var statusData = await _playitStatusService.GetNetworkStatusAsync(CancellationToken.None);

                // Never block a background thread on the UI thread: run inline when we are
                // already on the UI thread, otherwise queue a fire-and-forget operation.
                var dispatcher = System.Windows.Application.Current.Dispatcher;
                if (dispatcher.CheckAccess())
                {
                    UpdateMonitors(statusData);
                }
                else
                {
                    _ = dispatcher.InvokeAsync(() => UpdateMonitors(statusData));
                }
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void UpdateMonitors(System.Collections.Generic.IReadOnlyCollection<PocketMC.Domain.Models.Tunnel.PlayitStatusMonitor> statusData)
        {
            Monitors.Clear();
            foreach (var monitor in statusData)
            {
                Monitors.Add(new PlayitStatusMonitorViewModel(monitor));
            }
            LastUpdated = L.F("Last updated: {0}", DateTime.Now.ToString("t"));
        }

        private void GoBack()
        {
            _navigationService.NavigateBack();
        }
    }

    public class PlayitStatusMonitorViewModel
    {
        public string Name { get; }
        public string StatusClass { get; }
        public string StatusText { get; }
        public Brush? IconColor { get; }

        public PlayitStatusMonitorViewModel(PlayitStatusMonitor monitor)
        {
            Name = monitor.Name ?? "Unknown Node";
            StatusClass = monitor.StatusClass ?? "unknown";

            string brushKey;
            switch (StatusClass.ToLowerInvariant())
            {
                case "success":
                    StatusText = monitor.StatusText ?? "Operational";
                    brushKey = "SystemFillColorSuccessBrush";
                    break;
                case "warning":
                    StatusText = monitor.StatusText ?? "Degraded";
                    brushKey = "SystemFillColorCautionBrush";
                    break;
                case "danger":
                    StatusText = monitor.StatusText ?? "Outage";
                    brushKey = "SystemFillColorCriticalBrush";
                    break;
                default:
                    StatusText = monitor.StatusText ?? "Unknown";
                    brushKey = "TextFillColorSecondaryBrush";
                    break;
            }

            if (System.Windows.Application.Current != null && System.Windows.Application.Current.Resources.Contains(brushKey))
            {
                IconColor = System.Windows.Application.Current.Resources[brushKey] as Brush;
            }
        }
    }
}
