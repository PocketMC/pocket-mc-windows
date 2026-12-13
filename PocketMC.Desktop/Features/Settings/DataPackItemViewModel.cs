using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Mods;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Desktop.Localization;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Desktop.Features.Settings
{
    public class DataPackItemViewModel : ViewModelBase
    {
        private AddonManifestEntry? _manifestEntry;
        private AddonUpdateStatus _updateStatus = AddonUpdateStatus.Unknown;
        private string _displayName;
        private string? _version;
        private string? _minecraftVersion;
        private string _sourceLabel = L.T("Manual");
        private ImageSource? _icon;
        private bool _canToggle = true;
        private bool _isUpdating;
        private bool _isIncompatible;
        private string? _incompatibleBadgeLabel;
        private string? _incompatibilityReason;

        public DataPackItemViewModel(DataPackEntry entry)
        {
            Entry = entry;
            _displayName = entry.IsFolder ? entry.Name : Path.GetFileNameWithoutExtension(entry.Name);
        }

        public DataPackEntry Entry { get; private set; }
        public string Name => Entry.Name;
        public string FileName => Entry.Name;

        internal void ApplyEntry(DataPackEntry entry)
        {
            Entry = entry;
            OnPropertyChanged(nameof(Entry));
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(IsDisabled));
            OnPropertyChanged(nameof(ToggleText));
            OnPropertyChanged(nameof(ToggleActionLabel));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(ToggleToolTip));
        }

        internal void NotifyToggleBinding()
        {
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(IsDisabled));
        }

        public string DisplayName
        {
            get => _displayName;
            set => SetProperty(ref _displayName, value);
        }

        public string? Version
        {
            get => _version;
            set
            {
                if (SetProperty(ref _version, value))
                {
                    OnPropertyChanged(nameof(HasVersion));
                }
            }
        }

        public bool HasVersion => !string.IsNullOrWhiteSpace(_version);

        public string? MinecraftVersion
        {
            get => _minecraftVersion;
            set
            {
                if (SetProperty(ref _minecraftVersion, value))
                {
                    OnPropertyChanged(nameof(HasMinecraftVersion));
                }
            }
        }

        public bool HasMinecraftVersion => !string.IsNullOrWhiteSpace(_minecraftVersion);

        public string PackTypeLabel => Entry.IsFolder ? L.T("Folder") : L.T("Data Pack");

        public string SourceLabel
        {
            get => _sourceLabel;
            set => SetProperty(ref _sourceLabel, value);
        }

        public ImageSource? Icon
        {
            get => _icon;
            set => SetProperty(ref _icon, value);
        }

        public double SizeKb { get; set; }
        public DateTime LastModified { get; set; }

        public bool IsEnabled => Entry.IsEnabled;
        public bool IsDisabled => !Entry.IsEnabled;
        public string ToggleText => Entry.IsEnabled ? L.T("Disable") : L.T("Enable");
        public string ToggleActionLabel => Entry.IsEnabled ? L.T("Disable") : L.T("Enable");
        public string StatusText => Entry.IsEnabled ? L.T("Enabled") : L.T("Disabled");

        public bool CanToggle
        {
            get => _canToggle;
            set
            {
                if (SetProperty(ref _canToggle, value))
                {
                    OnPropertyChanged(nameof(ToggleToolTip));
                }
            }
        }

        public string ToggleToolTip => CanToggle
            ? L.F("{0} this data pack", ToggleActionLabel)
            : L.T("Stop the server before enabling or disabling data packs.");

        public bool IsUpdating
        {
            get => _isUpdating;
            set => SetProperty(ref _isUpdating, value);
        }

        public bool IsIncompatible
        {
            get => _isIncompatible;
            set
            {
                if (SetProperty(ref _isIncompatible, value))
                {
                    OnPropertyChanged(nameof(ShowIncompatibleBadge));
                    OnPropertyChanged(nameof(IncompatibleToolTip));
                }
            }
        }

        public string? IncompatibleBadgeLabel
        {
            get => _incompatibleBadgeLabel;
            set
            {
                if (SetProperty(ref _incompatibleBadgeLabel, value))
                {
                    OnPropertyChanged(nameof(IncompatibleToolTip));
                }
            }
        }

        public string? IncompatibilityReason
        {
            get => _incompatibilityReason;
            set
            {
                if (SetProperty(ref _incompatibilityReason, value))
                {
                    OnPropertyChanged(nameof(IncompatibleToolTip));
                }
            }
        }

        public bool ShowIncompatibleBadge => _isIncompatible;

        public string IncompatibleToolTip => !string.IsNullOrWhiteSpace(_incompatibleBadgeLabel) && !string.IsNullOrWhiteSpace(_incompatibilityReason)
            ? $"{_incompatibleBadgeLabel}: {_incompatibilityReason}"
            : (_incompatibilityReason ?? _incompatibleBadgeLabel ?? L.T("Incompatible data pack"));

        public AddonManifestEntry? ManifestEntry
        {
            get => _manifestEntry;
            set
            {
                if (SetProperty(ref _manifestEntry, value))
                {
                    OnPropertyChanged(nameof(IsTracked));
                }
            }
        }

        public bool IsTracked => _manifestEntry != null;

        public AddonUpdateStatus UpdateStatus
        {
            get => _updateStatus;
            set => SetProperty(ref _updateStatus, value);
        }

        public AddonUpdateInfo? UpdateInfo { get; set; }

        public ICommand? ToggleCommand { get; set; }
        public ICommand? RemoveCommand { get; set; }
        public ICommand? CheckUpdateCommand { get; set; }
        public ICommand? OpenFolderCommand { get; set; }
    }
}
