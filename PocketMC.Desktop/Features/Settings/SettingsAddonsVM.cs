using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Mods;
using PocketMC.Desktop.Localization;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Domain.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Core.Mvvm;

using PocketMC.Infrastructure.Security;
using PocketMC.Infrastructure.Backups;
using PocketMC.Application.Services.Setup;
using PocketMC.Infrastructure.Java;
using PocketMC.Desktop.Features.Console;
using PocketMC.Infrastructure.Networking;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;

using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Application.Services.Shell;
using PocketMC.Desktop.Core.Presentation;
using PocketMC.Application.Services.Mods;
using PocketMC.Infrastructure.Mods;
using PocketMC.Infrastructure.Marketplace;
using System.Windows.Media;
using PocketMC.Infrastructure;
using PocketMC.Infrastructure.OS;
using PocketMC.Desktop.Infrastructure;
using System.Threading;

namespace PocketMC.Desktop.Features.Settings
{
    public class SettingsAddonsVM : ViewModelBase
    {
        private readonly InstanceMetadata _metadata;
        private string _serverDir;

        public void UpdateServerDir(string newDir) => _serverDir = newDir;
        private readonly ModpackService _modpackService;
        private readonly BedrockAddonInstaller _bedrockInstaller;
        private readonly IDialogService _dialogService;
        private readonly IAppNavigationService _navigationService;
        private readonly IServiceProvider _serviceProvider;
        private readonly Func<bool> _isRunningCheck;
        private readonly Action _onAddonChanged;
        private readonly AddonManifestService _manifestService;
        private readonly SemaphoreSlim _localImportGate = new(1, 1);
        private readonly AddonInventoryService _inventoryService;
        private readonly AddonToggleService _toggleService;
        private readonly AddonUpdateCheckService _updateCheckService;
        private readonly AddonUpdateService _updateService;

        // ── Installed addon collections ──────────────────────────────────
        private List<PluginItemViewModel> _allPlugins = new();
        private List<ModItemViewModel> _allMods = new();
        private List<BedrockPackItemViewModel> _allBehaviorPacks = new();
        private List<BedrockPackItemViewModel> _allResourcePacks = new();

        public ObservableCollection<PluginItemViewModel> Plugins { get; } = new();
        public ObservableCollection<ModItemViewModel> Mods { get; } = new();
        public ObservableCollection<BedrockPackItemViewModel> BehaviorPacks { get; } = new();
        public ObservableCollection<BedrockPackItemViewModel> ResourcePacks { get; } = new();

        // ── Search & Filter ──────────────────────────────────────────────
        private string _searchText = "";
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    ApplyFiltersAndSort();
                }
            }
        }

        private string _selectedSortOption = "Name";
        public string SelectedSortOption
        {
            get => _selectedSortOption;
            set
            {
                if (SetProperty(ref _selectedSortOption, value))
                {
                    ApplyFiltersAndSort();
                }
            }
        }

        public List<string> SortOptions { get; } = new()
        {
            "Name", "Last Modified", "Size", "Loader Type", "Source"
        };

        private bool _isLoading = true;
        public bool IsLoading
        {
            get => _isLoading;
            set => SetProperty(ref _isLoading, value);
        }

        public bool IsServerRunning => _isRunningCheck();
        public bool ShowServerRunningAddonMessage => IsServerRunning && (_allMods.Count > 0 || _allPlugins.Count > 0 || _allBehaviorPacks.Count > 0 || _allResourcePacks.Count > 0);
        public string ServerRunningAddonMessage => L.T("Stop the server before enabling or disabling mods/plugins/packs.");

        private bool _autoUpdateAddons;
        public bool AutoUpdateAddons { get => _autoUpdateAddons; set { if (SetProperty(ref _autoUpdateAddons, value)) _onAddonChanged(); } }

        private bool _texturepackRequired;
        public bool TexturepackRequired
        {
            get => _texturepackRequired;
            set
            {
                if (SetProperty(ref _texturepackRequired, value))
                {
                    UpdateServerPropertiesTexturepackRequired(value);
                    _onAddonChanged();
                }
            }
        }

        private int _selectedBedrockTab = 0; // 0 = Behavior Packs, 1 = Resource Packs
        public int SelectedBedrockTab
        {
            get => _selectedBedrockTab;
            set
            {
                if (SetProperty(ref _selectedBedrockTab, value))
                {
                    OnPropertyChanged(nameof(IsBehaviorPacksTabSelected));
                    OnPropertyChanged(nameof(IsResourcePacksTabSelected));
                }
            }
        }

        public bool IsBehaviorPacksTabSelected
        {
            get => _selectedBedrockTab == 0;
            set { if (value) SelectedBedrockTab = 0; }
        }

        public bool IsResourcePacksTabSelected
        {
            get => _selectedBedrockTab == 1;
            set { if (value) SelectedBedrockTab = 1; }
        }

        public ICommand SelectBedrockTabCommand { get; }
        public string SearchPlaceholder => IsBedrockDedicated ? L.T("Search add-ons and packs...") : L.T("Search plugins and mods...");

        // ── Engine predicates ────────────────────────────────────────────
        public bool ShowVanillaWarning => _metadata.ServerType?.StartsWith("Vanilla", StringComparison.OrdinalIgnoreCase) == true;
        public bool IsBedrockDedicated => _metadata.Compatibility.Family == EngineFamily.Bedrock;
        public bool IsPocketmine => _metadata.Compatibility.Family == EngineFamily.Pocketmine;
        public bool IsBedrockOrPocketmine => IsBedrockDedicated || IsPocketmine;
        /// <summary>True for Java-based engines (Vanilla, Paper, Fabric, Forge, NeoForge).</summary>
        public bool IsJavaEngine => _metadata.Compatibility.IsJavaEngine;

        public bool SupportsPlugins => _metadata.Compatibility.SupportsPlugins;
        public bool SupportsMods => _metadata.Compatibility.SupportsMods;
        public bool SupportsModrinth => _metadata.Compatibility.SupportsModrinth;
        public bool SupportsModpacks => _metadata.Compatibility.SupportsModpacks;
        public bool SupportsBedrockAddons => _metadata.Compatibility.SupportsBedrockAddons;

        // ── Commands ─────────────────────────────────────────────────────
        // Shared / Java
        public ICommand AddPluginCommand { get; }
        public ICommand DeletePluginCommand { get; }
        public ICommand BrowseModrinthPluginsCommand { get; }
        public ICommand AddModCommand { get; }
        public ICommand DeleteModCommand { get; }
        public ICommand BrowseModrinthModsCommand { get; }
        public ICommand BrowseModpacksCommand { get; }

        // Bedrock-specific
        public ICommand ImportBedrockAddonCommand { get; }
        public ICommand DeleteBedrockAddonCommand { get; }
        public ICommand ToggleBedrockPackCommand { get; }
        public ICommand MoveBedrockPackUpCommand { get; }
        public ICommand MoveBedrockPackDownCommand { get; }

        // PocketMine-specific


        // Update commands
        public ICommand UpdatePluginCommand { get; }
        public ICommand UpdateModCommand { get; }
        public ICommand UpdateAllPluginsCommand { get; }
        public ICommand UpdateAllModsCommand { get; }


        // Extra context commands
        public ICommand OpenFolderCommand { get; }
        public ICommand ToggleModActiveCommand { get; }

        internal Action<string>? CustomFolderOpener { get; set; }
        internal Action<string>? CustomFileSelector { get; set; }

        // Update All state
        private bool _isUpdatingAll;
        public bool IsUpdatingAll
        {
            get => _isUpdatingAll;
            set => SetProperty(ref _isUpdatingAll, value);
        }

        private string _updateAllStatusText = "";
        public string UpdateAllStatusText
        {
            get => _updateAllStatusText;
            set => SetProperty(ref _updateAllStatusText, value);
        }

        // Incompatible Addons Warning Banner
        private bool _showIncompatibleWarning;
        public bool ShowIncompatibleWarning
        {
            get => _showIncompatibleWarning;
            set => SetProperty(ref _showIncompatibleWarning, value);
        }

        private string _incompatibleWarningMessage = "";
        public string IncompatibleWarningMessage
        {
            get => _incompatibleWarningMessage;
            set => SetProperty(ref _incompatibleWarningMessage, value);
        }

        public bool DontAskAgainIncompatible
        {
            get => _metadata.DontAskAgainRemoveIncompatibleAddons;
            set
            {
                if (_metadata.DontAskAgainRemoveIncompatibleAddons != value)
                {
                    _metadata.DontAskAgainRemoveIncompatibleAddons = value;
                    OnPropertyChanged(nameof(DontAskAgainIncompatible));
                    SaveMetadata();
                    _onAddonChanged();
                }
            }
        }

        public ICommand RemoveIncompatibleAddonsCommand { get; }
        public ICommand DismissIncompatibleWarningCommand { get; }



        public SettingsAddonsVM(
            InstanceMetadata metadata,
            string serverDir,
            ModpackService modpackService,
            IDialogService dialogService,
            IAppNavigationService navigationService,
            IServiceProvider serviceProvider,
            Func<bool> isRunningCheck,
            Action onAddonChanged)
        {
            _metadata = metadata;
            _serverDir = serverDir;
            _modpackService = modpackService;
            _dialogService = dialogService;
            _navigationService = navigationService;
            _serviceProvider = serviceProvider;
            _isRunningCheck = isRunningCheck;
            _onAddonChanged = onAddonChanged;
            _manifestService = serviceProvider.GetRequiredService<AddonManifestService>();
            _inventoryService = serviceProvider.GetRequiredService<AddonInventoryService>();
            _toggleService = serviceProvider.GetRequiredService<AddonToggleService>();
            _updateCheckService = serviceProvider.GetRequiredService<AddonUpdateCheckService>();
            _updateService = serviceProvider.GetRequiredService<AddonUpdateService>();

            // Resolve the Bedrock installer from DI (if not Bedrock this is a no-op).
            _bedrockInstaller = serviceProvider.GetRequiredService<BedrockAddonInstaller>();

            // ── Plugin commands — routed by engine ───────────────────────────────────
            // BDS: no plugins concept (addons handled via Mods section below)
            // PocketMine: .phar files via Poggit browser
            // Java: JAR files via local picker
            AddPluginCommand = new RelayCommand(
                async _ => await AddPluginAsync(),
                _ => !_isRunningCheck() && !ShowVanillaWarning && _metadata.Compatibility.SupportsPlugins);
            DeletePluginCommand = new RelayCommand(
                async p => await DeletePluginAsync(p switch
                {
                    PluginItemViewModel plugin => plugin.Path,
                    string s => s,
                    _ => null
                }),
                _ => !_isRunningCheck() && _metadata.Compatibility.SupportsPlugins);
            BrowseModrinthPluginsCommand = new RelayCommand(
                _ => { BrowseModrinth("project_type:plugin"); },
                _ => _metadata.Compatibility.SupportsPlugins && (_metadata.Compatibility.SupportsModrinth || IsPocketmine));

            // ── Mod commands — routed by engine ──────────────────────────────────────
            // BDS: "Add Mod" triggers local .mcpack/.mcaddon import
            // Java: JAR picker
            AddModCommand = new RelayCommand(
                async _ => { if (IsBedrockDedicated) await ImportBedrockAddonAsync(); else await AddModAsync(); },
                _ => !_isRunningCheck() && !ShowVanillaWarning && (_metadata.Compatibility.SupportsMods || _metadata.Compatibility.SupportsBedrockAddons));
            DeleteModCommand = new RelayCommand(
                async p =>
                {
                    if (IsBedrockDedicated)
                        await DeleteBedrockPackAsync(p);
                    else
                        await DeleteModAsync(p switch
                        {
                            ModItemViewModel mod => mod.Path,
                            string s => s,
                            _ => null
                        });
                },
                _ => !_isRunningCheck());
            BrowseModrinthModsCommand = new RelayCommand(
                _ => { if (IsBedrockDedicated) ImportBedrockAddonCommand?.Execute(null); else BrowseModrinth("project_type:mod"); },
                _ => _metadata.Compatibility.SupportsMods && _metadata.Compatibility.SupportsModrinth);
            BrowseModpacksCommand = new RelayCommand(_ => BrowseModrinth("project_type:modpack"), _ => _metadata.Compatibility.SupportsModpacks);

            // ── Bedrock-specific commands ─
            SelectBedrockTabCommand = new RelayCommand(p =>
            {
                if (p is int tab) SelectedBedrockTab = tab;
                else if (int.TryParse(p?.ToString(), out int parsedTab)) SelectedBedrockTab = parsedTab;
            });
            ImportBedrockAddonCommand = new RelayCommand(async _ => await ImportBedrockAddonAsync(), _ => IsBedrockDedicated && !_isRunningCheck());
            DeleteBedrockAddonCommand = new RelayCommand(async p => await DeleteBedrockPackAsync(p), _ => IsBedrockDedicated && !_isRunningCheck());
            ToggleBedrockPackCommand = new RelayCommand(async p => await ToggleBedrockPackAsync(p as BedrockPackItemViewModel), p => p is BedrockPackItemViewModel && !_isRunningCheck());
            MoveBedrockPackUpCommand = new RelayCommand(async p => await MoveBedrockPackAsync(p as BedrockPackItemViewModel, true), p => p is BedrockPackItemViewModel pack && pack.IsEnabled && !_isRunningCheck());
            MoveBedrockPackDownCommand = new RelayCommand(async p => await MoveBedrockPackAsync(p as BedrockPackItemViewModel, false), p => p is BedrockPackItemViewModel pack && pack.IsEnabled && !_isRunningCheck());

            if (IsBedrockDedicated)
            {
                LoadServerPropertiesTexturepackRequired();
            }

            // ── PocketMine-specific commands ──────────────────────────────


            // ── Update commands ──────────────────────────────────────────────
            UpdatePluginCommand = new RelayCommand(
                async p => await UpdateAddonAsync(p as PluginItemViewModel),
                p => !_isUpdatingAll && p is PluginItemViewModel { IsUpdating: false });
            UpdateModCommand = new RelayCommand(
                async p => await UpdateAddonAsync(p as ModItemViewModel),
                p => !_isUpdatingAll && p is ModItemViewModel { IsUpdating: false, IsDisabled: false });
            UpdateAllPluginsCommand = new RelayCommand(
                async _ => await UpdateAllAddonsAsync(isPlugins: true),
                _ => !_isUpdatingAll && Plugins.Any(p => p.IsTracked));
            UpdateAllModsCommand = new RelayCommand(
                async _ => await UpdateAllAddonsAsync(isPlugins: false),
                _ => !_isUpdatingAll && Mods.Any(m => m.IsTracked));


            OpenFolderCommand = new RelayCommand(p => OpenAddonFolder(p));
            ToggleModActiveCommand = new RelayCommand(async p => await ToggleAddonStateAsync(p), CanToggleAddon);

            RemoveIncompatibleAddonsCommand = new RelayCommand(async _ => await RemoveIncompatibleAddonsAsync());
            DismissIncompatibleWarningCommand = new RelayCommand(_ => DismissIncompatibleWarning());
        }

        private void SaveMetadata()
        {
            try
            {
                var instanceManager = _serviceProvider.GetService(typeof(PocketMC.Application.Services.Instances.InstanceManager)) as PocketMC.Application.Services.Instances.InstanceManager;
                if (instanceManager != null)
                {
                    instanceManager.SaveMetadata(_metadata, _serverDir);
                }
            }
            catch { }
        }

        public async Task RemoveIncompatibleAddonsAsync()
        {
            var incompatibleMods = _allMods.Where(m => m.IsIncompatible).ToList();
            var incompatiblePlugins = _allPlugins.Where(p => p.IsIncompatible).ToList();

            foreach (var mod in incompatibleMods)
            {
                try
                {
                    if (File.Exists(mod.Path)) await FileUtils.DeleteFileAsync(mod.Path);
                    await _manifestService.UnregisterByFileNameAsync(_serverDir, mod.FileName);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage("Error", L.F("Could not delete {0}: {1}", mod.FileName, ex.Message), DialogType.Error);
                }
            }

            foreach (var plugin in incompatiblePlugins)
            {
                try
                {
                    if (File.Exists(plugin.Path)) await FileUtils.DeleteFileAsync(plugin.Path);
                    await _manifestService.UnregisterByFileNameAsync(_serverDir, plugin.FileName);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage("Error", L.F("Could not delete {0}: {1}", plugin.FileName, ex.Message), DialogType.Error);
                }
            }

            ShowIncompatibleWarning = false;
            await LoadAddonsCoreAsync();
            _onAddonChanged();
        }

        public void DismissIncompatibleWarning()
        {
            ShowIncompatibleWarning = false;
        }

        public void LoadAddons()
        {
            _ = Task.Run(LoadAddonsCoreAsync);
        }

        public Task LoadAddonsAsync()
        {
            return LoadAddonsCoreAsync();
        }

        private bool IsLoaderCompatible(string loaderType)
        {
            if (string.IsNullOrEmpty(loaderType))
                return true;
            
            if (loaderType == "Unknown")
                return false;

            if (loaderType.Equals("Plugin", StringComparison.OrdinalIgnoreCase))
            {
                return _metadata.Compatibility.SupportsPlugins;
            }

            return _metadata.Compatibility.CompatibleLoaderNames
                .Any(l => l.Equals(loaderType, StringComparison.OrdinalIgnoreCase));
        }

        internal void LoadAddonsSync()
        {
            LoadAddonsCoreAsync().GetAwaiter().GetResult();
        }

        private async Task LoadAddonsCoreAsync()
        {
            DispatchToUI(() => IsLoading = true);
            try
            {
                var modrinthService = _serviceProvider.GetService(typeof(PocketMC.Infrastructure.Marketplace.ModrinthService)) as PocketMC.Infrastructure.Marketplace.ModrinthService;
                if (modrinthService != null)
                {
                    await _manifestService.SyncManifestAsync(_serverDir, modrinthService, _metadata.Compatibility);
                }

                var manifest = _manifestService.LoadManifest(_serverDir);
                if (IsBedrockDedicated)
                {
                    LoadServerPropertiesTexturepackRequired();
                    var (bps, rps) = await BuildBedrockPacksAsync();
                    _allBehaviorPacks = bps;
                    _allResourcePacks = rps;
                    _allMods = new List<ModItemViewModel>();
                    _allPlugins = new List<PluginItemViewModel>();
                    ApplyFiltersAndSort();
                }
                else if (IsPocketmine)
                {
                    var items = BuildPocketminePluginList(manifest);
                    _allPlugins = items;
                    _allMods = new List<ModItemViewModel>();
                    _allBehaviorPacks = new List<BedrockPackItemViewModel>();
                    _allResourcePacks = new List<BedrockPackItemViewModel>();
                    ApplyFiltersAndSort();
                }
                else
                {
                    var inventory = await _inventoryService.ScanAsync(_metadata, _serverDir);
                    var pluginItems = inventory
                        .Where(item => item.Kind == AddonKind.Plugin)
                        .Select(CreatePluginViewModel)
                        .ToList();
                    var modItems = inventory
                        .Where(item => item.Kind == AddonKind.Mod)
                        .Select(CreateModViewModel)
                        .ToList();
                    _allPlugins = pluginItems;
                    _allMods = modItems;
                    _allBehaviorPacks = new List<BedrockPackItemViewModel>();
                    _allResourcePacks = new List<BedrockPackItemViewModel>();
                    ApplyFiltersAndSort();
                }

                var incompatibleMods = _allMods.Where(m => m.IsIncompatible).ToList();
                var incompatiblePlugins = _allPlugins.Where(p => p.IsIncompatible).ToList();
                int incompatibleCount = incompatibleMods.Count + incompatiblePlugins.Count;

                if (incompatibleCount > 0 && !DontAskAgainIncompatible)
                {
                    IncompatibleWarningMessage = incompatibleCount == 1
                        ? "1 of your installed add-ons appears to be incompatible with this server. Would you like to automatically remove it?"
                        : L.F("{0} of your installed add-ons appear to be incompatible with this server. Would you like to automatically remove them?", incompatibleCount);
                    ShowIncompatibleWarning = true;
                }
                else
                {
                    ShowIncompatibleWarning = false;
                }
            }
            finally
            {
                DispatchToUI(() => IsLoading = false);
            }
        }

        private static void DispatchToUI(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                action();
            else
                dispatcher.Invoke(action);
        }

        public void RefreshRunningState()
        {
            DispatchToUI(() =>
            {
                bool running = _isRunningCheck();
                foreach (var plugin in _allPlugins)
                {
                    plugin.CanEnable = plugin.IsDisabled && !running;
                    plugin.CanDisable = !plugin.IsDisabled && !running;
                }

                foreach (var mod in _allMods)
                {
                    mod.CanEnable = mod.IsDisabled && !running;
                    mod.CanDisable = !mod.IsDisabled && !running;
                }

                OnPropertyChanged(nameof(IsServerRunning));
                OnPropertyChanged(nameof(ShowServerRunningAddonMessage));
                CommandManager.InvalidateRequerySuggested();
            });
        }

        // ── Bedrock addon management ──────────────────────────────────────

        private void LoadServerPropertiesTexturepackRequired()
        {
            try
            {
                string propsPath = Path.Combine(_serverDir, "server.properties");
                if (File.Exists(propsPath))
                {
                    foreach (var line in File.ReadAllLines(propsPath))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.StartsWith("texturepack-required", StringComparison.OrdinalIgnoreCase))
                        {
                            int eq = trimmed.IndexOf('=');
                            if (eq > 0)
                            {
                                string val = trimmed[(eq + 1)..].Trim();
                                _texturepackRequired = bool.TryParse(val, out bool b) && b;
                                OnPropertyChanged(nameof(TexturepackRequired));
                                break;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private void UpdateServerPropertiesTexturepackRequired(bool required)
        {
            try
            {
                string propsPath = Path.Combine(_serverDir, "server.properties");
                if (File.Exists(propsPath))
                {
                    var lines = File.ReadAllLines(propsPath).ToList();
                    bool found = false;
                    for (int i = 0; i < lines.Count; i++)
                    {
                        if (lines[i].Trim().StartsWith("texturepack-required", StringComparison.OrdinalIgnoreCase))
                        {
                            lines[i] = $"texturepack-required={(required ? "true" : "false")}";
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                    {
                        lines.Add($"texturepack-required={(required ? "true" : "false")}");
                    }
                    File.WriteAllLines(propsPath, lines);
                }
            }
            catch { }
        }

        private async Task<(List<BedrockPackItemViewModel> BehaviorPacks, List<BedrockPackItemViewModel> ResourcePacks)> BuildBedrockPacksAsync()
        {
            var bps = new List<BedrockPackItemViewModel>();
            var rps = new List<BedrockPackItemViewModel>();

            var installed = _bedrockInstaller.GetPacks(_serverDir);
            var sorted = installed
                .OrderByDescending(p => p.IsEnabled)
                .ThenBy(p => p.IsEnabled ? p.LoadOrder : int.MaxValue)
                .ThenBy(p => p.Name);

            foreach (var pack in sorted)
            {
                var vm = new BedrockPackItemViewModel
                {
                    Uuid = pack.Uuid,
                    Name = pack.Name,
                    Description = pack.Description,
                    Version = pack.Version,
                    MinEngineVersion = pack.MinEngineVersion,
                    PackType = pack.PackType,
                    DirectoryPath = pack.DirectoryPath,
                    IconPath = pack.IconPath,
                    IsEnabled = pack.IsEnabled,
                    LoadOrder = pack.LoadOrder,
                    SizeKb = pack.SizeKb,
                    LastModified = pack.LastModified,
                    Icon = pack.PackType == BedrockPackType.Behavior ? AddonIconService.BedrockBehaviorFallback : AddonIconService.BedrockResourceFallback
                };

                if (!string.IsNullOrWhiteSpace(pack.IconPath) && File.Exists(pack.IconPath))
                {
                    _ = Task.Run(async () =>
                    {
                        var icon = await AddonIconService.GetLocalIconAsync(pack.IconPath);
                        if (icon != null)
                        {
                            DispatchToUI(() => vm.Icon = icon);
                        }
                    });
                }

                if (pack.PackType == BedrockPackType.Behavior)
                {
                    bps.Add(vm);
                }
                else
                {
                    rps.Add(vm);
                }
            }

            return (bps, rps);
        }

        private async Task ToggleBedrockPackAsync(BedrockPackItemViewModel? pack)
        {
            if (pack == null) return;
            if (_isRunningCheck())
            {
                pack.NotifyToggleBinding();
                _dialogService.ShowMessage("Server is Running", ServerRunningAddonMessage, DialogType.Warning);
                return;
            }

            var list = pack.PackType == BedrockPackType.Behavior ? _allBehaviorPacks : _allResourcePacks;
            var previousOrders = list.Select(p => (Pack: p, p.LoadOrder)).ToList();

            bool targetState = !pack.IsEnabled;
            pack.IsEnabled = targetState;

            var activePacks = list
                .Where(p => p.IsEnabled)
                .OrderBy(p => p.LoadOrder > 0 ? p.LoadOrder : int.MaxValue)
                .ThenBy(p => ReferenceEquals(p, pack) ? 1 : 0)
                .ToList();

            int order = 1;
            foreach (var activePack in activePacks)
            {
                activePack.LoadOrder = order++;
            }

            if (!targetState)
            {
                pack.LoadOrder = -1;
            }

            try
            {
                await _bedrockInstaller.SetPackEnabledAsync(_serverDir, pack.Uuid, pack.PackType, targetState);
                _onAddonChanged();
            }
            catch (Exception ex)
            {
                // Revert toggled state and all renumbered LoadOrder values on failure.
                pack.IsEnabled = !targetState;
                foreach (var (snapshotPack, previousOrder) in previousOrders)
                {
                    snapshotPack.LoadOrder = previousOrder;
                }
                _dialogService.ShowMessage("Error", L.F("Could not toggle pack: {0}", ex.Message), DialogType.Error);
            }
        }

        private async Task MoveBedrockPackAsync(BedrockPackItemViewModel? pack, bool moveUp)
        {
            if (pack == null || !pack.IsEnabled) return;
            if (_isRunningCheck())
            {
                _dialogService.ShowMessage("Server is Running", ServerRunningAddonMessage, DialogType.Warning);
                return;
            }

            var collection = pack.PackType == BedrockPackType.Behavior ? BehaviorPacks : ResourcePacks;
            var allList = pack.PackType == BedrockPackType.Behavior ? _allBehaviorPacks : _allResourcePacks;

            int curUiIdx = collection.IndexOf(pack);
            if (curUiIdx < 0) return;

            var activePacks = allList.Where(p => p.IsEnabled).OrderBy(p => p.LoadOrder).ToList();
            int curActiveIdx = activePacks.IndexOf(pack);
            if (curActiveIdx < 0) return;

            int targetActiveIdx = moveUp ? curActiveIdx - 1 : curActiveIdx + 1;
            if (targetActiveIdx < 0 || targetActiveIdx >= activePacks.Count) return;

            var otherPack = activePacks[targetActiveIdx];
            int otherUiIdx = collection.IndexOf(otherPack);
            if (otherUiIdx < 0) return;

            int oldOrder = pack.LoadOrder;
            pack.LoadOrder = otherPack.LoadOrder;
            otherPack.LoadOrder = oldOrder;

            collection.Move(curUiIdx, otherUiIdx);

            try
            {
                await _bedrockInstaller.ReorderPackAsync(_serverDir, pack.Uuid, pack.PackType, moveUp);
                _onAddonChanged();
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Error", L.F("Could not reorder pack: {0}", ex.Message), DialogType.Error);
            }
        }

        private async Task DeleteBedrockPackAsync(object? param)
        {
            if (param == null) return;
            if (_isRunningCheck())
            {
                _dialogService.ShowMessage("Server is Running", ServerRunningAddonMessage, DialogType.Warning);
                return;
            }

            BedrockPackItemViewModel? pack = param as BedrockPackItemViewModel;
            if (pack == null && param is string pathOrId)
            {
                pack = _allBehaviorPacks.Concat(_allResourcePacks).FirstOrDefault(p =>
                    string.Equals(p.Uuid, pathOrId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.DirectoryPath, pathOrId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(p.DirectoryPath), pathOrId, StringComparison.OrdinalIgnoreCase));
            }

            if (pack == null) return;

            string packTypeStr = pack.PackType == BedrockPackType.Behavior ? "behavior" : "resource";
            if (await _dialogService.ShowDialogAsync("Confirm Delete", L.F("Permanently remove {0} pack '{1}'?\n\nThis will remove it from your world and delete the pack files from disk.", packTypeStr, pack.DisplayName), DialogType.Question) != DialogResult.Yes)
                return;

            try
            {
                await _bedrockInstaller.DeletePackAsync(_serverDir, pack.Uuid, pack.PackType);
                if (pack.PackType == BedrockPackType.Behavior)
                {
                    _allBehaviorPacks.Remove(pack);
                    BehaviorPacks.Remove(pack);
                }
                else
                {
                    _allResourcePacks.Remove(pack);
                    ResourcePacks.Remove(pack);
                }
                _onAddonChanged();
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Error", L.F("Could not delete pack: {0}", ex.Message), DialogType.Error);
            }
        }

        private async Task ImportBedrockAddonAsync()
        {
            if (_isRunningCheck())
            {
                _dialogService.ShowMessage("Server is Running", ServerRunningAddonMessage, DialogType.Warning);
                return;
            }

            const string filter = "Bedrock Add-ons (*.mcpack;*.mcaddon;*.zip)|*.mcpack;*.mcaddon;*.zip|All Files (*.*)|*.*";
            var files = await _dialogService.OpenFilesDialogAsync("Import Bedrock Add-on(s)", filter);
            if (files == null || files.Length == 0) return;

            int successCount = 0;
            var errors = new List<string>();

            await _dialogService.ShowProgressDialogAsync(
                "Importing Bedrock Add-ons",
                "Preparing to import add-ons...",
                async (progress) =>
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        var f = files[i];
                        string fileName = Path.GetFileName(f);
                        double pct = ((double)i / files.Length) * 100.0;
                        progress.Report(new ProgressDialogUpdate
                        {
                            Percentage = pct,
                            Message = L.F("Importing ({0}/{1}): {2}...", i + 1, files.Length, fileName)
                        });

                        try
                        {
                            var installed = await _bedrockInstaller.InstallAddonAsync(f, _serverDir);
                            successCount += installed.Count;
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"{fileName}: {ex.Message}");
                        }
                    }

                    progress.Report(new ProgressDialogUpdate
                    {
                        Percentage = 100.0,
                        Message = L.T("Finalizing add-on import...")
                    });
                });

            LoadAddons();
            _onAddonChanged();

            if (errors.Count > 0)
            {
                string msg = string.Join("\n\n", errors);
                string title = errors.Count == 1 ? "Invalid Add-on" : "Import Warnings";
                _dialogService.ShowMessage(title, msg, DialogType.Warning);
            }
            else if (successCount > 0)
            {
                _dialogService.ShowMessage("Installed", L.F("{0} Bedrock pack(s) installed and registered in your world successfully.", successCount), DialogType.Information);
            }
        }

        // ── PocketMine plugin management ──────────────────────────────────

        private List<PluginItemViewModel> BuildPocketminePluginList(AddonManifest manifest)
        {
            var result = new List<PluginItemViewModel>();
            var dir = System.IO.Path.Combine(_serverDir, "plugins");
            if (!Directory.Exists(dir)) return result;

            foreach (var file in Directory.GetFiles(dir, "*.phar"))
            {
                var fi = new FileInfo(file);
                var entry = manifest.Entries.FirstOrDefault(e =>
                    e.FileName.Equals(fi.Name, StringComparison.OrdinalIgnoreCase));

                string sourceLabel = entry != null ? (entry.Provider ?? "Manual") : "Manual";

                var vm = new PluginItemViewModel
                {
                    Name = entry?.DisplayName ?? entry?.ProjectTitle ?? Path.GetFileNameWithoutExtension(fi.Name),
                    FileName = fi.Name,
                    Path = file,
                    ApiVersion = "PocketMine",
                    SizeKb = fi.Length / 1024.0,
                    IsMismatch = false,
                    LastModified = fi.LastWriteTime,
                    ManifestEntry = entry,
                    SourceLabel = sourceLabel,
                    Icon = AddonIconService.PluginFallback
                };

                if (entry != null && !string.IsNullOrWhiteSpace(entry.IconUrl))
                {
                    _ = Task.Run(async () =>
                    {
                        var remoteIcon = await AddonIconService.GetCachedRemoteIconAsync(entry.IconUrl);
                        if (remoteIcon != null)
                        {
                            System.Windows.Application.Current.Dispatcher.Invoke(() => vm.Icon = remoteIcon);
                        }
                    });
                }

                result.Add(vm);
            }

            foreach (var subDir in Directory.GetDirectories(dir))
            {
                string pluginYml = System.IO.Path.Combine(subDir, "plugin.yml");
                if (File.Exists(pluginYml))
                {
                    var di = new DirectoryInfo(subDir);
                    if (result.Any(p => string.Equals(Path.GetFileNameWithoutExtension(p.FileName), di.Name, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var entry = manifest.Entries.FirstOrDefault(e =>
                        e.FileName.Equals(di.Name, StringComparison.OrdinalIgnoreCase));

                    string sourceLabel = entry != null ? (entry.Provider ?? "Folder") : "Folder";

                    double sizeKb = 0;
                    try
                    {
                        sizeKb = di.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024.0;
                    }
                    catch { }

                    var vm = new PluginItemViewModel
                    {
                        Name = entry?.DisplayName ?? entry?.ProjectTitle ?? di.Name,
                        FileName = di.Name,
                        Path = subDir,
                        ApiVersion = "PocketMine",
                        SizeKb = sizeKb,
                        IsMismatch = false,
                        LastModified = di.LastWriteTime,
                        ManifestEntry = entry,
                        SourceLabel = sourceLabel,
                        Icon = AddonIconService.PluginFallback
                    };

                    result.Add(vm);
                }
            }

            return result;
        }



        // ── Java plugin / mod management ──────────────────────────────────

        private async Task AddPluginAsync()
        {
            if (!await _localImportGate.WaitAsync(0))
            {
                return;
            }

            try
            {
                string filter = IsPocketmine ? "PHAR Files (*.phar)|*.phar" : "JAR Files (*.jar)|*.jar";
                var files = await _dialogService.OpenFilesDialogAsync("Select Plugin(s)", filter);
                if (files == null || files.Length == 0) return;

                var queuedDependencyRoots = new List<MarketplaceVersion>();
                await _dialogService.ShowProgressDialogAsync(
                    "Importing Plugins",
                    "Preparing to import plugins...",
                    async (progress) =>
                    {
                    for (int i = 0; i < files.Length; i++)
                    {
                        var f = files[i];
                        string currentFileName = Path.GetFileName(f);
                        double pct = ((double)i / files.Length) * 100.0;
                        progress.Report(new ProgressDialogUpdate
                        {
                            Percentage = pct,
                            Message = L.F("Importing ({0}/{1}): {2}...", i + 1, files.Length, currentFileName)
                        });

                        PocketMC.Domain.Models.JavaModMetadata? metadata = null;

                        if (!IsPocketmine)
                        {
                            metadata = PocketMC.Infrastructure.Mods.JavaModMetadataService.ScanJar(f, _metadata.ServerType);

                            if (metadata.IsCorrupt)
                            {
                                var res = await _dialogService.ShowDialogAsync("Corrupt JAR Archive",
                                    L.F("The file '{0}' appears to be corrupt or is not a valid JAR file.\n\nDo you want to install it anyway?", System.IO.Path.GetFileName(f)),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (metadata.LoaderType != "Plugin" && metadata.LoaderType != "Unknown")
                            {
                                var res = await _dialogService.ShowDialogAsync("Incompatible Add-on",
                                    L.F("The file '{0}' is a {1} mod, not a server plugin. This server is running {2} which requires plugins (Paper/Spigot/Bukkit).\n\nDo you want to install it anyway?", System.IO.Path.GetFileName(f), metadata.LoaderType, _metadata.ServerType),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (metadata.LoaderType == "Unknown")
                            {
                                var res = await _dialogService.ShowDialogAsync("Missing Metadata",
                                    L.F("The file '{0}' does not contain plugin metadata (plugin.yml or paper-plugin.yml). Are you sure that this is a valid plugin you want to install?", System.IO.Path.GetFileName(f)),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (metadata.IsClientOnly)
                            {
                                var res = await _dialogService.ShowDialogAsync("Client-Only Add-on",
                                    L.F("The file '{0}' appears to be client-side only.\n\nDo you want to install it anyway?", System.IO.Path.GetFileName(f)),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }

                            // API version check
                            if (!string.IsNullOrEmpty(metadata.ApiVersion) && !string.IsNullOrEmpty(_metadata.MinecraftVersion))
                            {
                                if (IsApiVersionIncompatible(metadata.ApiVersion, _metadata.MinecraftVersion))
                                {
                                    var res = await _dialogService.ShowDialogAsync("Incompatible API Version",
                                        L.F("'{0}' requires api-version {1}, but this server is running Minecraft {2}. The plugin may not load correctly.\n\nDo you want to install it anyway?", System.IO.Path.GetFileName(f), metadata.ApiVersion, _metadata.MinecraftVersion),
                                        DialogType.Question);
                                    if (res != DialogResult.Yes) continue;
                                }
                            }
                        }

                        // Modrinth SHA-1 lookup (gives exact ProjectId for duplicate checks and structured dependency auto-install)
                        (MarketplaceVersion? modrinthMatch, MarketplaceProjectInfo? modrinthProject, string? jarSha1) = IsPocketmine
                            ? (null, null, null)
                            : await LookupLocalJarOnModrinthAsync(f);

                        if (metadata != null)
                        {
                            // Dependency display fallback only when Modrinth could not identify this file
                            if ((modrinthMatch == null || modrinthMatch.Dependencies.Count == 0) &&
                                (metadata.RequiredDependencies.Count > 0 || metadata.OptionalDependencies.Count > 0))
                            {
                                var depList = new List<string>();
                                foreach (var dep in metadata.RequiredDependencies)
                                    depList.Add($"[Required] {dep}");
                                foreach (var dep in metadata.OptionalDependencies)
                                    depList.Add($"[Optional] {dep}");

                                _dialogService.ShowMessage(L.T("Plugin Dependencies"),
                                    L.F("The plugin '{0}' has the following dependencies. You must download and install them separately for the plugin to work properly:\n\n{1}", metadata.DisplayName, string.Join("\n", depList)),
                                    DialogType.Information);
                            }
                        }

                        // Step 5: Check for existing plugin
                        string newFileName = System.IO.Path.GetFileName(f);
                        string displayName = string.IsNullOrWhiteSpace(metadata?.DisplayName)
                            ? (modrinthProject?.Title ?? System.IO.Path.GetFileNameWithoutExtension(f))
                            : metadata.DisplayName;
                        string modId = metadata?.ModId ?? "";

                        var existingPlugin = Plugins.FirstOrDefault(p =>
                            IsMatchingExistingAddon(
                                p.FileName,
                                p.ManifestEntry,
                                newFileName,
                                displayName,
                                modId,
                                modrinthMatch,
                                modrinthProject));

                        if (existingPlugin != null)
                        {
                            var overwriteRes = await _dialogService.ShowDialogAsync("Plugin Already Exists", 
                                L.F("The plugin '{0}' appears to be already installed as '{1}'.\n\nDo you want to replace it?", displayName, existingPlugin.FileName), DialogType.Warning);
                            
                            if (overwriteRes != DialogResult.Yes) continue;
                            
                            if (!string.Equals(existingPlugin.FileName, newFileName, StringComparison.OrdinalIgnoreCase) || existingPlugin.IsDisabled)
                            {
                                var oldFilePath = !string.IsNullOrWhiteSpace(existingPlugin.Path)
                                    ? existingPlugin.Path
                                    : System.IO.Path.Combine(_serverDir, "plugins", existingPlugin.FileName);
                                if (File.Exists(oldFilePath)) File.Delete(oldFilePath);
                                
                                await _manifestService.UnregisterByFileNameAsync(_serverDir, existingPlugin.FileName);
                            }
                        }


                        // Step 5: Copy file
                        var dir = System.IO.Path.Combine(_serverDir, "plugins");
                        Directory.CreateDirectory(dir);
                        string targetFile = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(f));
                        await FileUtils.CopyFileAsync(f, targetFile, true);
                        
                        if (modrinthMatch != null)
                        {
                            await RegisterLocalModrinthJarAsync(targetFile, modrinthMatch, modrinthProject, jarSha1);
                            if (modrinthMatch.Dependencies.Count > 0)
                            {
                                queuedDependencyRoots.Add(modrinthMatch);
                            }
                        }
                        else
                        {
                            await TryLinkModrinthByHashAsync(targetFile);
                        }
                    }

                    progress.Report(new ProgressDialogUpdate
                    {
                        Percentage = 100.0,
                        Message = L.T("Finalizing plugin import...")
                    });
                });

            LoadAddons(); 
            _onAddonChanged();
            await InstallQueuedLocalModrinthDependenciesAsync(queuedDependencyRoots);
            }
            finally
            {
                _localImportGate.Release();
            }
        }

        private async Task<(MarketplaceVersion? Version, MarketplaceProjectInfo? Project, string? Sha1)> LookupLocalJarOnModrinthAsync(string filePath)
        {
            try
            {
                var modrinthService = _serviceProvider.GetService(typeof(ModrinthService)) as ModrinthService;
                if (modrinthService == null || !File.Exists(filePath)) return (null, null, null);

                using var sha1 = System.Security.Cryptography.SHA1.Create();
                await using var stream = File.OpenRead(filePath);
                byte[] hashBytes = await sha1.ComputeHashAsync(stream);
                string hash = Convert.ToHexString(hashBytes).ToLowerInvariant();

                var version = await modrinthService.GetVersionByHashAsync(hash, "sha1", _metadata.Compatibility.CompatibleLoaderNames);
                if (version == null || string.IsNullOrWhiteSpace(version.ProjectId))
                {
                    return (null, null, hash);
                }

                version.Hash ??= hash;
                version.HashType ??= "sha1";
                version.Sha1Hash ??= hash;
                var projectInfo = await modrinthService.GetProjectInfoAsync(version.ProjectId);
                return (version, projectInfo, hash);
            }
            catch
            {
                return (null, null, null);
            }
        }

        private Task RegisterLocalModrinthJarAsync(
            string targetFile,
            MarketplaceVersion version,
            MarketplaceProjectInfo? projectInfo,
            string? sha1)
        {
            string title = projectInfo?.Title ?? (!string.IsNullOrWhiteSpace(version.ProjectTitle) ? version.ProjectTitle : Path.GetFileNameWithoutExtension(targetFile));
            string? versionLabel = !string.IsNullOrWhiteSpace(version.VersionNumber)
                ? version.VersionNumber
                : (string.IsNullOrWhiteSpace(version.Name) ? null : version.Name);
            string loader = string.IsNullOrWhiteSpace(version.SelectedLoader)
                ? _metadata.Compatibility.LoaderName
                : version.SelectedLoader.ToLowerInvariant();
            string? mcVer = !string.IsNullOrWhiteSpace(version.MatchedMinecraftVersion)
                ? version.MatchedMinecraftVersion
                : _metadata.MinecraftVersion;

            return _manifestService.RegisterInstallAsync(
                _serverDir,
                "Modrinth",
                version.ProjectId,
                version.Id,
                Path.GetFileName(targetFile),
                title,
                projectInfo?.IconUrl ?? version.IconUrl,
                title,
                projectInfo?.ClientSide ?? version.ClientSide,
                projectInfo?.ServerSide ?? version.ServerSide,
                sha1 ?? version.Hash,
                (sha1 ?? version.Sha1Hash) != null ? "sha1" : version.HashType,
                mcVer,
                loader,
                downloadUrl: version.DownloadUrl,
                projectSlug: projectInfo?.Slug,
                versionName: versionLabel);
        }

        internal static bool IsMatchingExistingAddon(
            string existingFileName,
            AddonManifestEntry? existingManifest,
            string newFileName,
            string displayName,
            string modId,
            MarketplaceVersion? matchedVersion,
            MarketplaceProjectInfo? matchedProject)
        {
            if (string.Equals(existingFileName, newFileName, StringComparison.OrdinalIgnoreCase)) return true;

            if (matchedVersion != null && existingManifest != null &&
                existingManifest.Provider.Equals("Modrinth", StringComparison.OrdinalIgnoreCase) &&
                existingManifest.ProjectId.Equals(matchedVersion.ProjectId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (existingManifest != null)
            {
                if (!string.IsNullOrWhiteSpace(existingManifest.ProjectTitle) &&
                    (string.Equals(existingManifest.ProjectTitle, displayName, StringComparison.OrdinalIgnoreCase) ||
                     (!string.IsNullOrWhiteSpace(matchedProject?.Title) && string.Equals(existingManifest.ProjectTitle, matchedProject.Title, StringComparison.OrdinalIgnoreCase))))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(existingManifest.ProjectSlug))
                {
                    if (string.Equals(existingManifest.ProjectSlug, displayName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(existingManifest.ProjectSlug, modId, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(matchedProject?.Slug) && string.Equals(existingManifest.ProjectSlug, matchedProject.Slug, StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }
            }

            string existingStem = Path.GetFileNameWithoutExtension(existingFileName);
            if (!string.IsNullOrWhiteSpace(displayName) && existingStem.StartsWith(displayName + "-", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(modId) && existingStem.StartsWith(modId + "-", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(existingStem, displayName, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(existingStem, modId, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private async Task InstallQueuedLocalModrinthDependenciesAsync(IReadOnlyList<MarketplaceVersion> matchedRoots)
        {
            if (matchedRoots.Count == 0) return;

            var modrinthService = _serviceProvider.GetService(typeof(ModrinthService)) as ModrinthService;
            var resolver = _serviceProvider.GetService(typeof(DependencyResolverService)) as DependencyResolverService;
            var installer = _serviceProvider.GetService(typeof(MarketplaceFileInstaller)) as MarketplaceFileInstaller;
            if (modrinthService == null || resolver == null || installer == null) return;

            var resolved = new List<ResolvedDependency>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in matchedRoots)
            {
                string rootLoader = string.IsNullOrWhiteSpace(root.SelectedLoader)
                    ? _metadata.Compatibility.LoaderName
                    : root.SelectedLoader;
                var deps = await resolver.ResolveDependenciesForVersionAsync(
                    modrinthService,
                    _serverDir,
                    root,
                    _metadata.MinecraftVersion,
                    rootLoader,
                    _metadata.Compatibility);

                foreach (var dep in deps)
                {
                    var existing = resolved.FirstOrDefault(r =>
                        r.ProjectId.Equals(dep.ProjectId, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(dep.IdAlias) && r.ProjectId.Equals(dep.IdAlias, StringComparison.OrdinalIgnoreCase)));
                    if (existing != null)
                    {
                        if (dep.Type == DependencyType.Incompatible && existing.Type != DependencyType.Incompatible)
                        {
                            existing.Type = DependencyType.Incompatible;
                            existing.IsSelected = false;
                            existing.IsCheckboxEnabled = false;
                            existing.Warning = dep.Warning ?? "Conflicts with another imported add-on.";
                        }
                        else if (dep.Type == DependencyType.Required && existing.Type == DependencyType.Optional && existing.Type != DependencyType.Incompatible)
                        {
                            existing.Type = DependencyType.Required;
                            if (!existing.IsAlreadyInstalled) existing.IsSelected = true;
                            existing.IsCheckboxEnabled = existing.IsAlreadyInstalled;
                        }
                        continue;
                    }

                    resolved.Add(dep);
                }
            }

            bool hasActionableOrBlocking = resolved.Any(d =>
                (!d.IsAlreadyInstalled && (d.IsSelected || d.IsCheckboxEnabled)) ||
                d.Type == DependencyType.Incompatible ||
                d.HasError);

            if (!hasActionableOrBlocking) return;

            var confVm = new DependencyConfirmationViewModel(resolved);
            var confWindow = new DependencyConfirmationWindow(confVm)
            {
                Owner = GetActiveOwnerWindow()
            };
            if (confWindow.ShowDialogWithResult() != true) return;

            var itemsToInstall = resolved
                .Where(d => d.IsSelected)
                .Select(item => new AddonInstallRowViewModel { ResolvedItem = item })
                .ToList();

            if (itemsToInstall.Count == 0) return;

            var installDialog = new AddonInstallDialogWindow
            {
                Owner = GetActiveOwnerWindow()
            };
            installDialog.SetItems(itemsToInstall);
            installDialog.InstallAction = async (row, progress, ct) =>
            {
                await resolver.InstallResolvedAddonAsync(
                    installer,
                    _serverDir,
                    row.ResolvedItem,
                    _metadata.Compatibility,
                    _metadata.MinecraftVersion,
                    progress,
                    ct);
            };
            installDialog.OnAllInstallsCompleted = () =>
            {
                if (installDialog.AnyInstalled)
                {
                    LoadAddons();
                    _onAddonChanged();
                }
            };
            installDialog.ShowDialog();
        }

        private static System.Windows.Window? GetActiveOwnerWindow()
        {
            var win = System.Windows.Application.Current?.MainWindow;
            return win != null && win.IsLoaded && win.IsVisible && System.Windows.PresentationSource.FromVisual(win) != null
                ? win
                : null;
        }

        private async Task TryLinkModrinthByHashAsync(string filePath)
        {
            try
            {
                using var sha1 = System.Security.Cryptography.SHA1.Create();
                using var stream = File.OpenRead(filePath);
                var hashBytes = await sha1.ComputeHashAsync(stream);
                var hash = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();

                var modrinthService = _serviceProvider.GetService(typeof(PocketMC.Infrastructure.Marketplace.ModrinthService)) as PocketMC.Infrastructure.Marketplace.ModrinthService;
                if (modrinthService == null) return;

                var match = await modrinthService.GetVersionsByHashesAsync(new[] { hash }, "sha1");
                if (match != null && match.TryGetValue(hash, out var version) && !string.IsNullOrEmpty(version.ProjectId))
                {
                    var projectInfo = await modrinthService.GetProjectInfoAsync(version.ProjectId);
                    await _manifestService.RegisterInstallAsync(
                        _serverDir,
                        "Modrinth",
                        version.ProjectId,
                        version.Id,
                        System.IO.Path.GetFileName(filePath),
                        projectInfo?.Title ?? System.IO.Path.GetFileNameWithoutExtension(filePath),
                        projectInfo?.IconUrl,
                        projectInfo?.Title ?? System.IO.Path.GetFileNameWithoutExtension(filePath)
                    );
                }
            }
            catch
            {
                // Gracefully fallback to manual on any error (hashing, API, network, etc.)
            }
        }

        private static bool IsApiVersionIncompatible(string? pluginApiVersion, string? serverMinecraftVersion)
        {
            if (string.IsNullOrEmpty(pluginApiVersion) || string.IsNullOrEmpty(serverMinecraftVersion))
                return false;

            try
            {
                var pluginVer = ParseMajorMinor(pluginApiVersion);
                var serverVer = ParseMajorMinor(serverMinecraftVersion);

                if (pluginVer == null || serverVer == null)
                    return false;

                return pluginVer.Value.major > serverVer.Value.major ||
                       (pluginVer.Value.major == serverVer.Value.major && pluginVer.Value.minor > serverVer.Value.minor);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static (int major, int minor)? ParseMajorMinor(string version)
        {
            version = version.Trim().Trim('\'', '"');

            var parts = version.Split('.');
            if (parts.Length < 2) return null;

            if (int.TryParse(parts[0], out int major) && int.TryParse(parts[1], out int minor))
                return (major, minor);

            return null;
        }

        private async Task DeletePluginAsync(string? path)
        {
            if (path != null && await _dialogService.ShowDialogAsync(L.T("Confirm"), L.F("Delete {0}?", System.IO.Path.GetFileName(path)), DialogType.Question) == DialogResult.Yes)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, true);
                    }
                    else if (File.Exists(path))
                    {
                        await FileUtils.DeleteFileAsync(path);
                    }
                    await _manifestService.UnregisterByFileNameAsync(_serverDir, Path.GetFileName(path));
                    LoadAddons();
                    _onAddonChanged();
                }
                catch (Exception ex) { _dialogService.ShowMessage("Error", ex.Message, DialogType.Error); }
            }
        }

        private PluginItemViewModel CreatePluginViewModel(AddonInventoryItem item)
        {
            AddonManifestEntry? entry = FindManifestEntry(item);

            var vm = new PluginItemViewModel
            {
                Name = item.DisplayName,
                DisplayName = item.DisplayName,
                Path = item.FullPath,
                RelativePath = item.RelativePath,
                ApiVersion = item.Version ?? item.LoaderType,
                SizeKb = item.SizeBytes / 1024.0,
                IsMismatch = item.UpdateStatus == AddonUpdateStatus.PossiblyIncompatible,
                LastModified = item.LastModifiedUtc == DateTime.MinValue ? DateTime.MinValue : item.LastModifiedUtc.ToLocalTime(),
                ManifestEntry = entry,
                FileName = item.FileName,
                Version = item.Version,
                LoaderType = item.LoaderType,
                SideLabel = item.SideLabel,
                SideSupport = item.SideSupport,
                SourceLabel = item.Provenance?.Provider ?? "Manual",
                Icon = AddonIconService.GetIcon(item.FullPath, "Plugin", item.IconBytes),
                IsDisabled = item.State == AddonState.Disabled,
                State = item.State,
                Kind = item.Kind,
                IsIncompatible = item.IsIncompatible,
                IncompatibleBadgeLabel = item.IncompatibleBadgeLabel,
                IncompatibilityReason = item.IncompatibilityReason,
                UpdateStatus = item.UpdateStatus,
                UpdateInfo = item.UpdateInfo,
                CanEnable = item.CanEnable,
                CanDisable = item.CanDisable,
                RequiresServerStopped = item.RequiresServerStopped
            };

            if (item.IconBytes == null && entry != null && !string.IsNullOrWhiteSpace(entry.IconUrl))
            {
                _ = Task.Run(async () =>
                {
                    var remoteIcon = await AddonIconService.GetCachedRemoteIconAsync(entry.IconUrl);
                    if (remoteIcon != null)
                    {
                        System.Windows.Application.Current.Dispatcher.Invoke(() => vm.Icon = remoteIcon);
                    }
                });
            }

            return vm;
        }

        private ModItemViewModel CreateModViewModel(AddonInventoryItem item)
        {
            AddonManifestEntry? entry = FindManifestEntry(item);

            return new ModItemViewModel
            {
                Name = item.DisplayName,
                DisplayName = item.DisplayName,
                FileName = item.FileName,
                Path = item.FullPath,
                RelativePath = item.RelativePath,
                SizeKb = item.SizeBytes / 1024.0,
                LastModified = item.LastModifiedUtc == DateTime.MinValue ? DateTime.MinValue : item.LastModifiedUtc.ToLocalTime(),
                ManifestEntry = entry,
                Version = item.Version,
                LoaderType = item.LoaderType,
                SourceLabel = item.Provenance?.Provider ?? "Manual",
                Icon = AddonIconService.GetIcon(item.FullPath, item.LoaderType, item.IconBytes),
                SideSupport = item.SideSupport,
                SideLabel = item.SideLabel,
                IsClientOnly = item.SideSupport == ModSideSupport.ClientOnly,
                IsMetadataUnknown = item.LoaderType == "Unknown",
                IsDisabled = item.State == AddonState.Disabled,
                State = item.State,
                Kind = item.Kind,
                IsIncompatible = item.IsIncompatible,
                IncompatibleBadgeLabel = item.IncompatibleBadgeLabel,
                IncompatibilityReason = item.IncompatibilityReason,
                UpdateStatus = item.UpdateStatus,
                UpdateInfo = item.UpdateInfo,
                CanEnable = item.CanEnable,
                CanDisable = item.CanDisable,
                RequiresServerStopped = item.RequiresServerStopped
            };
        }

        private AddonManifestEntry? FindManifestEntry(AddonInventoryItem item)
        {
            var manifest = _manifestService.LoadManifest(_serverDir);
            return manifest.Entries.FirstOrDefault(entry =>
                entry.FileName.Equals(item.FileName, StringComparison.OrdinalIgnoreCase) ||
                entry.FileName.Equals(Path.GetFileName(item.RelativePath), StringComparison.OrdinalIgnoreCase));
        }

        private async Task AddModAsync()
        {
            if (!await _localImportGate.WaitAsync(0))
            {
                return;
            }

            try
            {
                var files = await _dialogService.OpenFilesDialogAsync("Select Mod(s)", "JAR Files (*.jar)|*.jar");
                if (files == null || files.Length == 0) return;

                var queuedDependencyRoots = new List<MarketplaceVersion>();
                await _dialogService.ShowProgressDialogAsync(
                    "Importing Mods",
                    "Preparing to import mods...",
                    async (progress) =>
                    {
                    for (int i = 0; i < files.Length; i++)
                    {
                        var f = files[i];
                        var fileName = System.IO.Path.GetFileName(f);
                        double pct = ((double)i / files.Length) * 100.0;
                        progress.Report(new ProgressDialogUpdate
                        {
                            Percentage = pct,
                            Message = L.F("Importing ({0}/{1}): {2}...", i + 1, files.Length, fileName)
                        });

                        PocketMC.Domain.Models.JavaModMetadata? metadata = null;

                        if (!IsBedrockDedicated && !IsPocketmine)
                        {
                            metadata = PocketMC.Infrastructure.Mods.JavaModMetadataService.ScanJar(f, _metadata.ServerType);
                        }

                        (MarketplaceVersion? modrinthMatch, MarketplaceProjectInfo? modrinthProject, string? jarSha1) =
                            (IsBedrockDedicated || IsPocketmine)
                                ? (null, null, null)
                                : await LookupLocalJarOnModrinthAsync(f);

                        if (!IsBedrockDedicated && !IsPocketmine && metadata != null)
                        {
                            if (metadata.IsCorrupt)
                            {
                                var res = await _dialogService.ShowDialogAsync("Corrupt JAR Archive",
                                    L.F("The file '{0}' appears to be corrupt or is not a valid JAR file.\n\nDo you want to install it anyway?", fileName),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (metadata.LoaderType == "Plugin" || metadata.HasPluginMetadata)
                            {
                                var res = await _dialogService.ShowDialogAsync("Invalid Mod",
                                    L.F("The file '{0}' is a Bukkit/Paper plugin, not a {1} mod. Plugins must be placed in the plugins folder.\n\nDo you want to install it anyway?", fileName, _metadata.ServerType),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (metadata.LoaderType == "Unknown")
                            {
                                var res = await _dialogService.ShowDialogAsync("Missing Metadata",
                                    L.F("The file '{0}' does not contain mod metadata. Are you sure that this is a valid mod you want to install?", fileName),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (!IsLoaderCompatible(metadata.LoaderType))
                            {
                                var res = await _dialogService.ShowDialogAsync("Incompatible Mod Loader",
                                    L.F("The mod '{0}' requires {1} mod loader, but this server is running {2}.\n\nDo you want to install it anyway?", fileName, metadata.LoaderType, _metadata.ServerType),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (metadata.IsClientOnly)
                            {
                                var res = await _dialogService.ShowDialogAsync("Client-Only Mod",
                                    L.F("The mod '{0}' is a client-side only mod and may not work on a dedicated server.\n\nDo you want to install it anyway?", fileName),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (!PocketMC.Domain.Models.SemanticVersionHelper.IsCompatible(metadata.RequiredMinecraftVersion, _metadata.MinecraftVersion))
                            {
                                var res = await _dialogService.ShowDialogAsync("Incompatible Minecraft Version",
                                    L.F("The mod '{0}' requires Minecraft {1}, but this server is running {2}.\n\nDo you want to install it anyway?", fileName, metadata.RequiredMinecraftVersion, _metadata.MinecraftVersion),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }
                            else if (!PocketMC.Domain.Models.SemanticVersionHelper.IsCompatible(metadata.RequiredLoaderVersion, _metadata.LoaderVersion))
                            {
                                var res = await _dialogService.ShowDialogAsync("Incompatible Loader Version",
                                    L.F("The mod '{0}' requires {1} Loader {2}, but this server is running {3}.\n\nDo you want to install it anyway?", fileName, metadata.LoaderType, metadata.RequiredLoaderVersion, _metadata.LoaderVersion),
                                    DialogType.Warning);
                                if (res != DialogResult.Yes) continue;
                            }

                            if ((modrinthMatch == null || modrinthMatch.Dependencies.Count == 0) &&
                                (metadata.RequiredDependencies.Count > 0 || metadata.OptionalDependencies.Count > 0))
                            {
                                var depList = new List<string>();
                                foreach (var dep in metadata.RequiredDependencies)
                                    depList.Add($"[Required] {dep}");
                                foreach (var dep in metadata.OptionalDependencies)
                                    depList.Add($"[Optional] {dep}");

                                _dialogService.ShowMessage(L.T("Mod Dependencies"),
                                    L.F("The mod '{0}' has the following dependencies. You must download and install them separately for the mod to work properly:\n\n{1}", metadata.DisplayName, string.Join("\n", depList)),
                                    DialogType.Information);
                            }
                        }

                        // Check for existing mod
                        string newFileName = System.IO.Path.GetFileName(f);
                        string displayName = string.IsNullOrWhiteSpace(metadata?.DisplayName)
                            ? (modrinthProject?.Title ?? System.IO.Path.GetFileNameWithoutExtension(f))
                            : metadata.DisplayName;
                        string modId = metadata?.ModId ?? "";

                        var existingMod = Mods.FirstOrDefault(p =>
                            IsMatchingExistingAddon(
                                p.FileName,
                                p.ManifestEntry,
                                newFileName,
                                displayName,
                                modId,
                                modrinthMatch,
                                modrinthProject));

                        if (existingMod != null)
                        {
                            var overwriteRes = await _dialogService.ShowDialogAsync("Mod Already Exists", 
                                L.F("The mod '{0}' appears to be already installed as '{1}'.\n\nDo you want to replace it?", displayName, existingMod.FileName), DialogType.Warning);
                            
                            if (overwriteRes != DialogResult.Yes) continue;
                            
                            if (!string.Equals(existingMod.FileName, newFileName, StringComparison.OrdinalIgnoreCase) || existingMod.IsDisabled)
                            {
                                var oldFilePath = !string.IsNullOrWhiteSpace(existingMod.Path)
                                    ? existingMod.Path
                                    : System.IO.Path.Combine(_serverDir, "mods", existingMod.FileName);
                                if (File.Exists(oldFilePath)) File.Delete(oldFilePath);
                                
                                await _manifestService.UnregisterByFileNameAsync(_serverDir, existingMod.FileName);
                            }
                        }

                        var dir = System.IO.Path.Combine(_serverDir, "mods");
                        Directory.CreateDirectory(dir);
                        string targetFile = System.IO.Path.Combine(dir, System.IO.Path.GetFileName(f));
                        await FileUtils.CopyFileAsync(f, targetFile, true);

                        if (modrinthMatch != null)
                        {
                            await RegisterLocalModrinthJarAsync(targetFile, modrinthMatch, modrinthProject, jarSha1);
                            if (modrinthMatch.Dependencies.Count > 0)
                            {
                                queuedDependencyRoots.Add(modrinthMatch);
                            }
                        }
                        else
                        {
                            await TryLinkModrinthByHashAsync(targetFile);
                        }
                    }

                    progress.Report(new ProgressDialogUpdate
                    {
                        Percentage = 100.0,
                        Message = L.T("Finalizing mod import...")
                    });
                });

            LoadAddons(); 
            _onAddonChanged();
            await InstallQueuedLocalModrinthDependenciesAsync(queuedDependencyRoots);
            }
            finally
            {
                _localImportGate.Release();
            }
        }

        private async Task DeleteModAsync(string? path)
        {
            if (path != null && await _dialogService.ShowDialogAsync(L.T("Confirm"), L.F("Delete {0}?", System.IO.Path.GetFileName(path)), DialogType.Question) == DialogResult.Yes)
            {
                try
                {
                    await FileUtils.DeleteFileAsync(path);
                    await _manifestService.UnregisterByFileNameAsync(_serverDir, Path.GetFileName(path));
                    LoadAddons();
                    _onAddonChanged();
                }
                catch (Exception ex) { _dialogService.ShowMessage("Error", ex.Message, DialogType.Error); }
            }
        }

        // ── Modrinth / browser navigation ─────────────────────────────────

        private void BrowseModrinth(string projectType) => BrowseModrinthInternal(projectType);

        private void BrowseModrinthInternal(string projectType)
        {
            // For BDS, we never show the web browser — use local import instead.
            if (IsBedrockDedicated)
            {
                _dialogService.ShowMessage(L.T("Local Import Required"), L.T("Bedrock add-ons cannot be browsed from a URL. Use the 'Import Local Add-on' button to install .mcpack or .mcaddon files."),
                    DialogType.Information);
                return;
            }

            try
            {
                var browserPage = (PluginBrowserPage)ActivatorUtilities.CreateInstance(
                    _serviceProvider,
                    typeof(PluginBrowserPage),
                    new object[]
                    {
                        _serverDir,
                        _metadata.MinecraftVersion,
                        projectType,
                        (Action)(() => { LoadAddons(); _onAddonChanged(); }),
                        _metadata.Compatibility
                    });



                _navigationService.NavigateToDetailPage(
                    browserPage, "Marketplace",
                    DetailRouteKind.PluginBrowser,
                    DetailBackNavigation.PreviousDetail);
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Failed", ex.Message, DialogType.Error);
            }
        }


        private async Task UpdateAddonAsync(PluginItemViewModel? vm)
        {
            if (vm == null) return;
            await UpdateAddonCoreAsync(
                vm.Kind,
                vm.State,
                vm.RelativePath,
                vm.Path,
                vm.LoaderTypeForUpdate,
                vm.Version,
                vm.Name,
                b => vm.IsUpdating = b,
                status => vm.UpdateStatus = status,
                info => vm.UpdateInfo = info,
                vm.ManifestEntry);
        }

        private async Task UpdateAddonAsync(ModItemViewModel? vm)
        {
            if (vm == null) return;
            await UpdateAddonCoreAsync(
                vm.Kind,
                vm.State,
                vm.RelativePath,
                vm.Path,
                vm.LoaderType,
                vm.Version,
                vm.Name,
                b => vm.IsUpdating = b,
                status => vm.UpdateStatus = status,
                info => vm.UpdateInfo = info,
                vm.ManifestEntry);
        }

        /// <summary>
        /// Core update logic shared by plugin and mod update commands.
        /// Checks for available update via provider API, prompts user, downloads and replaces.
        /// </summary>
        private async Task UpdateAddonCoreAsync(
            AddonKind kind,
            AddonState state,
            string relativePath,
            string fullPath,
            string loaderType,
            string? version,
            string displayName,
            Action<bool> setUpdating,
            Action<AddonUpdateStatus> setUpdateStatus,
            Action<AddonUpdateInfo?> setUpdateInfo,
            AddonManifestEntry? manifestEntry = null)
        {
            setUpdating(true);

            try
            {
                var inventoryItem = new AddonInventoryItem
                {
                    InstanceId = _metadata.Id,
                    Kind = kind,
                    State = state,
                    DisplayName = displayName,
                    FileName = Path.GetFileName(relativePath),
                    RelativePath = relativePath,
                    FullPath = fullPath,
                    LoaderType = loaderType,
                    Version = version,
                    SideSupport = ModSideSupport.Unknown,
                    SideLabel = L.T("Side unknown"),
                    Dependencies = Array.Empty<string>(),

                };

                AddonUpdateCheckResultModel result = null!;

                var checkViewModel = new AddonUpdateCheckRowViewModel
                {
                    DisplayName = displayName,
                    OriginalVM = new object(), // Not used for single check
                    CheckAction = async () =>
                    {
                        result = await _updateCheckService.CheckAsync(_metadata, _serverDir, inventoryItem);
                        setUpdateStatus(result.Status);
                        setUpdateInfo(result.UpdateInfo);
                        return result.Status == AddonUpdateStatus.UpdateAvailable;
                    }
                };

                var checkDialog = new AddonUpdateCheckDialogWindow();
                checkDialog.SetItems(new[] { checkViewModel });
                checkDialog.Owner = System.Windows.Application.Current.MainWindow;
                checkDialog.ShowDialog();

                if (!checkDialog.ProceedToUpdate)
                {
                    setUpdating(false);
                    
                    if (!checkDialog.UpdatesFound && !checkDialog.IsCancelled)
                    {
                        _dialogService.ShowMessage("Up to Date", L.F("{0} is already up to date.", displayName), DialogType.Information);
                    }
                    
                    return; // User cancelled or closed the dialog without proceeding, or it was auto-closed due to being up-to-date
                }

                // Prompt user to install when an update is found
                if (result.Status == AddonUpdateStatus.UpdateAvailable && result.UpdateInfo != null && manifestEntry != null)
                {
                    string latestVersion = result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? "new version";
                    string installedVersion = version ?? "unknown";
                    string message = BuildUpdateConfirmationMessage(
                        displayName, installedVersion, latestVersion,
                        result.UpdateInfo.Warnings?.ToList() ?? new List<string>());

                    var dialogResult = await _dialogService.ShowDialogAsync("Update Available", message, DialogType.Question);
                    if (dialogResult == DialogResult.Yes)
                    {
                        setUpdating(true);
                        try
                        {
                            await PerformUpdateInstallAsync(
                                inventoryItem.FileName,
                                result.UpdateInfo,
                                manifestEntry.Provider,
                                manifestEntry.ProjectId,
                                displayName,
                                setUpdateStatus);
                            _dialogService.ShowMessage(L.T("Update Installed"),
                                L.F("'{0}' has been updated to {1}.", displayName, result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? L.T("the latest version")),
                                DialogType.Information);
                            LoadAddons();
                            _onAddonChanged();
                        }
                        catch (Exception installEx)
                        {
                            _dialogService.ShowMessage("Update Failed",
                                L.F("Could not install update for '{0}': {1}", displayName, installEx.Message),
                                DialogType.Error);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                setUpdateStatus(AddonUpdateStatus.ProviderError);
                _dialogService.ShowMessage("Update Check Failed", ex.Message, DialogType.Error);
            }
            finally
            {
                setUpdating(false);
            }
        }

        /// <summary>
        /// Downloads and installs an addon update using AddonUpdateService.ApplyUpdateAsync,
        /// then refreshes the addon list.
        /// </summary>
        private async Task PerformUpdateInstallAsync(
            string oldFileName,
            AddonUpdateInfo updateInfo,
            string provider,
            string projectId,
            string displayName,
            Action<AddonUpdateStatus> setUpdateStatus,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var checkResult = new AddonUpdateCheckResult
                {
                    IsUpdateAvailable = true,
                    LatestVersionId = updateInfo.LatestVersionId,
                    LatestVersionName = updateInfo.LatestVersionName,
                    LatestFileName = updateInfo.LatestFileName,
                    LatestDownloadUrl = updateInfo.LatestDownloadUrl,
                    ProjectTitle = updateInfo.ProjectTitle,
                    Hash = updateInfo.Hash,
                    HashType = updateInfo.HashType,
                    ReleaseType = updateInfo.ReleaseType,

                };

                await _updateService.ApplyUpdateAsync(
                    _serverDir,
                    oldFileName,
                    checkResult,
                    provider,
                    projectId,
                    _metadata.Compatibility,
                    progress,
                    cancellationToken);

                setUpdateStatus(AddonUpdateStatus.UpToDate);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                setUpdateStatus(AddonUpdateStatus.ProviderError);
                throw;
            }
        }



        // ── Update All logic ──────────────────────────────────────────────────

        private static string FormatPassiveUpdateStatus(AddonUpdateCheckResultModel result, string displayName)
        {
            return result.Status switch
            {
                AddonUpdateStatus.UnknownSource => "Manual source - update check unavailable",
                AddonUpdateStatus.UnsupportedProvider => result.Message ?? "Unsupported provider",
                AddonUpdateStatus.ProviderError => result.Message ?? "Provider error",
                AddonUpdateStatus.PossiblyIncompatible => result.Message ?? "Possibly incompatible",
                AddonUpdateStatus.UpdateAvailable => result.Message ?? L.F("Update available for {0}", displayName),
                AddonUpdateStatus.UpToDate => "Up to date",
                AddonUpdateStatus.Checking => "Checking...",
                _ => result.Message ?? "Update status unknown"
            };
        }

        private async Task<AddonUpdateCheckResultModel> CheckPassiveUpdateAsync(PluginItemViewModel plugin)
        {
            var item = new AddonInventoryItem
            {
                InstanceId = _metadata.Id,
                Kind = plugin.Kind,
                State = plugin.State,
                DisplayName = plugin.Name,
                FileName = plugin.FileName,
                RelativePath = plugin.RelativePath,
                FullPath = plugin.Path,
                LoaderType = plugin.LoaderTypeForUpdate,
                Version = plugin.Version,
                SideSupport = ModSideSupport.ServerOnly,
                SideLabel = L.T("Server-only"),
                Dependencies = Array.Empty<string>(),

            };

            AddonUpdateCheckResultModel result = await _updateCheckService.CheckAsync(_metadata, _serverDir, item);
            plugin.UpdateStatus = result.Status;
            plugin.UpdateInfo = result.UpdateInfo;
            return result;
        }

        private async Task<AddonUpdateCheckResultModel> CheckPassiveUpdateAsync(ModItemViewModel mod)
        {
            var item = new AddonInventoryItem
            {
                InstanceId = _metadata.Id,
                Kind = mod.Kind,
                State = mod.State,
                DisplayName = mod.Name,
                FileName = mod.FileName,
                RelativePath = mod.RelativePath,
                FullPath = mod.Path,
                LoaderType = mod.LoaderType,
                Version = mod.Version,
                SideSupport = mod.SideSupport,
                SideLabel = mod.SideLabel,
                Dependencies = Array.Empty<string>(),

            };

            AddonUpdateCheckResultModel result = await _updateCheckService.CheckAsync(_metadata, _serverDir, item);
            mod.UpdateStatus = result.Status;
            mod.UpdateInfo = result.UpdateInfo;
            return result;
        }

        /// <summary>
        /// Batch-checks marketplace-tracked add-ons and reports passive status only.
        /// </summary>
        public async Task UpdateAllAddonsAsync(bool? isPlugins = null, bool suppressEmptyMessage = false)
        {
            IsUpdatingAll = true;

            try
            {
                List<(string Name, object VM)> trackedItems = new();
                
                if (isPlugins == true || isPlugins == null)
                {
                    trackedItems.AddRange(Plugins.Where(p => p.ManifestEntry != null && !p.IsDisabled)
                                                 .Select(p => (Name: p.Name, VM: (object)p)));
                }
                
                if (isPlugins == false || isPlugins == null)
                {
                    trackedItems.AddRange(Mods.Where(m => m.ManifestEntry != null && !m.IsDisabled)
                                              .Select(m => (Name: m.Name, VM: (object)m)));
                }

                if (trackedItems.Count == 0)
                {
                    if (!suppressEmptyMessage)
                    {
                        _dialogService.ShowMessage(L.T("No Tracked Addons"), L.T("No addons were installed from a marketplace. Update checking is only available for marketplace-installed items."),
                            DialogType.Information);
                    }
                    return;
                }

                var checkViewModels = trackedItems.Select(item => new AddonUpdateCheckRowViewModel
                {
                    DisplayName = item.Name,
                    OriginalVM = item.VM,
                    CheckAction = async () =>
                    {
                        AddonUpdateCheckResultModel result = item.VM switch
                        {
                            PluginItemViewModel plugin => await CheckPassiveUpdateAsync(plugin),
                            ModItemViewModel mod => await CheckPassiveUpdateAsync(mod),
                            _ => new AddonUpdateCheckResultModel { Status = AddonUpdateStatus.Unknown }
                        };
                        return result.Status == AddonUpdateStatus.UpdateAvailable;
                    }
                }).ToList();

                var checkDialog = new AddonUpdateCheckDialogWindow();
                checkDialog.SetItems(checkViewModels);
                checkDialog.Owner = System.Windows.Application.Current.MainWindow;
                checkDialog.ShowDialog();

                if (checkDialog.ProceedToUpdate)
                {
                    var updatableItems = trackedItems
                        .Where(t => t.VM switch
                        {
                            PluginItemViewModel p => p.UpdateStatus == AddonUpdateStatus.UpdateAvailable && p.UpdateInfo != null && p.ManifestEntry != null,
                            ModItemViewModel m => m.UpdateStatus == AddonUpdateStatus.UpdateAvailable && m.UpdateInfo != null && m.ManifestEntry != null,
                            _ => false
                        })
                        .ToList();

                    if (updatableItems.Count > 0)
                    {
                        ShowUpdateDialog(updatableItems);
                    }
                }
                else if (!checkDialog.UpdatesFound && !checkDialog.IsCancelled)
                {
                    _dialogService.ShowMessage(L.T("Up to Date"), L.T("All checked addons are already up to date."), DialogType.Information);
                }
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Update Checks Failed", ex.Message, DialogType.Error);
            }
            finally
            {
                IsUpdatingAll = false;
            }
        }

        private void ShowUpdateDialog(List<(string Name, object VM)> updatableItems)
        {
            var rows = updatableItems.Select(t =>
            {
                return t.VM switch
                {
                    ModItemViewModel mod => new AddonUpdateRowViewModel
                    {
                        DisplayName = mod.Name,
                        InstalledVersion = mod.Version ?? "unknown",
                        LatestVersion = mod.UpdateInfo!.LatestVersionName ?? mod.UpdateInfo.LatestVersionId ?? "new version",
                        UpdateInfo = mod.UpdateInfo!,
                        OldFileName = mod.FileName,
                        Provider = mod.ManifestEntry!.Provider,
                        ProjectId = mod.ManifestEntry.ProjectId,
                        OriginalVM = mod
                    },
                    PluginItemViewModel plugin => new AddonUpdateRowViewModel
                    {
                        DisplayName = plugin.Name,
                        InstalledVersion = plugin.Version ?? "unknown",
                        LatestVersion = plugin.UpdateInfo!.LatestVersionName ?? plugin.UpdateInfo.LatestVersionId ?? "new version",
                        UpdateInfo = plugin.UpdateInfo!,
                        OldFileName = plugin.FileName,
                        Provider = plugin.ManifestEntry!.Provider,
                        ProjectId = plugin.ManifestEntry.ProjectId,
                        OriginalVM = plugin
                    },
                    _ => null!
                };
            }).Where(r => r != null).ToList();

            var dialog = new AddonUpdateDialogWindow();
            dialog.SetItems(rows);
            dialog.InstallAction = async (row, progress, ct) =>
            {
                await PerformUpdateInstallAsync(
                    row.OldFileName,
                    row.UpdateInfo,
                    row.Provider,
                    row.ProjectId,
                    row.DisplayName,
                    status =>
                    {
                        // Update the original VM's status
                        switch (row.OriginalVM)
                        {
                            case ModItemViewModel mod: mod.UpdateStatus = status; break;
                            case PluginItemViewModel plugin: plugin.UpdateStatus = status; break;
                        }
                    },
                    progress,
                    ct);
            };
            dialog.OnAllUpdatesCompleted = () =>
            {
                LoadAddons();
                _onAddonChanged();
            };

            try
            {
                var mainWindow = System.Windows.Application.Current?.MainWindow;
                if (mainWindow != null && mainWindow.IsLoaded && mainWindow.IsVisible)
                {
                    dialog.Owner = mainWindow;
                }
            }
            catch { }

            dialog.ShowDialog();
        }

        private static void SetItemIsUpdating(object vm, bool isUpdating)
        {
            if (vm is PluginItemViewModel pvm)
            {
                pvm.IsUpdating = isUpdating;
            }
            else if (vm is ModItemViewModel mvm)
            {
                mvm.IsUpdating = isUpdating;
            }
        }

        private void ClearAllItemIsUpdating(bool isPlugins)
        {
            if (isPlugins)
            {
                foreach (var p in Plugins) { p.IsUpdating = false; }
            }
            else
            {
                foreach (var m in Mods) { m.IsUpdating = false; }
            }
        }

        public static string FormatAddonUpdateWarningText(List<string> warnings)
        {
            if (warnings == null || warnings.Count == 0) return "";
            return "\n\nWarnings:\n" + string.Join("\n", warnings.Select(w => "• " + w));
        }

        public static string BuildUpdateConfirmationMessage(string displayName, string installedVersion, string latestVersion, List<string> warnings)
        {
            string warningText = FormatAddonUpdateWarningText(warnings);
            return L.F("A new version of '{0}' is available.\n\n", displayName) +
                   $"Installed: {installedVersion}\n" +
                   $"Latest: {latestVersion}\n\n" +
                   "Do you want to update now?" + warningText;
        }

        public static string BuildReinstallConfirmationMessage(string displayName, string latestVersion, List<string> warnings)
        {
            string warningText = FormatAddonUpdateWarningText(warnings);
            return L.F("'{0}' is already on the latest version ({1}).\n\n", displayName, latestVersion) +
                   "Would you like to reinstall (re-download) the current version anyway?" + warningText;
        }

        public static string BuildBatchUpdateSummaryMessage(int updateCount, int totalTrackedCount, List<(string Name, string LatestVersionName)> updates, List<string> allWarnings)
        {
            var nameList = string.Join("\n", updates.Select(u =>
                $"  • {u.Name}  →  {u.LatestVersionName}"));

            string warningText = FormatAddonUpdateWarningText(allWarnings);

            return L.F("{0} of {1} addon(s) have updates:\n\n{2}\n\nDo you want to install all updates now?", updateCount, totalTrackedCount, nameList) + warningText;
        }

        public void ApplyFiltersAndSort()
        {
            DispatchToUI(() =>
            {
                // Apply filter to plugins
                var filteredPlugins = _allPlugins.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    string query = SearchText.Trim();
                    filteredPlugins = filteredPlugins.Where(p =>
                        p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        p.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        p.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        (p.Version != null && p.Version.Contains(query, StringComparison.OrdinalIgnoreCase))
                    );
                }

                // Apply sort to plugins
                filteredPlugins = SelectedSortOption switch
                {
                    "Last Modified" => filteredPlugins.OrderByDescending(p => p.LastModified),
                    "Size" => filteredPlugins.OrderByDescending(p => p.SizeKb),
                    "Source" => filteredPlugins.OrderBy(p => p.SourceLabel).ThenBy(p => p.Name),
                    _ => filteredPlugins.OrderBy(p => p.Name)
                };

                // Apply filter to mods
                var filteredMods = _allMods.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    string query = SearchText.Trim();
                    filteredMods = filteredMods.Where(m =>
                        m.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        m.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        m.LoaderType.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        m.SourceLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        (m.Version != null && m.Version.Contains(query, StringComparison.OrdinalIgnoreCase))
                    );
                }

                // Apply sort to mods
                filteredMods = SelectedSortOption switch
                {
                    "Last Modified" => filteredMods.OrderByDescending(m => m.LastModified),
                    "Size" => filteredMods.OrderByDescending(m => m.SizeKb),
                    "Loader Type" => filteredMods.OrderBy(m => m.LoaderType).ThenBy(m => m.Name),
                    "Source" => filteredMods.OrderBy(m => m.SourceLabel).ThenBy(m => m.Name),
                    _ => filteredMods.OrderBy(m => m.Name)
                };

                // Repopulate observable collections
                Plugins.Clear();
                foreach (var p in filteredPlugins) Plugins.Add(p);

                Mods.Clear();
                foreach (var m in filteredMods) Mods.Add(m);

                // Apply filter to Bedrock Behavior Packs
                var filteredBps = _allBehaviorPacks.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    string query = SearchText.Trim();
                    filteredBps = filteredBps.Where(b =>
                        b.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        b.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        b.Uuid.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        b.Version.Contains(query, StringComparison.OrdinalIgnoreCase));
                }
                filteredBps = filteredBps
                    .OrderByDescending(b => b.IsEnabled)
                    .ThenBy(b => b.IsEnabled ? b.LoadOrder : int.MaxValue)
                    .ThenBy(b => b.Name);

                BehaviorPacks.Clear();
                foreach (var b in filteredBps) BehaviorPacks.Add(b);

                // Apply filter to Bedrock Resource Packs
                var filteredRps = _allResourcePacks.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    string query = SearchText.Trim();
                    filteredRps = filteredRps.Where(r =>
                        r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        r.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        r.Uuid.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        r.Version.Contains(query, StringComparison.OrdinalIgnoreCase));
                }
                filteredRps = filteredRps
                    .OrderByDescending(r => r.IsEnabled)
                    .ThenBy(r => r.IsEnabled ? r.LoadOrder : int.MaxValue)
                    .ThenBy(r => r.Name);

                ResourcePacks.Clear();
                foreach (var r in filteredRps) ResourcePacks.Add(r);

                OnPropertyChanged(nameof(IsServerRunning));
                OnPropertyChanged(nameof(ShowServerRunningAddonMessage));
            });
        }

        public void OpenAddonFolder(object? parameter)
        {
            try
            {
                if (parameter is BedrockPackItemViewModel pack)
                {
                    OpenFolderOrContaining(pack.DirectoryPath);
                    return;
                }

                if (parameter is PluginItemViewModel plugin)
                {
                    if (IsPocketmine)
                    {
                        OpenPocketminePluginFolder(plugin);
                        return;
                    }

                    OpenFolderOrContaining(plugin.Path);
                    return;
                }

                if (parameter is ModItemViewModel mod)
                {
                    OpenFolderOrContaining(mod.Path);
                    return;
                }

                if (parameter is string pathOrDir && !string.IsNullOrWhiteSpace(pathOrDir))
                {
                    if (IsBedrockDedicated)
                    {
                        OpenFolderOrContaining(pathOrDir);
                        return;
                    }

                    if (IsPocketmine)
                    {
                        OpenPocketminePluginFolder(pathOrDir);
                        return;
                    }

                    OpenFolderOrContaining(pathOrDir);
                    return;
                }

                // Fallback when parameter is null or empty
                if (IsBedrockDedicated)
                {
                    string bpDir = Path.Combine(_serverDir, "behavior_packs");
                    string rpDir = Path.Combine(_serverDir, "resource_packs");
                    if (IsBehaviorPacksTabSelected && Directory.Exists(bpDir))
                    {
                        OpenFolderDirect(bpDir);
                    }
                    else if (IsResourcePacksTabSelected && Directory.Exists(rpDir))
                    {
                        OpenFolderDirect(rpDir);
                    }
                    else if (Directory.Exists(_serverDir))
                    {
                        OpenFolderDirect(_serverDir);
                    }
                    return;
                }

                if (IsPocketmine)
                {
                    string pluginsDir = Path.Combine(_serverDir, "plugins");
                    if (Directory.Exists(pluginsDir))
                    {
                        OpenFolderDirect(pluginsDir);
                    }
                    else if (Directory.Exists(_serverDir))
                    {
                        OpenFolderDirect(_serverDir);
                    }
                    return;
                }

                if (Directory.Exists(_serverDir))
                {
                    OpenFolderDirect(_serverDir);
                }
            }
            catch { /* Ignore */ }
        }

        private void OpenPocketminePluginFolder(PluginItemViewModel plugin)
        {
            string pluginsDir = Path.Combine(_serverDir, "plugins");

            // 1. If plugin.Path is already an existing directory (source/folder plugin), open it directly
            if (!string.IsNullOrWhiteSpace(plugin.Path) && Directory.Exists(plugin.Path))
            {
                OpenFolderDirect(plugin.Path);
                return;
            }

            // 2. Check if a dedicated plugin data/config folder exists in plugins/
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(plugin.Name))
            {
                candidates.Add(Path.Combine(pluginsDir, plugin.Name));
                candidates.Add(Path.Combine(pluginsDir, Path.GetFileNameWithoutExtension(plugin.Name)));
            }

            if (!string.IsNullOrWhiteSpace(plugin.FileName))
                candidates.Add(Path.Combine(pluginsDir, Path.GetFileNameWithoutExtension(plugin.FileName)));

            if (plugin.ManifestEntry != null && !string.IsNullOrWhiteSpace(plugin.ManifestEntry.ProjectTitle))
                candidates.Add(Path.Combine(pluginsDir, plugin.ManifestEntry.ProjectTitle));

            foreach (var candidate in candidates)
            {
                if (Directory.Exists(candidate))
                {
                    OpenFolderDirect(candidate);
                    return;
                }
            }

            // 3. If no specific plugin folder exists, open the PocketMine plugins folder
            if (Directory.Exists(pluginsDir))
            {
                OpenFolderDirect(pluginsDir);
                return;
            }

            // 4. Fallback to server directory
            if (Directory.Exists(_serverDir))
            {
                OpenFolderDirect(_serverDir);
            }
        }

        private void OpenPocketminePluginFolder(string pathOrDir)
        {
            string pluginsDir = Path.Combine(_serverDir, "plugins");

            if (!string.IsNullOrWhiteSpace(pathOrDir) && Directory.Exists(pathOrDir))
            {
                OpenFolderDirect(pathOrDir);
                return;
            }

            if (!string.IsNullOrWhiteSpace(pathOrDir))
            {
                string nameWithoutExt = Path.GetFileNameWithoutExtension(pathOrDir);
                string candidate = Path.Combine(pluginsDir, nameWithoutExt);
                if (Directory.Exists(candidate))
                {
                    OpenFolderDirect(candidate);
                    return;
                }
            }

            if (Directory.Exists(pluginsDir))
            {
                OpenFolderDirect(pluginsDir);
                return;
            }

            if (Directory.Exists(_serverDir))
            {
                OpenFolderDirect(_serverDir);
            }
        }

        private void OpenFolderOrContaining(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                if (Directory.Exists(_serverDir)) OpenFolderDirect(_serverDir);
                return;
            }

            try
            {
                // If path is an existing directory, open the directory directly
                if (Directory.Exists(path))
                {
                    OpenFolderDirect(path);
                    return;
                }

                // If path is an existing file, select the file in explorer or open its containing folder
                if (File.Exists(path))
                {
                    if (CustomFileSelector != null)
                    {
                        CustomFileSelector(path);
                        return;
                    }

                    string dir = Path.GetDirectoryName(path) ?? "";
                    if (Directory.Exists(dir))
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"/select,\"{path}\"",
                            UseShellExecute = true
                        });
                    }
                    return;
                }

                // If path does not exist, check if its parent directory exists
                string? parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                {
                    OpenFolderDirect(parent);
                    return;
                }

                if (Directory.Exists(_serverDir))
                {
                    OpenFolderDirect(_serverDir);
                }
            }
            catch { /* Ignore */ }
        }

        private void OpenFolderDirect(string folder)
        {
            if (CustomFolderOpener != null)
            {
                CustomFolderOpener(folder);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
            catch
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{folder}\"",
                        UseShellExecute = true
                    });
                }
                catch { /* Ignore */ }
            }
        }

        private bool CanToggleAddon(object? parameter)
        {
            return parameter switch
            {
                ModItemViewModel mod => (mod.CanEnable || mod.CanDisable) && !_isRunningCheck(),
                PluginItemViewModel plugin => (plugin.CanEnable || plugin.CanDisable) && !_isRunningCheck(),
                string path => !_isRunningCheck() && !string.IsNullOrWhiteSpace(path),
                _ => false
            };
        }

        private async Task ToggleAddonStateAsync(object? parameter)
        {
            switch (parameter)
            {
                case IToggleableAddonItem item:
                    await ToggleInventoryItemAsync(item, item.Kind, item.State, item.RelativePath);
                    break;
                case string path:
                    await ToggleModActiveAsync(path);
                    break;
            }
        }

        internal async Task ToggleModActiveAsync(string? path)
        {
            if (string.IsNullOrEmpty(path)) return;

            string fullPath = Path.GetFullPath(path);
            IToggleableAddonItem? item = _allMods
                .Cast<IToggleableAddonItem>()
                .Concat(_allPlugins)
                .FirstOrDefault(m => string.Equals(Path.GetFullPath(m.Path), fullPath, StringComparison.OrdinalIgnoreCase));
            if (item != null)
            {
                await ToggleInventoryItemAsync(item, item.Kind, item.State, item.RelativePath);
            }
        }

        private async Task ToggleInventoryItemAsync(IToggleableAddonItem? targetItem, AddonKind kind, AddonState state, string relativePath)
        {
            if (_isRunningCheck())
            {
                DispatchToUI(() => targetItem?.NotifyToggleBinding());
                _dialogService.ShowMessage("Server is Running", ServerRunningAddonMessage, DialogType.Warning);
                return;
            }

            AddonToggleResult result = state == AddonState.Enabled
                ? await _toggleService.DisableAsync(_metadata, _serverDir, kind, relativePath, AddonDisabledBySource.User, "User disabled")
                : await _toggleService.EnableAsync(_metadata, _serverDir, kind, relativePath);

            if (!result.Success)
            {
                DispatchToUI(() => targetItem?.NotifyToggleBinding());
                string title = result.ErrorCode == AddonToggleErrorCodes.ServerRunning
                    ? "Server is Running"
                    : "Could Not Toggle Add-on";
                _dialogService.ShowMessage(title, result.Message ?? "The add-on could not be toggled.", DialogType.Warning);
                return;
            }

            targetItem ??= _allMods
                .Cast<IToggleableAddonItem>()
                .Concat(_allPlugins)
                .FirstOrDefault(i => i.Kind == kind && string.Equals(i.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));

            if (targetItem != null && result.UpdatedItem != null)
            {
                AddonInventoryItem updated = result.UpdatedItem;
                bool serverRunning = _isRunningCheck();
                DispatchToUI(() =>
                {
                    targetItem.ApplyToggleState(updated.State, updated.RelativePath, updated.FullPath, serverRunning);
                    CommandManager.InvalidateRequerySuggested();
                });
            }
            else
            {
                LoadAddons();
            }

            _onAddonChanged();
        }
    }

    // ── View models ───────────────────────────────────────────────────────

    internal interface IToggleableAddonItem
    {
        AddonKind Kind { get; }
        AddonState State { get; }
        string RelativePath { get; }
        string Path { get; }
        void ApplyToggleState(AddonState newState, string newRelativePath, string newFullPath, bool serverRunning);
        void NotifyToggleBinding();
    }

    public abstract class ToggleableAddonItemViewModel : Core.Mvvm.ViewModelBase, IToggleableAddonItem
    {
        private bool _isUpdating;
        private string _path = "";
        private string _relativePath = "";
        private bool _isDisabled;
        private AddonState _state = AddonState.Enabled;
        private bool _canEnable;
        private bool _canDisable;
        private AddonUpdateStatus _updateStatus = AddonUpdateStatus.Unknown;

        protected abstract string ToggleTargetNoun { get; }

        public string Name { get; set; } = "";
        public string Path
        {
            get => _path;
            set => SetProperty(ref _path, value);
        }
        public double SizeKb { get; set; }
        public DateTime LastModified { get; set; }

        /// <summary>Reference to the manifest entry for provider/project lookups.</summary>
        public AddonManifestEntry? ManifestEntry { get; set; }

        public bool IsUpdating
        {
            get => _isUpdating;
            set => SetProperty(ref _isUpdating, value);
        }

        /// <summary>True when this addon is tracked in the manifest (marketplace-installed).</summary>
        public bool IsTracked => ManifestEntry != null;

        public string FileName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string RelativePath
        {
            get => _relativePath;
            set => SetProperty(ref _relativePath, value);
        }
        public string? Version { get; set; }
        public string LoaderType { get; set; } = "Unknown";
        public string SideLabel { get; set; } = "Unknown";
        public ModSideSupport SideSupport { get; set; }
        public bool ShowSideBadge => SideSupport == ModSideSupport.ClientOnly;
        public string SourceLabel { get; set; } = "Manual";
        public ImageSource? Icon { get; set; }
        public bool IsDisabled
        {
            get => _isDisabled;
            set
            {
                if (SetProperty(ref _isDisabled, value))
                {
                    OnPropertyChanged(nameof(IsEnabled));
                    OnPropertyChanged(nameof(ToggleActionLabel));
                    OnPropertyChanged(nameof(ToggleToolTip));
                }
            }
        }
        public AddonKind Kind { get; set; }
        public AddonState State
        {
            get => _state;
            set => SetProperty(ref _state, value);
        }
        public bool IsIncompatible { get; set; }
        public string? IncompatibleBadgeLabel { get; set; }
        public string? IncompatibilityReason { get; set; }
        public bool ShowIncompatibleBadge => IsIncompatible;
        public string IncompatibleToolTip => !string.IsNullOrWhiteSpace(IncompatibleBadgeLabel) && !string.IsNullOrWhiteSpace(IncompatibilityReason)
            ? $"{IncompatibleBadgeLabel}: {IncompatibilityReason}"
            : (IncompatibilityReason ?? IncompatibleBadgeLabel ?? "Incompatible add-on");
        public AddonUpdateStatus UpdateStatus
        {
            get => _updateStatus;
            set => SetProperty(ref _updateStatus, value);
        }
        public AddonUpdateInfo? UpdateInfo { get; set; }
        public bool CanEnable
        {
            get => _canEnable;
            set
            {
                if (SetProperty(ref _canEnable, value))
                {
                    OnPropertyChanged(nameof(CanToggle));
                    OnPropertyChanged(nameof(ToggleToolTip));
                }
            }
        }
        public bool CanDisable
        {
            get => _canDisable;
            set
            {
                if (SetProperty(ref _canDisable, value))
                {
                    OnPropertyChanged(nameof(CanToggle));
                    OnPropertyChanged(nameof(ToggleToolTip));
                }
            }
        }
        public bool RequiresServerStopped { get; set; } = true;
        public bool HasVersion => !string.IsNullOrEmpty(Version);
        public string ToggleActionLabel => IsDisabled ? "Enable" : "Disable";
        public string ToggleToolTip => CanEnable || CanDisable
            ? L.F("{0} this {1}", ToggleActionLabel, ToggleTargetNoun)
            : "Stop the server before enabling or disabling mods/plugins.";
        public bool IsEnabled => !IsDisabled;
        public bool CanToggle => CanEnable || CanDisable;

        void IToggleableAddonItem.ApplyToggleState(AddonState newState, string newRelativePath, string newFullPath, bool serverRunning)
        {
            RelativePath = newRelativePath;
            Path = newFullPath;
            State = newState;
            IsDisabled = newState == AddonState.Disabled;
            CanEnable = IsDisabled && !serverRunning;
            CanDisable = !IsDisabled && !serverRunning;
        }

        void IToggleableAddonItem.NotifyToggleBinding()
        {
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(IsDisabled));
        }
    }

    public class PluginItemViewModel : ToggleableAddonItemViewModel
    {
        public PluginItemViewModel()
        {
            Kind = AddonKind.Plugin;
            LoaderType = "Plugin";
            SideLabel = L.T("Server-only");
        }

        protected override string ToggleTargetNoun => "plugin";
        public string ApiVersion { get; set; } = "";
        public bool IsMismatch { get; set; }
        public string LoaderTypeForUpdate => ApiVersion;
    }

    public class ModItemViewModel : ToggleableAddonItemViewModel
    {
        public ModItemViewModel()
        {
            Kind = AddonKind.Mod;
        }

        protected override string ToggleTargetNoun => "mod";
        /// <summary>"behavior" | "resource" for BDS; empty for Java mods.</summary>
        public string AddonType { get; set; } = "";
        public bool IsClientOnly { get; set; }
        public bool IsMetadataUnknown { get; set; }

        public Brush SideBadgeBackground
        {
            get
            {
                string hex = SideSupport switch
                {
                    ModSideSupport.ClientOnly => "#2A251D",
                    _ => "#282828"
                };
                return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            }
        }

        public Brush SideBadgeForeground
        {
            get
            {
                string hex = SideSupport switch
                {
                    ModSideSupport.ClientOnly => "#F9E2AF",
                    _ => "#A6ADC8"
                };
                return (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
            }
        }
    }

    public class BedrockPackItemViewModel : Core.Mvvm.ViewModelBase
    {
        public string Uuid { get; set; } = "";
        public string Name { get; set; } = "";

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Name) && !Name.StartsWith("pack.", StringComparison.OrdinalIgnoreCase))
                    return Name;

                if (!string.IsNullOrWhiteSpace(DirectoryPath))
                {
                    string folder = Path.GetFileName(DirectoryPath);
                    if (!string.IsNullOrWhiteSpace(folder))
                        return folder.Replace('_', ' ').Replace('-', ' ');
                }

                return !string.IsNullOrWhiteSpace(Uuid) ? Uuid : "Bedrock Pack";
            }
        }

        public string Description { get; set; } = "";
        public string CleanDescription => Description.StartsWith("pack.", StringComparison.OrdinalIgnoreCase) ? "" : Description;
        public string Version { get; set; } = "1.0.0";
        public string MinEngineVersion { get; set; } = "";
        public BedrockPackType PackType { get; set; }
        public string DirectoryPath { get; set; } = "";
        public string? IconPath { get; set; }

        private ImageSource? _icon;
        public ImageSource? Icon
        {
            get => _icon;
            set => SetProperty(ref _icon, value);
        }

        public double SizeKb { get; set; }
        public string FormattedSize => SizeKb >= 1024 ? $"{SizeKb / 1024.0:N1} MB" : $"{SizeKb:N0} KB";
        public DateTime LastModified { get; set; }

        private bool _isEnabled;
        public bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (SetProperty(ref _isEnabled, value))
                {
                    OnPropertyChanged(nameof(StatusBadgeText));
                    OnPropertyChanged(nameof(IsLoadOrderVisible));
                }
            }
        }

        internal void NotifyToggleBinding()
        {
            OnPropertyChanged(nameof(IsEnabled));
        }

        private int _loadOrder = -1;
        public int LoadOrder
        {
            get => _loadOrder;
            set
            {
                if (SetProperty(ref _loadOrder, value))
                {
                    OnPropertyChanged(nameof(LoadOrderText));
                    OnPropertyChanged(nameof(IsLoadOrderVisible));
                }
            }
        }

        public string LoadOrderText => LoadOrder > 0 ? $"#{LoadOrder}" : "";
        public bool IsLoadOrderVisible => IsEnabled && LoadOrder > 0;
        public string StatusBadgeText => IsEnabled ? "ACTIVE" : "INACTIVE";
        public string TypeBadgeText => PackType == BedrockPackType.Behavior ? "BEHAVIOR" : "RESOURCE";
        public bool HasVersion => !string.IsNullOrWhiteSpace(Version);
        public bool HasDescription => !string.IsNullOrWhiteSpace(CleanDescription);
    }
}


