using PocketMC.Desktop.Infrastructure;
using PocketMC.Desktop.Core.Interfaces;
using System;
using System.Windows.Input;
using System.IO;
using System.Windows.Media.Imaging;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.OS;

namespace PocketMC.Desktop.Features.Settings
{
    public class SettingsGeneralVM : ViewModelBase
    {
        private readonly UpdateService _updateService;
        private string _serverDir;
        private readonly IDialogService _dialogService;
        private readonly IAppNavigationService _navigationService;
        private readonly Action _markDirty;
        private readonly IImageProcessingService _imageProcessingService;

        public void UpdateServerDir(string newDir) => _serverDir = newDir;

        private string? _motd;
        public string? Motd { get => _motd; set { if (SetProperty(ref _motd, value)) _markDirty(); } }

        private string _instanceName = string.Empty;
        public string InstanceName { get => _instanceName; set { if (SetProperty(ref _instanceName, value)) _markDirty(); } }

        private string _instanceDescription = string.Empty;
        public string InstanceDescription { get => _instanceDescription; set { if (SetProperty(ref _instanceDescription, value)) _markDirty(); } }

        private bool _autoStartWithApp;
        public bool AutoStartWithApp { get => _autoStartWithApp; set { if (SetProperty(ref _autoStartWithApp, value)) _markDirty(); } }

        private string _serverPort = "25565";
        public string ServerPort { get => _serverPort; set { if (SetProperty(ref _serverPort, value)) _markDirty(); } }

        private string _geyserBedrockPort = "19132";
        public string GeyserBedrockPort { get => _geyserBedrockPort; set { if (SetProperty(ref _geyserBedrockPort, value)) _markDirty(); } }

        private string _tunnelProvider = PocketMC.Domain.Models.TunnelProviders.Playit;
        public string TunnelProvider { get => _tunnelProvider; set { if (SetProperty(ref _tunnelProvider, value)) { _markDirty(); OnPropertyChanged(nameof(UsesVoxelPort)); } } }
        public bool UsesVoxelPort => TunnelProvider == PocketMC.Domain.Models.TunnelProviders.VoxelPort;

        /// <summary>What the "public address" list offers: the saved value and the name shown.</summary>
        public System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>> TunnelProviderOptions { get; } = new[]
        {
            new System.Collections.Generic.KeyValuePair<string, string>(PocketMC.Domain.Models.TunnelProviders.Playit, "Playit.gg"),
            new System.Collections.Generic.KeyValuePair<string, string>(PocketMC.Domain.Models.TunnelProviders.VoxelPort, "VoxelPort"),
        };

        private string _voxelPortRegion = PocketMC.Domain.Models.VoxelPortRegions.Auto;
        public string VoxelPortRegion { get => _voxelPortRegion; set { if (SetProperty(ref _voxelPortRegion, value)) _markDirty(); } }
        public System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>> VoxelPortRegionOptions => PocketMC.Domain.Models.VoxelPortRegions.Options;

        private bool _voxelPortPrimary;
        public bool VoxelPortPrimary { get => _voxelPortPrimary; set { if (SetProperty(ref _voxelPortPrimary, value)) _markDirty(); } }

        private string? _serverIp;
        public string? ServerIp { get => _serverIp; set { if (SetProperty(ref _serverIp, value)) _markDirty(); } }

        private BitmapImage? _serverIcon;
        public BitmapImage? ServerIcon { get => _serverIcon; set => SetProperty(ref _serverIcon, value); }

        public ICommand BrowseIconCommand { get; }
        public ICommand CheckForUpdatesCommand { get; }

        public SettingsGeneralVM(
            string serverDir,
            UpdateService updateService,
            IDialogService dialogService,
            IAppNavigationService navigationService,
            Action markDirty,
            IImageProcessingService imageProcessingService)
        {
            _serverDir = serverDir;
            _updateService = updateService;
            _dialogService = dialogService;
            _navigationService = navigationService;
            _markDirty = markDirty;
            _imageProcessingService = imageProcessingService;

            BrowseIconCommand = new RelayCommand(async _ => await BrowseIconAsync());
            CheckForUpdatesCommand = new RelayCommand(
                async _ => await _updateService.CheckAndDownloadAsync(),
                _ => _updateService.CurrentStage != UpdateStage.Checking && _updateService.CurrentStage != UpdateStage.Downloading);

            _updateService.OnStatusChanged += _ =>
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested());
            };
        }

        public void LoadIcon()
        {
            var iconPath = Path.Combine(_serverDir, "server-icon.png");
            if (File.Exists(iconPath))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(iconPath);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                    bmp.EndInit();
                    ServerIcon = bmp;
                }
                catch { ServerIcon = null; }
            }
            else ServerIcon = null;
        }

        public async System.Threading.Tasks.Task BrowseIconAsync()
        {
            var file = await _dialogService.OpenFileDialogAsync("Select Server Icon", "Image Files (*.png;*.jpg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp");
            if (file != null)
            {
                try
                {
                    // Navigate to the in-app crop page as a detail page
                    var cropPage = new ImageCropPage(file, _navigationService, OnCropComplete, _imageProcessingService);
                    _navigationService.NavigateToDetailPage(
                        cropPage,
                        "Crop Server Icon",
                        DetailRouteKind.ImageCrop,
                        DetailBackNavigation.PreviousDetail);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage("Error", "Failed to open crop editor: " + ex.Message, DialogType.Error);
                }
            }
        }

        private void OnCropComplete(BitmapImage croppedIcon)
        {
            try
            {
                var targetPath = Path.Combine(_serverDir, "server-icon.png");

                // Write the 64x64 PNG to disk
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(croppedIcon));
                using (var fs = new FileStream(targetPath, FileMode.Create))
                {
                    encoder.Save(fs);
                }

                ServerIcon = croppedIcon;
                _markDirty();
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Error", "Failed to save server icon: " + ex.Message, DialogType.Error);
            }
        }
    }
}


