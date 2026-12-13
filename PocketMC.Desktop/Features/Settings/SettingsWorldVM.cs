using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Mods;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Localization;
using PocketMC.Domain.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;

using PocketMC.Infrastructure;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Application.Services.Mods;
using System.Linq;

namespace PocketMC.Desktop.Features.Settings
{
    public readonly record struct UpdateCheckDialogOutcome(bool ProceedToUpdate, bool UpdatesFound, bool IsCancelled);

    public class SettingsWorldVM : ViewModelBase
    {
        private string _serverDir;
        private readonly WorldManager _worldManager;
        private readonly ServerConfigurationService _configService;
        private readonly InstanceMetadata _metadata;
        private readonly IDialogService _dialogService;
        private readonly IAppDispatcher _dispatcher;
        private readonly Func<bool> _isRunningCheck;
        private readonly Action _markDirty;
        private readonly ServerSettingsProfile _profile;
        private readonly SemaphoreSlim _localImportGate = new(1, 1);
        private CancellationTokenSource? _loadDataPacksCts;
        private int _loadDataPacksGeneration;

        public void UpdateServerDir(string newDir) => _serverDir = newDir;

        // Properties from ServerSettingsViewModel
        private string? _seed;
        public string? Seed { get => _seed; set { if (SetProperty(ref _seed, value)) _markDirty(); } }

        private string _spawnProtection = "16";
        public string SpawnProtection { get => _spawnProtection; set { if (SetProperty(ref _spawnProtection, value)) _markDirty(); } }

        private string _maxPlayers = "20";
        public string MaxPlayers { get => _maxPlayers; set { if (SetProperty(ref _maxPlayers, value)) _markDirty(); } }

        private string _levelType = "minecraft:normal";
        public string LevelType { get => _levelType; set { if (SetProperty(ref _levelType, value)) _markDirty(); } }
        public string[] LevelTypes { get; }

        private string _gamemode = "survival";
        public string Gamemode { get => _gamemode; set { if (SetProperty(ref _gamemode, value)) _markDirty(); } }
        public string[] Gamemodes { get; }

        private string _difficulty = "easy";
        public string Difficulty { get => _difficulty; set { if (SetProperty(ref _difficulty, value)) _markDirty(); } }
        public string[] Difficulties { get; }

        private bool _pvp = true;
        public bool Pvp { get => _pvp; set { if (SetProperty(ref _pvp, value)) _markDirty(); } }

        private bool _whiteList = false;
        public bool WhiteList { get => _whiteList; set { if (SetProperty(ref _whiteList, value)) _markDirty(); } }

        private bool _onlineMode = true;
        public bool OnlineMode { get => _onlineMode; set { if (SetProperty(ref _onlineMode, value)) _markDirty(); } }

        private bool _allowCommandBlock = false;
        public bool AllowCommandBlock { get => _allowCommandBlock; set { if (SetProperty(ref _allowCommandBlock, value)) _markDirty(); } }

        private bool _allowFlight = false;
        public bool AllowFlight { get => _allowFlight; set { if (SetProperty(ref _allowFlight, value)) _markDirty(); } }

        private bool _allowNether = true;
        public bool AllowNether { get => _allowNether; set { if (SetProperty(ref _allowNether, value)) _markDirty(); } }

        private int _viewDistance = 10;
        public int ViewDistance
        {
            get => _viewDistance;
            set { if (SetProperty(ref _viewDistance, Math.Clamp(value, 2, 64))) _markDirty(); }
        }

        private int _simulationDistance = 10;
        public int SimulationDistance
        {
            get => _simulationDistance;
            set { if (SetProperty(ref _simulationDistance, Math.Clamp(value, 2, 64))) _markDirty(); }
        }

        // Existing World logic
        private string _worldStatusText = L.T("Checking world...");
        public string WorldStatusText { get => _worldStatusText; set => SetProperty(ref _worldStatusText, value); }

        private string _worldSizeText = "";
        public string WorldSizeText { get => _worldSizeText; set => SetProperty(ref _worldSizeText, value); }

        /// <summary>
        /// Dynamic button label: includes .mcworld for Bedrock engines.
        /// </summary>
        public string ImportWorldButtonText => _profile.SupportsBedrockWorlds
            ? "Import World (ZIP / .mcworld)"
            : "Import World (ZIP)";

        public ICommand UploadWorldCommand { get; }
        public ICommand DeleteWorldCommand { get; }
        public ICommand BrowseMapsCommand { get; }
        public ICommand BrowseDataPacksCommand { get; }
        public ICommand ImportLocalDataPackCommand { get; }
        public ICommand UpdateAllDataPacksCommand { get; }
        public ICommand BrowseResourcePacksCommand { get; }
        public ICommand ImportLocalResourcePackCommand { get; }
        public ICommand ToggleResourcePackCommand { get; }
        public ICommand CheckResourcePackUpdateCommand { get; }

        private bool _autoUpdateResourcePack;
        public bool AutoUpdateResourcePack
        {
            get => _autoUpdateResourcePack;
            set
            {
                if (SetProperty(ref _autoUpdateResourcePack, value))
                {
                    _markDirty();
                }
            }
        }

        private bool _autoUpdateDataPacks;
        public bool AutoUpdateDataPacks
        {
            get => _autoUpdateDataPacks;
            set
            {
                if (SetProperty(ref _autoUpdateDataPacks, value))
                {
                    _markDirty();
                }
            }
        }

        private bool _isUpdatingAllDataPacks;
        public bool IsUpdatingAllDataPacks
        {
            get => _isUpdatingAllDataPacks;
            set
            {
                if (SetProperty(ref _isUpdatingAllDataPacks, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        internal Func<IReadOnlyList<AddonUpdateCheckRowViewModel>, Task<UpdateCheckDialogOutcome>>? CustomUpdateCheckDialogRunner { get; set; }
        internal Func<IReadOnlyList<AddonUpdateRowViewModel>, Func<AddonUpdateRowViewModel, IProgress<DownloadProgress>, CancellationToken, Task>, Task<bool>>? CustomBatchUpdateDialogRunner { get; set; }

        private readonly IAppNavigationService _navigationService;
        private readonly IServiceProvider _serviceProvider;
        private readonly string _mcVersion;
        private readonly Action<string, string>? _syncAdvancedProperty;
        private readonly Action? _onAddonDependenciesInstalled;

        public SettingsWorldVM(
            string serverDir,
            WorldManager worldManager,
            ServerConfigurationService configService,
            InstanceMetadata metadata,
            IDialogService dialogService,
            IAppDispatcher dispatcher,
            IAppNavigationService navigationService,
            IServiceProvider serviceProvider,
            string mcVersion,
            ServerSettingsProfile profile,
            Func<bool> isRunningCheck,
            Action markDirty,
            Action<string, string>? syncAdvancedProperty = null,
            Action? onAddonDependenciesInstalled = null)
        {
            _syncAdvancedProperty = syncAdvancedProperty;
            _onAddonDependenciesInstalled = onAddonDependenciesInstalled;
            _serverDir = serverDir;
            _worldManager = worldManager;
            _configService = configService;
            _metadata = metadata;
            _dialogService = dialogService;
            _dispatcher = dispatcher;
            _navigationService = navigationService;
            _serviceProvider = serviceProvider;
            _mcVersion = mcVersion;
            _profile = profile;
            _isRunningCheck = isRunningCheck;
            _markDirty = markDirty;
            LevelTypes = profile.LevelTypes;
            Gamemodes = profile.Gamemodes;
            Difficulties = profile.Difficulties;

            UploadWorldCommand = new RelayCommand(async _ => await UploadWorldAsync(), _ => !_isRunningCheck());
            DeleteWorldCommand = new RelayCommand(async _ => await DeleteWorldAsync(), _ => !_isRunningCheck());
            BrowseMapsCommand = new RelayCommand(_ => BrowseMaps());
            BrowseDataPacksCommand = new RelayCommand(_ => BrowseDataPacks());
            ImportLocalDataPackCommand = new RelayCommand(async _ => await ImportLocalDataPacksAsync());
            UpdateAllDataPacksCommand = new RelayCommand(
                async _ => await UpdateAllDataPacksAsync(),
                _ => !_isUpdatingAllDataPacks && DataPacks.Any(d => d.IsTracked));
            BrowseResourcePacksCommand = new RelayCommand(_ => BrowseResourcePacks());
            ImportLocalResourcePackCommand = new RelayCommand(async _ => await ImportLocalResourcePackAsync());
            ToggleResourcePackCommand = new RelayCommand(async _ => await ToggleResourcePackAsync());
            CheckResourcePackUpdateCommand = new RelayCommand(
                async _ => await CheckResourcePackUpdateAsync(),
                _ => HasResourcePack && IsResourcePackEnabled && !_isUpdatingResourcePack);
            ClearResourcePackCommand = new RelayCommand(async _ => await DeleteResourcePackAsync(), _ => HasResourcePack);
        }

        /// <summary>
        /// Resolves the correct world directory path for the current engine family.
        /// </summary>
        private string ResolveWorldDir()
        {
            return WorldPathResolver.Resolve(_serverDir, _metadata, _configService);
        }

        public void LoadWorldState()
        {
            var worldDir = ResolveWorldDir();
            if (Directory.Exists(worldDir))
            {
                WorldStatusText = L.T("✅ World folder exists");
                WorldSizeText = $"Size: {PocketMC.Domain.Storage.FileUtils.GetDirectorySizeMb(worldDir)} MB";
            }
            else
            {
                WorldStatusText = L.T("No world folder found (will be generated)");
                WorldSizeText = "";
            }

            if (_profile.IsJava)
            {
                _ = LoadDataPacksAsync();
            }
        }

        private async Task UploadWorldAsync()
        {
            string filter = _profile.SupportsBedrockWorlds
                ? "World Files (*.zip;*.mcworld)|*.zip;*.mcworld"
                : "ZIP Files (*.zip)|*.zip";

            var file = await _dialogService.OpenFileDialogAsync("Select World Archive", filter);
            if (!string.IsNullOrEmpty(file))
            {
                try
                {
                    string targetWorldPath = ResolveWorldDir();
                    string fileName = Path.GetFileName(file);

                    await _dialogService.ShowProgressDialogAsync(
                        "Importing World",
                        L.F("Importing {0}...", fileName),
                        async (progress) =>
                        {
                            await _worldManager.ImportWorldZipAsync(
                                file,
                                targetWorldPath,
                                (pct, msg) => progress.Report(new ProgressDialogUpdate
                                {
                                    Percentage = pct,
                                    Message = msg
                                }));
                        });

                    LoadWorldState();
                    _dialogService.ShowMessage("World Imported", L.F("Successfully imported '{0}' into your world folder.", fileName), DialogType.Information);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage("Import Failed", ex.Message, DialogType.Error);
                }
            }
        }

        private async Task DeleteWorldAsync()
        {
            var worldDir = ResolveWorldDir();
            if (!Directory.Exists(worldDir)) return;
            if (await _dialogService.ShowDialogAsync("Confirm", "Delete current world? Cannot be undone.", DialogType.Warning) == DialogResult.Yes)
            {
                try { await PocketMC.Domain.Storage.FileUtils.CleanDirectoryAsync(worldDir); LoadWorldState(); }
                catch (Exception ex) { _dialogService.ShowMessage("Error", ex.Message, DialogType.Error); }
            }
        }

        private void BrowseDataPacks()
        {
            HashSet<string> installed = _dataPacks.InstalledKeys(_serverDir, ResolveWorldDir());
            var page = ActivatorUtilities.CreateInstance<MapBrowserPage>(_serviceProvider, _mcVersion, MarketplacePackKind.DataPack, _metadata.ServerType,
                new Func<string, string, bool>((provider, id) => installed.Contains($"{provider}:{id}")));
            page.OnDataPackInstallRequested = async (provider, projectId) =>
            {
                bool ok = await InstallDataPackWithDependenciesAsync(provider, projectId);
                if (ok)
                {
                    installed = _dataPacks.InstalledKeys(_serverDir, ResolveWorldDir());
                }
                return ok;
            };
            _navigationService.NavigateToDetailPage(page, L.T("Data Packs"), DetailRouteKind.PluginBrowser, DetailBackNavigation.PreviousDetail);
        }

        private async Task<bool> InstallDataPackWithDependenciesAsync(string provider, string projectId)
        {
            try
            {
                if (_isRunningCheck())
                {
                    throw new InvalidOperationException(L.T("Stop the server before changing data packs."));
                }

                string worldDir = ResolveWorldDir();
                var resolved = await _dataPacks.ResolveDependenciesAsync(
                    _serverDir,
                    worldDir,
                    provider,
                    projectId,
                    _mcVersion,
                    ActiveResourcePackUrl,
                    _metadata.Compatibility);

                var rootResolved = resolved.FirstOrDefault();
                if (rootResolved == null || string.IsNullOrEmpty(rootResolved.DownloadUrl) || !string.IsNullOrEmpty(rootResolved.Error))
                {
                    string details = rootResolved?.Error ?? L.T("No compatible data pack version was found.");
                    string mcMessage = string.IsNullOrEmpty(_mcVersion) || _mcVersion == "*"
                        ? string.Empty
                        : L.F(" for Minecraft {0}", _mcVersion);
                    PocketMC.Desktop.Infrastructure.AppDialog.ShowError(
                        L.T("No compatible version found"),
                        L.F("PocketMC could not find a compatible data pack version{0}.{1}{2}Details: {3}",
                            mcMessage, Environment.NewLine, Environment.NewLine, details));
                    return false;
                }

                return await InstallResolvedItemsWithDialogsAsync(resolved, worldDir, reloadOnComplete: true);
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage(L.T("Install Failed"), ex.Message, DialogType.Error);
                return false;
            }
        }

        private Task<bool> InstallResolvedItemsWithDialogsAsync(
            IReadOnlyList<ResolvedDependency> resolved,
            string worldDir,
            bool reloadOnComplete = true)
        {
            var confVm = new DependencyConfirmationViewModel(resolved);
            var confWindow = new DependencyConfirmationWindow(confVm)
            {
                Owner = GetActiveOwnerWindow()
            };
            if (confWindow.ShowDialogWithResult() != true)
            {
                return Task.FromResult(false);
            }

            var itemsToInstall = resolved
                .Where(d => d.IsSelected)
                .Select(item => new AddonInstallRowViewModel { ResolvedItem = item })
                .ToList();

            if (itemsToInstall.Count == 0)
            {
                return Task.FromResult(false);
            }

            bool installedAddonDependencies = false;
            bool installedDataPacks = false;
            var installDialog = new AddonInstallDialogWindow
            {
                Title = L.T("Installing Data Packs"),
                SummaryText = L.T("Please wait while the selected items are being installed."),
                CompletionItemLabel = L.T("item(s)"),
                Owner = GetActiveOwnerWindow()
            };
            installDialog.SetItems(itemsToInstall);
            installDialog.InstallAction = async (row, progress, ct) =>
            {
                var item = row.ResolvedItem;
                if (string.Equals(item.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase))
                {
                    await _dispatcher.InvokeAsync(async () => await ApplyResourcePackSelectionAsync(new ResourcePackSelection(
                        DownloadUrl: item.DownloadUrl,
                        Sha1Hash: item.Sha1Hash ?? string.Empty,
                        FileName: item.FileName,
                        DisplayName: !string.IsNullOrWhiteSpace(item.ProjectTitle) ? item.ProjectTitle : item.FileName,
                        Provider: item.Provider,
                        ProjectId: item.ProjectId,
                        VersionId: item.VersionId,
                        VersionName: item.VersionName,
                        MinecraftVersion: _mcVersion == "*" ? null : _mcVersion,
                        IconUrl: item.IconUrl)));
                    progress.Report(new DownloadProgress { BytesRead = 100, TotalBytes = 100 });
                    return;
                }

                if (string.Equals(item.ProjectType, "mod", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.ProjectType, "plugin", StringComparison.OrdinalIgnoreCase))
                {
                    await _dataPacks.InstallModOrPluginDependencyAsync(
                        _serverDir,
                        item,
                        _metadata.Compatibility,
                        _mcVersion,
                        progress,
                        ct);
                    Volatile.Write(ref installedAddonDependencies, true);
                    return;
                }

                await _dataPacks.InstallResolvedDependencyAsync(_serverDir, worldDir, item, _mcVersion, progress, ct);
                Volatile.Write(ref installedDataPacks, true);
            };
            installDialog.OnAllInstallsCompleted = () =>
            {
                if (reloadOnComplete && (Volatile.Read(ref installedDataPacks) || installDialog.AnyInstalled))
                {
                    _ = _dispatcher.InvokeAsync(LoadDataPacksAsync);
                }
                if (Volatile.Read(ref installedAddonDependencies))
                {
                    _onAddonDependenciesInstalled?.Invoke();
                }
            };
            installDialog.ShowDialog();
            return Task.FromResult(installDialog.AnyInstalled);
        }

        private static System.Windows.Window? GetActiveOwnerWindow()
        {
            var win = System.Windows.Application.Current?.MainWindow;
            return win != null && win.IsLoaded && win.IsVisible && System.Windows.PresentationSource.FromVisual(win) != null
                ? win
                : null;
        }

        private void BrowseResourcePacks()
        {
            var page = ActivatorUtilities.CreateInstance<MapBrowserPage>(_serviceProvider, _mcVersion, MarketplacePackKind.ResourcePack, _metadata.ServerType,
                new Func<string, string, bool>((provider, id) =>
                    HasResourcePack &&
                    ((!string.IsNullOrWhiteSpace(_resourcePackState?.Provider) &&
                      _resourcePackState.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(_resourcePackState.ProjectId, id, StringComparison.OrdinalIgnoreCase)) ||
                     (provider == "Modrinth" && ResourcePackText.Contains($"/data/{id}/", StringComparison.OrdinalIgnoreCase)))));
            ResourcePackSelection? pendingMetadata = null;
            page.OnResourcePackMetadataSelected += selection => pendingMetadata = selection;
            page.OnResourcePackSelected += async (url, sha1) =>
            {
                try
                {
                    if (_isRunningCheck()) throw new InvalidOperationException(L.T("Stop the server before changing its resource pack."));
                    var selection = pendingMetadata ?? new ResourcePackSelection(
                        DownloadUrl: url,
                        Sha1Hash: sha1 ?? "",
                        FileName: ExtractResourcePackFileName(url),
                        DisplayName: Path.GetFileNameWithoutExtension(ExtractResourcePackFileName(url)));
                    // Java servers push a resource pack to players by URL, so we point server.properties at it.
                    await ApplyResourcePackSelectionAsync(selection);
                    _dialogService.ShowMessage(L.T("Resource Pack Set"), L.T("server.properties now points at this resource pack. Start the server to apply it."), DialogType.Information);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage(L.T("Install Failed"), ex.Message, DialogType.Error);
                }
            };
            _navigationService.NavigateToDetailPage(page, L.T("Resource Packs"), DetailRouteKind.PluginBrowser, DetailBackNavigation.PreviousDetail);
        }

        private async Task ImportLocalResourcePackAsync()
        {
            if (_localImportGate.CurrentCount == 0)
            {
                return;
            }

            string? file = await _dialogService.OpenFileDialogAsync(
                L.T("Select Resource Pack"),
                "Resource Pack Archives (*.zip)|*.zip");
            if (string.IsNullOrWhiteSpace(file))
            {
                return;
            }

            await ImportLocalResourcePackFileAsync(file);
        }

        internal async Task ImportLocalResourcePackFileAsync(string filePath, ModrinthService? modrinthOverride = null)
        {
            if (!await _localImportGate.WaitAsync(0))
            {
                return;
            }

            try
            {
                if (_isRunningCheck())
                {
                    _dialogService.ShowMessage(
                        L.T("Server is Running"),
                        L.T("Stop the server before changing its resource pack."),
                        DialogType.Warning);
                    return;
                }

                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                {
                    return;
                }

                string safeName = Path.GetFileName(filePath);
                if (!safeName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    _dialogService.ShowMessage(
                        L.T("Invalid Resource Pack"),
                        L.F("The file '{0}' is not a valid .zip resource pack archive.", safeName),
                        DialogType.Warning);
                    return;
                }

                var modrinth = modrinthOverride ?? _serviceProvider.GetService<ModrinthService>();
                LocalResourcePackLookupResult lookup = null!;

                await _dialogService.ShowProgressDialogAsync(
                    L.T("Importing Resource Pack"),
                    L.F("Identifying {0}...", safeName),
                    async (IProgress<ProgressDialogUpdate> progress) =>
                    {
                        progress.Report(new ProgressDialogUpdate
                        {
                            Percentage = 20.0,
                            Message = L.F("Validating and hashing {0}...", safeName)
                        });
                        lookup = await _resourcePackService.InspectLocalArchiveAsync(filePath, modrinth, _mcVersion);
                        progress.Report(new ProgressDialogUpdate
                        {
                            Percentage = 100.0,
                            Message = L.T("Finalizing lookup...")
                        });
                    });

                if (!lookup.LocalMetadata.IsArchiveValid)
                {
                    _dialogService.ShowMessage(
                        L.T("Corrupt Resource Pack"),
                        L.F("The file '{0}' appears to be corrupt or is not a valid .zip archive.", safeName),
                        DialogType.Error);
                    return;
                }

                if (!lookup.LocalMetadata.HasRootPackMcmeta)
                {
                    string body = lookup.LocalMetadata.HasNestedPackMcmeta
                        ? L.F("'{0}' appears to wrap the pack inside a nested subfolder (pack.mcmeta is not at archive root).", safeName)
                        : L.F("'{0}' does not contain a valid pack.mcmeta at its root.", safeName);
                    var proceedMissing = await _dialogService.ShowDialogAsync(
                        L.T("Missing pack.mcmeta"),
                        $"{body}\n\n{L.T("Continue checking Modrinth anyway?")}",
                        DialogType.Warning);
                    if (proceedMissing != DialogResult.Yes)
                    {
                        return;
                    }
                }
                else if (lookup.LocalMetadata.HasDataDirectory && !lookup.LocalMetadata.HasAssetsDirectory)
                {
                    _dialogService.ShowMessage(
                        L.T("Wrong Pack Type"),
                        L.F("'{0}' looks like a Data Pack (contains 'data/' without 'assets/'). Import Data Packs under World & Data Packs instead.", safeName),
                        DialogType.Warning);
                    return;
                }

                if (lookup.MatchedSelection == null)
                {
                    _dialogService.ShowMessage(
                        L.T("Could Not Identify on Modrinth"),
                        L.F("'{0}' was not found in the Modrinth database by SHA-1 hash.\n\nBecause Minecraft Java Edition requires a public HTTP/HTTPS download URL in server.properties, unindexed local .zip packs cannot be served from disk. Use 'Browse Resource Packs' (Modrinth / CurseForge) instead.", safeName),
                        DialogType.Information);
                    return;
                }

                if (HasResourcePack)
                {
                    var replaceRes = await _dialogService.ShowDialogAsync(
                        L.T("Replace Resource Pack?"),
                        L.F("The server already has resource pack '{0}' configured.\n\nReplace it with '{1}'?", ResourcePackTitle, lookup.MatchedSelection.DisplayName),
                        DialogType.Warning);
                    if (replaceRes != DialogResult.Yes)
                    {
                        return;
                    }
                }

                await ApplyResourcePackSelectionAsync(lookup.MatchedSelection);
                _dialogService.ShowMessage(
                    L.T("Resource Pack Matched"),
                    L.F("'{0}' matched on Modrinth and is now configured in server.properties.", lookup.MatchedSelection.DisplayName),
                    DialogType.Information);
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage(L.T("Import Failed"), ex.Message, DialogType.Error);
            }
            finally
            {
                _localImportGate.Release();
            }
        }

        // ---- World & Files sub-tabs (Java: World & Files vs Data Packs) ----
        private int _selectedWorldTab = 0;
        public bool IsWorldTabSelected
        {
            get => _selectedWorldTab == 0;
            set
            {
                if (value && _selectedWorldTab != 0)
                {
                    _selectedWorldTab = 0;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsDataPacksTabSelected));
                }
            }
        }

        public bool IsDataPacksTabSelected
        {
            get => _selectedWorldTab == 1;
            set
            {
                if (value && _selectedWorldTab != 1)
                {
                    _selectedWorldTab = 1;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsWorldTabSelected));
                }
            }
        }

        // ---- Installed pack management ----
        private readonly List<DataPackItemViewModel> _allDataPacks = new();
        public ObservableCollection<DataPackItemViewModel> DataPacks { get; } = new();
        public ICommand ClearResourcePackCommand { get; private set; } = null!;

        private string _dataPackSearchText = "";
        public string DataPackSearchText
        {
            get => _dataPackSearchText;
            set
            {
                if (SetProperty(ref _dataPackSearchText, value))
                {
                    ApplyDataPackFilter();
                }
            }
        }

        public IReadOnlyList<string> DataPackSortOptions { get; } = new[]
        {
            "Name",
            "Last Modified",
            "Size",
            "Source"
        };

        private string _selectedDataPackSortOption = "Name";
        public string SelectedDataPackSortOption
        {
            get => _selectedDataPackSortOption;
            set
            {
                if (SetProperty(ref _selectedDataPackSortOption, value))
                {
                    ApplyDataPackFilter();
                }
            }
        }

        public bool IsServerRunning => _isRunningCheck();
        public bool ShowServerRunningDataPackMessage => IsServerRunning && _allDataPacks.Count > 0;
        public string ServerRunningDataPackMessage => L.T("Stop the server before enabling or disabling data packs.");

        public void RefreshRunningState()
        {
            bool running = _isRunningCheck();
            foreach (var pack in _allDataPacks)
            {
                pack.CanToggle = !running;
            }

            OnPropertyChanged(nameof(IsServerRunning));
            OnPropertyChanged(nameof(ShowServerRunningDataPackMessage));
            OnPropertyChanged(nameof(CanToggleResourcePack));
            OnPropertyChanged(nameof(ResourcePackToggleToolTip));
        }

        private ServerResourcePackService? _cachedResourcePackService;
        private ServerResourcePackService _resourcePackService =>
            _cachedResourcePackService ??= _serviceProvider.GetService<ServerResourcePackService>()
                ?? new ServerResourcePackService(_serviceProvider.GetServices<IAddonProvider>());

        private DataPackInstallService _dataPacks => _serviceProvider.GetRequiredService<DataPackInstallService>();
        private string PropertiesPath => Path.Combine(_serverDir, "server.properties");

        private ServerResourcePackState? _resourcePackState;
        private System.Windows.Media.ImageSource? _resourcePackIcon;
        private bool _requireResourcePack;
        private bool _isUpdatingResourcePack;
        private AddonUpdateStatus _resourcePackUpdateStatus = AddonUpdateStatus.Unknown;

        public string ResourcePackText => _resourcePackState?.DownloadUrl ?? "";
        public string ActiveResourcePackUrl => _resourcePackState is { IsEnabled: true } ? _resourcePackState.DownloadUrl : "";
        public bool HasResourcePack => _resourcePackState != null && !string.IsNullOrWhiteSpace(_resourcePackState.DownloadUrl);
        public bool IsResourcePackEnabled => _resourcePackState?.IsEnabled == true;
        public bool IsResourcePackDisabled => HasResourcePack && !IsResourcePackEnabled;
        public bool CanToggleResourcePack => HasResourcePack && !_isRunningCheck();
        public string ResourcePackToggleToolTip => CanToggleResourcePack
            ? L.F("{0} this resource pack", IsResourcePackEnabled ? L.T("Disable") : L.T("Enable"))
            : L.T("Stop the server before enabling or disabling the resource pack.");

        /// <summary>The pack's file name (it carries the version), taken from the end of the URL.</summary>
        public string ResourcePackName => !string.IsNullOrWhiteSpace(_resourcePackState?.FileName)
            ? _resourcePackState!.FileName
            : ExtractResourcePackFileName(ResourcePackText);

        public string ResourcePackTitle => !string.IsNullOrWhiteSpace(_resourcePackState?.DisplayName)
            ? _resourcePackState!.DisplayName
            : Path.GetFileNameWithoutExtension(ResourcePackName);

        public string? ResourcePackVersion => _resourcePackState?.VersionName;
        public bool HasResourcePackVersion => !string.IsNullOrWhiteSpace(ResourcePackVersion);
        public string? ResourcePackMcVersion => _resourcePackState?.MinecraftVersion;
        public bool HasResourcePackMcVersion => !string.IsNullOrWhiteSpace(ResourcePackMcVersion);
        public string ResourcePackSourceLabel => !string.IsNullOrWhiteSpace(_resourcePackState?.Provider)
            ? _resourcePackState!.Provider!
            : L.T("Custom URL");
        public bool HasResourcePackIcon => _resourcePackIcon != null;

        public System.Windows.Media.ImageSource? ResourcePackIcon
        {
            get => _resourcePackIcon;
            private set
            {
                if (SetProperty(ref _resourcePackIcon, value))
                {
                    OnPropertyChanged(nameof(HasResourcePackIcon));
                }
            }
        }

        public bool RequireResourcePack
        {
            get => _requireResourcePack;
            set
            {
                if (SetProperty(ref _requireResourcePack, value))
                {
                    WriteRequireResourcePackProperty(value);
                }
            }
        }

        public bool IsUpdatingResourcePack
        {
            get => _isUpdatingResourcePack;
            private set
            {
                if (SetProperty(ref _isUpdatingResourcePack, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool HasDataPacks => DataPacks.Count > 0;

        private static string ExtractResourcePackFileName(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri)
                ? Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath))
                : url;

        private void WriteRequireResourcePackProperty(bool required)
        {
            try
            {
                var props = ServerPropertiesParser.Read(PropertiesPath);
                string val = required ? "true" : "false";
                props["require-resource-pack"] = val;
                ServerPropertiesParser.Write(PropertiesPath, props);
                _syncAdvancedProperty?.Invoke("require-resource-pack", val);
            }
            catch
            {
                // Ignore transient write failures while editing properties.
            }
        }

        internal async Task ApplyResourcePackSelectionAsync(ResourcePackSelection selection)
        {
            var state = await _resourcePackService.ApplySelectionAsync(_serverDir, selection, enabled: true, _syncAdvancedProperty);
            SetResourcePackState(state);
            QueueResourcePackIconLoad(state.IconUrl);
        }

        private void SetResourcePackState(ServerResourcePackState? state)
        {
            _resourcePackState = state;
            if (state == null || string.IsNullOrWhiteSpace(state.IconUrl))
            {
                ResourcePackIcon = null;
            }
            NotifyResourcePackPropertiesChanged();
        }

        private void NotifyResourcePackPropertiesChanged()
        {
            OnPropertyChanged(nameof(ResourcePackText));
            OnPropertyChanged(nameof(ActiveResourcePackUrl));
            OnPropertyChanged(nameof(HasResourcePack));
            OnPropertyChanged(nameof(IsResourcePackEnabled));
            OnPropertyChanged(nameof(IsResourcePackDisabled));
            OnPropertyChanged(nameof(CanToggleResourcePack));
            OnPropertyChanged(nameof(ResourcePackToggleToolTip));
            OnPropertyChanged(nameof(ResourcePackName));
            OnPropertyChanged(nameof(ResourcePackTitle));
            OnPropertyChanged(nameof(ResourcePackVersion));
            OnPropertyChanged(nameof(HasResourcePackVersion));
            OnPropertyChanged(nameof(ResourcePackMcVersion));
            OnPropertyChanged(nameof(HasResourcePackMcVersion));
            OnPropertyChanged(nameof(ResourcePackSourceLabel));
            CommandManager.InvalidateRequerySuggested();
        }

        private void QueueResourcePackIconLoad(string? iconUrl)
        {
            if (string.IsNullOrWhiteSpace(iconUrl))
            {
                ResourcePackIcon = null;
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var remoteIcon = await AddonIconService.GetCachedRemoteIconAsync(iconUrl);
                    if (remoteIcon != null)
                    {
                        await _dispatcher.InvokeAsync(() =>
                        {
                            if (string.Equals(_resourcePackState?.IconUrl, iconUrl, StringComparison.OrdinalIgnoreCase))
                            {
                                ResourcePackIcon = remoteIcon;
                            }
                        });
                    }
                }
                catch
                {
                    // Ignore icon loading failures or shutdown cancellation.
                }
            });
        }

        public void LoadResourcePack()
        {
            var props = ServerPropertiesParser.Read(PropertiesPath);
            bool required = props.TryGetValue("require-resource-pack", out var reqRaw) &&
                            bool.TryParse(reqRaw?.Trim(), out bool parsedReq) && parsedReq;
            if (_requireResourcePack != required)
            {
                _requireResourcePack = required;
                OnPropertyChanged(nameof(RequireResourcePack));
            }

            var state = _resourcePackService.LoadState(_serverDir);
            SetResourcePackState(state);
            QueueResourcePackIconLoad(state?.IconUrl);

            if (state != null && (!state.IsTracked || string.IsNullOrWhiteSpace(state.IconUrl) || string.IsNullOrWhiteSpace(state.VersionName)))
            {
                _ = EnrichResourcePackInBackgroundAsync();
            }
        }

        private async Task EnrichResourcePackInBackgroundAsync()
        {
            try
            {
                var (enriched, updated) = await _resourcePackService.EnrichIfNeededAsync(_serverDir);
                if (enriched && updated != null)
                {
                    await _dispatcher.InvokeAsync(() =>
                    {
                        SetResourcePackState(updated);
                        QueueResourcePackIconLoad(updated.IconUrl);
                    });
                }
            }
            catch
            {
                // Best-effort offline/rate-limit safe enrichment.
            }
        }

        internal async Task ToggleResourcePackAsync()
        {
            if (_resourcePackState == null) return;
            try
            {
                if (_isRunningCheck())
                    throw new InvalidOperationException(L.T("Stop the server before enabling or disabling the resource pack."));

                bool targetEnabled = !_resourcePackState.IsEnabled;
                var updated = await _resourcePackService.SetEnabledAsync(_serverDir, targetEnabled, _syncAdvancedProperty);
                SetResourcePackState(updated);
            }
            catch (Exception ex)
            {
                OnPropertyChanged(nameof(IsResourcePackEnabled));
                OnPropertyChanged(nameof(IsResourcePackDisabled));
                _dialogService.ShowMessage(L.T("Error"), ex.Message, DialogType.Error);
            }
        }

        internal async Task DeleteResourcePackAsync()
        {
            if (_resourcePackState == null) return;
            if (await _dialogService.ShowDialogAsync(
                    L.T("Confirm Delete"),
                    L.F("Remove server resource pack '{0}'?\n\nPlayers will no longer receive this resource pack when joining.", ResourcePackTitle),
                    DialogType.Warning) != DialogResult.Yes)
            {
                return;
            }

            try
            {
                if (_isRunningCheck())
                    throw new InvalidOperationException(L.T("Stop the server before changing its resource pack."));

                await _resourcePackService.RemoveAsync(_serverDir, _syncAdvancedProperty);
                SetResourcePackState(null);
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage(L.T("Error"), ex.Message, DialogType.Error);
            }
        }

        internal async Task CheckResourcePackUpdateAsync()
        {
            if (_resourcePackState == null || IsUpdatingResourcePack || !IsResourcePackEnabled) return;
            IsUpdatingResourcePack = true;

            try
            {
                AddonUpdateCheckResultModel result = null!;
                var checkRow = new AddonUpdateCheckRowViewModel
                {
                    DisplayName = ResourcePackTitle,
                    OriginalVM = _resourcePackState,
                    CheckAction = async () =>
                    {
                        result = await _resourcePackService.CheckUpdateDetailedAsync(_serverDir, _mcVersion);
                        _resourcePackUpdateStatus = result.Status;
                        return result.Status == AddonUpdateStatus.UpdateAvailable;
                    }
                };

                var checkOutcome = await RunUpdateCheckDialogAsync(new[] { checkRow });
                if (!checkOutcome.ProceedToUpdate)
                {
                    if (!checkOutcome.UpdatesFound && !checkOutcome.IsCancelled)
                    {
                        if (result?.Status == AddonUpdateStatus.UnknownSource)
                        {
                            _dialogService.ShowMessage(
                                L.T("Update Check Unavailable"),
                                result.Message ?? L.T("This resource pack was configured from a custom URL and cannot be checked on a marketplace."),
                                DialogType.Information);
                        }
                        else if (result?.Status == AddonUpdateStatus.ProviderError)
                        {
                            _dialogService.ShowMessage(
                                L.T("Update Check Failed"),
                                result.Message ?? L.T("The provider could not be reached for this update check."),
                                DialogType.Error);
                        }
                        else
                        {
                            _dialogService.ShowMessage(
                                L.T("Up to Date"),
                                L.F("{0} is already up to date.", ResourcePackTitle),
                                DialogType.Information);
                        }
                    }
                    return;
                }

                if (result?.Status == AddonUpdateStatus.UpdateAvailable && result.UpdateInfo != null)
                {
                    string latestVersion = result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? "new version";
                    string installedVersion = !string.IsNullOrWhiteSpace(ResourcePackVersion)
                        ? ResourcePackVersion!
                        : (_resourcePackState.VersionId ?? "unknown");
                    string message = SettingsAddonsVM.BuildUpdateConfirmationMessage(
                        ResourcePackTitle,
                        installedVersion,
                        latestVersion,
                        result.UpdateInfo.Warnings?.ToList() ?? new List<string>());

                    var dialogResult = await _dialogService.ShowDialogAsync(L.T("Update Available"), message, DialogType.Question);
                    if (dialogResult == DialogResult.Yes)
                    {
                        if (_isRunningCheck())
                        {
                            _dialogService.ShowMessage(L.T("Server is Running"), L.T("Stop the server before updating the resource pack."), DialogType.Warning);
                            return;
                        }

                        var updatedState = await _resourcePackService.ApplyUpdateAsync(
                            _serverDir,
                            new AddonUpdateCheckResult
                            {
                                IsUpdateAvailable = true,
                                LatestVersionId = result.UpdateInfo.LatestVersionId,
                                LatestVersionName = result.UpdateInfo.LatestVersionName,
                                LatestFileName = result.UpdateInfo.LatestFileName,
                                LatestDownloadUrl = result.UpdateInfo.LatestDownloadUrl,
                                ProjectTitle = result.UpdateInfo.ProjectTitle,
                                Hash = result.UpdateInfo.Hash,
                                HashType = result.UpdateInfo.HashType,
                                ReleaseType = result.UpdateInfo.ReleaseType,
                                Warnings = result.UpdateInfo.Warnings?.ToList() ?? new List<string>()
                            },
                            _mcVersion,
                            _syncAdvancedProperty);

                        SetResourcePackState(updatedState);
                        QueueResourcePackIconLoad(updatedState.IconUrl);
                        _resourcePackUpdateStatus = AddonUpdateStatus.UpToDate;
                        _dialogService.ShowMessage(
                            L.T("Update Installed"),
                            L.F("'{0}' has been updated to {1}.", ResourcePackTitle, latestVersion),
                            DialogType.Information);
                    }
                }
            }
            catch (Exception ex)
            {
                _resourcePackUpdateStatus = AddonUpdateStatus.ProviderError;
                _dialogService.ShowMessage(L.T("Update Check Failed"), ex.Message, DialogType.Error);
            }
            finally
            {
                IsUpdatingResourcePack = false;
            }
        }

        public async Task LoadDataPacksAsync()
        {
            int generation = Interlocked.Increment(ref _loadDataPacksGeneration);
            var currentCts = new CancellationTokenSource();
            CancellationToken ct = currentCts.Token;
            var previousCts = Interlocked.Exchange(ref _loadDataPacksCts, currentCts);
            if (previousCts != null)
            {
                try { previousCts.Cancel(); } catch (ObjectDisposedException) { }
                previousCts.Dispose();
            }

            LoadResourcePack();
            string worldDir = ResolveWorldDir();

            List<(DataPackEntry Entry, AddonManifestEntry? Manifest, DataPackLocalMetadata Local)> scanned;
            try
            {
                scanned = await Task.Run(() =>
                {
                    var entries = DataPackLibrary.List(worldDir);
                    var tracked = _dataPacks.GetTrackedMetadata(_serverDir);
                    return entries.Select(entry =>
                    {
                        tracked.TryGetValue(entry.Name, out var manifestEntry);
                        var localMeta = DataPackMetadataReader.Read(entry.Path, entry.IsFolder);
                        return (Entry: entry, Manifest: manifestEntry, Local: localMeta);
                    }).ToList();
                }, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (ct.IsCancellationRequested || generation != Volatile.Read(ref _loadDataPacksGeneration))
            {
                return;
            }

            _allDataPacks.Clear();
            bool serverRunning = _isRunningCheck();

            foreach (var row in scanned)
            {
                var item = new DataPackItemViewModel(row.Entry);
                ApplyMetadataToItem(item, row.Manifest, row.Local, serverRunning);
                WireDataPackItemCommands(item, worldDir);
                _allDataPacks.Add(item);

                if (row.Local.IconBytes == null && row.Manifest != null && !string.IsNullOrWhiteSpace(row.Manifest.IconUrl))
                {
                    QueueRemoteIconLoad(item, row.Manifest.IconUrl);
                }
            }

            ApplyDataPackFilter();
            OnPropertyChanged(nameof(IsServerRunning));
            OnPropertyChanged(nameof(ShowServerRunningDataPackMessage));

            // Enrich untracked / pre-existing Modrinth packs and check updates in the background.
            var modrinth = _serviceProvider.GetService<ModrinthService>();
            if (modrinth != null)
            {
                try
                {
                    if (await _dataPacks.SyncAndEnrichManifestAsync(_serverDir, worldDir, modrinth, ct))
                    {
                        if (ct.IsCancellationRequested || generation != Volatile.Read(ref _loadDataPacksGeneration))
                        {
                            return;
                        }

                        var refreshedTracked = _dataPacks.GetTrackedMetadata(_serverDir);
                        foreach (var item in _allDataPacks.ToList())
                        {
                            if (ct.IsCancellationRequested || generation != Volatile.Read(ref _loadDataPacksGeneration))
                            {
                                return;
                            }

                            if (refreshedTracked.TryGetValue(item.Name, out var enrichedEntry))
                            {
                                var localMeta = await Task.Run(() => DataPackMetadataReader.Read(item.Entry.Path, item.Entry.IsFolder), ct);
                                if (ct.IsCancellationRequested || generation != Volatile.Read(ref _loadDataPacksGeneration))
                                {
                                    return;
                                }
                                DispatchToUI(() => ApplyMetadataToItem(item, enrichedEntry, localMeta, _isRunningCheck()));
                                if (localMeta.IconBytes == null && !string.IsNullOrWhiteSpace(enrichedEntry.IconUrl))
                                {
                                    QueueRemoteIconLoad(item, enrichedEntry.IconUrl);
                                }
                            }
                        }
                        ApplyDataPackFilter();
                        DispatchToUI(CommandManager.InvalidateRequerySuggested);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    // Offline or rate-limited: keep local metadata and fallback icons.
                }
            }

            DispatchToUI(CommandManager.InvalidateRequerySuggested);
        }

        private void ApplyMetadataToItem(
            DataPackItemViewModel item,
            AddonManifestEntry? manifestEntry,
            DataPackLocalMetadata localMeta,
            bool serverRunning)
        {
            item.ManifestEntry = manifestEntry;

            string fallbackTitle = item.Entry.IsFolder
                ? item.Entry.Name
                : Path.GetFileNameWithoutExtension(item.Entry.Name);

            item.DisplayName = !string.IsNullOrWhiteSpace(manifestEntry?.ProjectTitle)
                ? manifestEntry.ProjectTitle
                : (!string.IsNullOrWhiteSpace(manifestEntry?.DisplayName) ? manifestEntry.DisplayName : fallbackTitle);

            item.Version = !string.IsNullOrWhiteSpace(manifestEntry?.VersionName)
                ? manifestEntry.VersionName
                : null;

            string? mcVer = !string.IsNullOrWhiteSpace(manifestEntry?.MinecraftVersion)
                ? manifestEntry.MinecraftVersion
                : localMeta.MinecraftVersionRange;
            item.MinecraftVersion = mcVer;

            item.SourceLabel = !string.IsNullOrWhiteSpace(manifestEntry?.Provider)
                ? manifestEntry.Provider
                : L.T("Manual");

            item.SizeKb = localMeta.SizeBytes / 1024.0;
            item.LastModified = localMeta.LastModifiedLocal;
            item.CanToggle = !serverRunning;

            var compat = DataPackMetadataReader.CheckCompatibility(localMeta, _mcVersion);
            item.IsIncompatible = compat.IsIncompatible;
            item.IncompatibleBadgeLabel = compat.BadgeLabel;
            item.IncompatibilityReason = compat.Reason;

            if (item.Icon == null || localMeta.IconBytes != null)
            {
                item.Icon = AddonIconService.GetIconFromBytes(localMeta.IconBytes) ?? AddonIconService.DataPackFallback;
            }
        }

        private void QueueRemoteIconLoad(DataPackItemViewModel item, string iconUrl)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var remoteIcon = await AddonIconService.GetCachedRemoteIconAsync(iconUrl);
                    if (remoteIcon != null)
                    {
                        await _dispatcher.InvokeAsync(() => item.Icon = remoteIcon);
                    }
                }
                catch
                {
                    // Ignore icon loading failures or shutdown cancellation.
                }
            });
        }

        private void WireDataPackItemCommands(DataPackItemViewModel item, string worldDir)
        {
            item.ToggleCommand = new RelayCommand(async _ =>
                await ToggleDataPackAsync(item, worldDir));

            item.RemoveCommand = new RelayCommand(async _ =>
            {
                if (await _dialogService.ShowDialogAsync(L.T("Confirm"), L.F("Remove data pack '{0}'?", item.DisplayName), DialogType.Warning) == DialogResult.Yes)
                    await RunPackActionAsync(() => _dataPacks.RemoveAsync(_serverDir, worldDir, item.Entry.Name));
            });

            item.OpenFolderCommand = new RelayCommand(_ => OpenDataPackFolder(item.Entry, worldDir));

            item.CheckUpdateCommand = new RelayCommand(
                async _ => await CheckSingleDataPackUpdateAsync(item, worldDir),
                _ => !_isUpdatingAllDataPacks && item is { IsUpdating: false, IsDisabled: false });
        }

        internal async Task CheckSingleDataPackUpdateAsync(DataPackItemViewModel? item, string? worldDirOverride = null)
        {
            if (item == null || item.IsUpdating || item.IsDisabled) return;
            string worldDir = worldDirOverride ?? ResolveWorldDir();
            item.IsUpdating = true;

            try
            {
                AddonUpdateCheckResultModel result = null!;
                var checkRow = new AddonUpdateCheckRowViewModel
                {
                    DisplayName = item.DisplayName,
                    OriginalVM = item,
                    CheckAction = async () =>
                    {
                        result = await CheckDataPackWithEnrichmentFallbackAsync(item, worldDir);
                        item.UpdateStatus = result.Status;
                        item.UpdateInfo = result.UpdateInfo;
                        return result.Status == AddonUpdateStatus.UpdateAvailable;
                    }
                };

                var checkOutcome = await RunUpdateCheckDialogAsync(new[] { checkRow });
                if (!checkOutcome.ProceedToUpdate)
                {
                    if (!checkOutcome.UpdatesFound && !checkOutcome.IsCancelled)
                    {
                        if (result?.Status == AddonUpdateStatus.UnknownSource)
                        {
                            _dialogService.ShowMessage(
                                L.T("Update Check Unavailable"),
                                result.Message ?? L.T("This data pack was not installed from a known marketplace."),
                                DialogType.Information);
                        }
                        else if (result?.Status == AddonUpdateStatus.ProviderError)
                        {
                            _dialogService.ShowMessage(
                                L.T("Update Check Failed"),
                                result.Message ?? L.T("The provider could not be reached for this update check."),
                                DialogType.Error);
                        }
                        else
                        {
                            _dialogService.ShowMessage(
                                L.T("Up to Date"),
                                L.F("{0} is already up to date.", item.DisplayName),
                                DialogType.Information);
                        }
                    }

                    return;
                }

                if (result?.Status == AddonUpdateStatus.UpdateAvailable && result.UpdateInfo != null)
                {
                    string latestVersion = result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? "new version";
                    string installedVersion = !string.IsNullOrWhiteSpace(item.Version)
                        ? item.Version!
                        : (item.ManifestEntry?.VersionId ?? "unknown");
                    string message = SettingsAddonsVM.BuildUpdateConfirmationMessage(
                        item.DisplayName,
                        installedVersion,
                        latestVersion,
                        result.UpdateInfo.Warnings?.ToList() ?? new List<string>());

                    var dialogResult = await _dialogService.ShowDialogAsync(L.T("Update Available"), message, DialogType.Question);
                    if (dialogResult == DialogResult.Yes)
                    {
                        if (_isRunningCheck())
                        {
                            _dialogService.ShowMessage(L.T("Server is Running"), L.T("Stop the server before updating data packs."), DialogType.Warning);
                            return;
                        }

                        try
                        {
                            await _dialogService.ShowProgressDialogAsync(
                                L.T("Updating Data Pack"),
                                item.DisplayName,
                                async (IProgress<ProgressDialogUpdate> progress) =>
                                {
                                    await ApplyDataPackUpdateAsync(item, worldDir, result.UpdateInfo,
                                        new Progress<DownloadProgress>(p => progress.Report(new ProgressDialogUpdate
                                        {
                                            Percentage = p.Percentage,
                                            Message = item.DisplayName
                                        })));
                                });

                            _dialogService.ShowMessage(
                                L.T("Update Installed"),
                                L.F("'{0}' has been updated to {1}.", item.DisplayName, latestVersion),
                                DialogType.Information);
                            await LoadDataPacksAsync();
                        }
                        catch (Exception installEx)
                        {
                            item.UpdateStatus = AddonUpdateStatus.ProviderError;
                            _dialogService.ShowMessage(
                                L.T("Update Failed"),
                                L.F("Could not install update for '{0}': {1}", item.DisplayName, installEx.Message),
                                DialogType.Error);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                item.UpdateStatus = AddonUpdateStatus.ProviderError;
                _dialogService.ShowMessage(L.T("Update Check Failed"), ex.Message, DialogType.Error);
            }
            finally
            {
                item.IsUpdating = false;
                DispatchToUI(CommandManager.InvalidateRequerySuggested);
            }
        }

        public async Task UpdateAllDataPacksAsync(bool suppressEmptyMessage = false)
        {
            if (IsUpdatingAllDataPacks) return;
            IsUpdatingAllDataPacks = true;
            string worldDir = ResolveWorldDir();

            try
            {
                var trackedItems = _allDataPacks
                    .Where(d => d.IsTracked && !d.IsDisabled)
                    .ToList();

                if (trackedItems.Count == 0)
                {
                    if (!suppressEmptyMessage)
                    {
                        _dialogService.ShowMessage(
                            L.T("No Tracked Data Packs"),
                            L.T("No data packs were installed from a marketplace. Update checking is only available for marketplace-installed items."),
                            DialogType.Information);
                    }
                    return;
                }

                var checkRows = trackedItems.Select(pack => new AddonUpdateCheckRowViewModel
                {
                    DisplayName = pack.DisplayName,
                    OriginalVM = pack,
                    CheckAction = async () =>
                    {
                        var result = await _dataPacks.CheckUpdateDetailedAsync(_serverDir, pack.Entry.Name, _mcVersion);
                        pack.UpdateStatus = result.Status;
                        pack.UpdateInfo = result.UpdateInfo;
                        return result.Status == AddonUpdateStatus.UpdateAvailable;
                    }
                }).ToList();

                var checkOutcome = await RunUpdateCheckDialogAsync(checkRows);

                if (checkOutcome.ProceedToUpdate)
                {
                    var updatableItems = trackedItems
                        .Where(d => d.UpdateStatus == AddonUpdateStatus.UpdateAvailable &&
                                    d.UpdateInfo != null &&
                                    d.ManifestEntry != null)
                        .ToList();

                    if (updatableItems.Count > 0)
                    {
                        if (_isRunningCheck())
                        {
                            _dialogService.ShowMessage(L.T("Server is Running"), L.T("Stop the server before updating data packs."), DialogType.Warning);
                            return;
                        }

                        var updateRows = updatableItems.Select(pack => new AddonUpdateRowViewModel
                        {
                            DisplayName = pack.DisplayName,
                            InstalledVersion = !string.IsNullOrWhiteSpace(pack.Version)
                                ? pack.Version!
                                : (pack.ManifestEntry?.VersionId ?? "unknown"),
                            LatestVersion = pack.UpdateInfo!.LatestVersionName ?? pack.UpdateInfo.LatestVersionId ?? "new version",
                            UpdateInfo = pack.UpdateInfo!,
                            OldFileName = pack.FileName,
                            Provider = pack.ManifestEntry!.Provider,
                            ProjectId = pack.ManifestEntry.ProjectId,
                            OriginalVM = pack
                        }).ToList();

                        bool anyInstalled = await RunBatchUpdateDialogAsync(
                            updateRows,
                            async (row, progress, ct) =>
                            {
                                if (row.OriginalVM is DataPackItemViewModel pack)
                                {
                                    pack.IsUpdating = true;
                                    try
                                    {
                                        await ApplyDataPackUpdateAsync(pack, worldDir, row.UpdateInfo, progress, ct);
                                    }
                                    finally
                                    {
                                        pack.IsUpdating = false;
                                    }
                                }
                            });

                        if (anyInstalled)
                        {
                            await LoadDataPacksAsync();
                        }
                    }
                }
                else if (!checkOutcome.UpdatesFound && !checkOutcome.IsCancelled && !suppressEmptyMessage)
                {
                    _dialogService.ShowMessage(
                        L.T("Up to Date"),
                        L.T("All checked data packs are already up to date."),
                        DialogType.Information);
                }
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage(L.T("Update Checks Failed"), ex.Message, DialogType.Error);
            }
            finally
            {
                IsUpdatingAllDataPacks = false;
            }
        }

        private async Task<AddonUpdateCheckResultModel> CheckDataPackWithEnrichmentFallbackAsync(DataPackItemViewModel item, string worldDir)
        {
            var result = await _dataPacks.CheckUpdateDetailedAsync(_serverDir, item.Entry.Name, _mcVersion);
            if (result.Status == AddonUpdateStatus.UnknownSource && !item.Entry.IsFolder && File.Exists(item.Entry.Path))
            {
                var modrinth = _serviceProvider.GetService<ModrinthService>();
                if (modrinth != null && await _dataPacks.SyncAndEnrichManifestAsync(_serverDir, worldDir, modrinth))
                {
                    var refreshed = _dataPacks.GetTrackedMetadata(_serverDir);
                    if (refreshed.TryGetValue(item.Entry.Name, out var enrichedEntry))
                    {
                        var localMeta = DataPackMetadataReader.Read(item.Entry.Path, item.Entry.IsFolder);
                        DispatchToUI(() => ApplyMetadataToItem(item, enrichedEntry, localMeta, _isRunningCheck()));
                        result = await _dataPacks.CheckUpdateDetailedAsync(_serverDir, item.Entry.Name, _mcVersion);
                    }
                }
            }
            return result;
        }

        private async Task ApplyDataPackUpdateAsync(
            DataPackItemViewModel item,
            string worldDir,
            AddonUpdateInfo updateInfo,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken ct = default)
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
                Warnings = updateInfo.Warnings?.ToList() ?? new List<string>()
            };

            await _dataPacks.UpdateFromCheckResultAsync(
                _serverDir,
                worldDir,
                item.Entry.Name,
                checkResult,
                _mcVersion,
                progress,
                ct);
            item.UpdateStatus = AddonUpdateStatus.UpToDate;
        }

        private async Task<UpdateCheckDialogOutcome> RunUpdateCheckDialogAsync(IReadOnlyList<AddonUpdateCheckRowViewModel> rows)
        {
            if (CustomUpdateCheckDialogRunner != null)
            {
                return await CustomUpdateCheckDialogRunner(rows);
            }

            if (System.Windows.Application.Current is App)
            {
                var outcome = new UpdateCheckDialogOutcome(false, false, false);
                await _dispatcher.InvokeAsync(() =>
                {
                    var dialog = new Infrastructure.AddonUpdateCheckDialogWindow();
                    dialog.SetItems(rows);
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
                    outcome = new UpdateCheckDialogOutcome(dialog.ProceedToUpdate, dialog.UpdatesFound, dialog.IsCancelled);
                });
                return outcome;
            }

            bool updatesFound = false;
            foreach (var row in rows)
            {
                if (await row.CheckAction())
                {
                    updatesFound = true;
                }
            }
            return new UpdateCheckDialogOutcome(updatesFound, updatesFound, IsCancelled: false);
        }

        private async Task<bool> RunBatchUpdateDialogAsync(
            IReadOnlyList<AddonUpdateRowViewModel> rows,
            Func<AddonUpdateRowViewModel, IProgress<DownloadProgress>, CancellationToken, Task> installAction)
        {
            if (CustomBatchUpdateDialogRunner != null)
            {
                return await CustomBatchUpdateDialogRunner(rows, installAction);
            }

            if (System.Windows.Application.Current is App)
            {
                bool anyInstalled = false;
                await _dispatcher.InvokeAsync(() =>
                {
                    var dialog = new Infrastructure.AddonUpdateDialogWindow();
                    dialog.SetItems(rows);
                    dialog.InstallAction = installAction;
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
                    anyInstalled = dialog.AnyInstalled;
                });
                return anyInstalled;
            }

            bool installedAny = false;
            foreach (var row in rows.Where(r => r.IsSelected))
            {
                await installAction(row, new Progress<DownloadProgress>(), CancellationToken.None);
                installedAny = true;
            }
            return installedAny;
        }

        private Task ToggleDataPackAsync(DataPackItemViewModel item, string worldDir)
        {
            try
            {
                if (_isRunningCheck())
                    throw new InvalidOperationException(L.T("Stop the server before enabling or disabling data packs."));

                DataPackEntry current = item.Entry;
                bool targetEnabled = !current.IsEnabled;
                DataPackLibrary.SetEnabled(worldDir, current.Name, targetEnabled);

                string targetPath = Path.Combine(
                    worldDir,
                    targetEnabled ? DataPackLibrary.ActiveFolder : DataPackLibrary.DisabledFolder,
                    current.Name);
                item.ApplyEntry(current with { IsEnabled = targetEnabled, Path = targetPath });
            }
            catch (Exception ex)
            {
                // Re-sync the ToggleSwitch's OneWay binding when toggle is rejected so it snaps back cleanly.
                item.NotifyToggleBinding();
                _dialogService.ShowMessage(L.T("Error"), ex.Message, DialogType.Error);
            }

            return Task.CompletedTask;
        }

        private static void OpenDataPackFolder(DataPackEntry entry, string worldDir)
        {
            try
            {
                if (entry.IsFolder && Directory.Exists(entry.Path))
                {
                    Process.Start(new ProcessStartInfo { FileName = entry.Path, UseShellExecute = true });
                    return;
                }

                if (File.Exists(entry.Path))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{entry.Path}\"",
                        UseShellExecute = true
                    });
                    return;
                }

                string fallback = Path.Combine(worldDir, DataPackLibrary.ActiveFolder);
                if (!Directory.Exists(fallback)) fallback = worldDir;
                if (Directory.Exists(fallback))
                {
                    Process.Start(new ProcessStartInfo { FileName = fallback, UseShellExecute = true });
                }
            }
            catch
            {
                // Ignore explorer launch errors.
            }
        }

        private static void DispatchToUI(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess() || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                action();
                return;
            }

            dispatcher.Invoke(action);
        }

        internal void ApplyDataPackFilter()
        {
            DispatchToUI(() =>
            {
                IEnumerable<DataPackItemViewModel> query = _allDataPacks;

                if (!string.IsNullOrWhiteSpace(_dataPackSearchText))
                {
                    string term = _dataPackSearchText.Trim();
                    query = query.Where(p =>
                        p.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        p.FileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        p.SourceLabel.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(p.Version) && p.Version.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(p.MinecraftVersion) && p.MinecraftVersion.Contains(term, StringComparison.OrdinalIgnoreCase)));
                }

                query = _selectedDataPackSortOption switch
                {
                    "Last Modified" => query.OrderByDescending(p => p.LastModified).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase),
                    "Size" => query.OrderByDescending(p => p.SizeKb).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase),
                    "Source" => query.OrderBy(p => p.SourceLabel, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase),
                    _ => query.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                };

                DataPacks.Clear();
                foreach (var item in query)
                {
                    DataPacks.Add(item);
                }
                OnPropertyChanged(nameof(HasDataPacks));
            });
        }

        private async Task ImportLocalDataPacksAsync()
        {
            if (_localImportGate.CurrentCount == 0)
            {
                return;
            }

            try
            {
                if (_isRunningCheck())
                {
                    _dialogService.ShowMessage(L.T("Server Running"), L.T("Stop the server before changing data packs."), DialogType.Warning);
                    return;
                }

                string[]? files = await _dialogService.OpenFilesDialogAsync(L.T("Select Data Pack(s)"), "Data Pack Archives (*.zip)|*.zip");
                if (files == null || files.Length == 0)
                {
                    return;
                }

                await ImportLocalDataPackFilesAsync(files);
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage(L.T("Import Failed"), ex.Message, DialogType.Error);
            }
        }

        internal async Task ImportLocalDataPackFilesAsync(IReadOnlyList<string> files)
        {
            if (files == null || files.Count == 0)
            {
                return;
            }

            await _localImportGate.WaitAsync();
            try
            {
                string worldDir = ResolveWorldDir();
                string targetDir = Path.Combine(worldDir, DataPackLibrary.ActiveFolder);
                Directory.CreateDirectory(targetDir);

                bool importedAny = false;
                var queuedLookups = new List<(string ImportedFileName, LocalDataPackLookupResult Lookup)>();
                var importedProjectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var importedTitlesByProjectId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var modrinth = _serviceProvider.GetService<ModrinthService>();

                await _dialogService.ShowProgressDialogAsync(
                    L.T("Importing Data Packs"),
                    L.T("Preparing to import data packs..."),
                    async (progress) =>
                    {
                        for (int i = 0; i < files.Count; i++)
                        {
                            string file = files[i];
                            if (!File.Exists(file)) continue;

                            string safeName = PocketMC.Domain.Storage.MarketplaceFileNameSanitizer.RequireSafeFileName(Path.GetFileName(file));
                            double basePct = ((double)i / files.Count) * 100.0;
                            double slicePct = 100.0 / files.Count;

                            progress.Report(new ProgressDialogUpdate
                            {
                                Percentage = basePct,
                                Message = L.F("Importing ({0}/{1}): {2}...", i + 1, files.Count, safeName)
                            });

                            if (!safeName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                            {
                                _dialogService.ShowMessage(L.T("Invalid Data Pack"), L.F("'{0}' is not a .zip data pack archive.", safeName), DialogType.Warning);
                                continue;
                            }

                            var localMeta = await Task.Run(() => DataPackMetadataReader.Read(file, isFolder: false));
                            var compat = DataPackMetadataReader.CheckCompatibility(localMeta, _mcVersion);
                            if (compat.IsIncompatible)
                            {
                                string promptTitle = L.T(compat.BadgeLabel ?? "Incompatible Data Pack");
                                string promptBody = compat.BadgeLabel switch
                                {
                                    "Corrupt Archive" => L.F("The file '{0}' appears to be corrupt or is not a valid ZIP archive.\n\nDo you want to import it anyway?", safeName),
                                    "Nested Folder" => L.F("The data pack '{0}' has pack.mcmeta inside a subfolder instead of the ZIP root, so Minecraft will not load it.\n\nDo you want to import it anyway?", safeName),
                                    "Resource Pack" => L.F("The file '{0}' appears to be a Resource Pack (contains assets/ without a root pack.mcmeta).\n\nDo you want to import it anyway?", safeName),
                                    "Missing pack.mcmeta" => L.F("The file '{0}' does not contain a valid pack.mcmeta at its root.\n\nDo you want to import it anyway?", safeName),
                                    _ => L.F("Data pack '{0}' compatibility issue:\n{1}\n\nDo you want to import it anyway?", safeName, compat.Reason ?? "")
                                };

                                var confirmCompat = await _dialogService.ShowDialogAsync(promptTitle, promptBody, DialogType.Warning);
                                if (confirmCompat != DialogResult.Yes)
                                {
                                    continue;
                                }
                            }

                            progress.Report(new ProgressDialogUpdate
                            {
                                Percentage = basePct + slicePct * 0.35,
                                Message = L.F("Checking ({0}/{1}): {2}...", i + 1, files.Count, safeName)
                            });

                            var lookup = await _dataPacks.InspectLocalDataPackAsync(
                                _serverDir,
                                worldDir,
                                file,
                                _mcVersion,
                                ActiveResourcePackUrl,
                                _metadata.Compatibility,
                                modrinth);

                            if (lookup.DuplicateEntry != null)
                            {
                                string duplicateTitle = lookup.DuplicateEntry.Name.Equals(safeName, StringComparison.OrdinalIgnoreCase)
                                    ? L.T("Confirm Replace")
                                    : L.T("Data Pack Already Exists");
                                string duplicateBody = lookup.DuplicateEntry.Name.Equals(safeName, StringComparison.OrdinalIgnoreCase)
                                    ? L.F("A data pack named '{0}' already exists in this world. Do you want to replace it?", safeName)
                                    : L.F("The data pack '{0}' appears to be already installed as '{1}' ({2}).\n\nDo you want to replace it?",
                                        safeName,
                                        lookup.DuplicateEntry.Name,
                                        lookup.DuplicateReason ?? L.T("matching metadata"));

                                var confirmOverwrite = await _dialogService.ShowDialogAsync(
                                    duplicateTitle,
                                    duplicateBody,
                                    DialogType.Warning);
                                if (confirmOverwrite != DialogResult.Yes)
                                {
                                    continue;
                                }

                                DataPackLibrary.Remove(worldDir, lookup.DuplicateEntry.Name);
                                await _dataPacks.UnregisterByFileNameAsync(_serverDir, lookup.DuplicateEntry.Name);
                            }

                            progress.Report(new ProgressDialogUpdate
                            {
                                Percentage = basePct + slicePct * 0.70,
                                Message = L.F("Copying ({0}/{1}): {2}...", i + 1, files.Count, safeName)
                            });

                            string destPath = PocketMC.Domain.Security.PathSafety.ValidateContainedPath(targetDir, safeName)
                                ?? throw new InvalidOperationException(L.F("Unsafe data pack file name '{0}'.", safeName));
                            await PocketMC.Domain.Storage.FileUtils.CopyFileAsync(file, destPath, true);
                            importedAny = true;

                            if (lookup.MatchedVersion != null)
                            {
                                if (!string.IsNullOrWhiteSpace(lookup.MatchedVersion.ProjectId))
                                {
                                    importedProjectIds.Add(lookup.MatchedVersion.ProjectId);
                                    importedTitlesByProjectId[lookup.MatchedVersion.ProjectId] =
                                        lookup.MatchedProject?.Title ?? lookup.MatchedVersion.ProjectTitle ?? safeName;
                                }

                                await _dataPacks.RegisterLocalModrinthMatchAsync(
                                    _serverDir,
                                    safeName,
                                    lookup.MatchedVersion,
                                    lookup.MatchedProject,
                                    _mcVersion);
                            }

                            if (lookup.ResolvedDependencies.Count > 0 ||
                                (lookup.MatchedVersion?.Dependencies.Any(d => d.Type == DependencyType.Incompatible) == true) ||
                                lookup.InnerIdentity.RequiredDependencies.Count > 0 ||
                                lookup.InnerIdentity.OptionalDependencies.Count > 0)
                            {
                                queuedLookups.Add((safeName, lookup));
                            }
                        }

                        progress.Report(new ProgressDialogUpdate
                        {
                            Percentage = 100.0,
                            Message = L.T("Finalizing data pack import...")
                        });
                    });

                if (importedAny)
                {
                    await LoadDataPacksAsync();
                }

                await HandleBatchedLocalImportDependenciesAsync(queuedLookups, importedProjectIds, importedTitlesByProjectId, worldDir);
            }
            finally
            {
                _localImportGate.Release();
            }
        }

        private async Task HandleBatchedLocalImportDependenciesAsync(
            IReadOnlyList<(string ImportedFileName, LocalDataPackLookupResult Lookup)> queuedLookups,
            IReadOnlySet<string> importedProjectIds,
            IReadOnlyDictionary<string, string> importedTitlesByProjectId,
            string worldDir)
        {
            if (queuedLookups.Count == 0)
            {
                return;
            }

            var mergedResolved = new List<ResolvedDependency>();
            var skippedGroups = new List<string>();
            var innerGroups = new List<string>();

            foreach (var (importedFileName, lookup) in queuedLookups)
            {
                if (lookup.MatchedVersion != null)
                {
                    foreach (var rawDep in lookup.MatchedVersion.Dependencies)
                    {
                        if (rawDep.Type == DependencyType.Incompatible &&
                            !string.IsNullOrWhiteSpace(rawDep.ProjectId) &&
                            importedProjectIds.Contains(rawDep.ProjectId) &&
                            !lookup.ResolvedDependencies.Any(r =>
                                r.Type == DependencyType.Incompatible &&
                                r.ProjectId.Equals(rawDep.ProjectId, StringComparison.OrdinalIgnoreCase)))
                        {
                            string conflictTitle = importedTitlesByProjectId.TryGetValue(rawDep.ProjectId, out var t)
                                ? t
                                : rawDep.ProjectId;
                            lookup.ResolvedDependencies.Add(new ResolvedDependency
                            {
                                ProjectId = rawDep.ProjectId,
                                ProjectTitle = conflictTitle,
                                Type = DependencyType.Incompatible,
                                IsAlreadyInstalled = true,
                                IsSelected = false,
                                IsCheckboxEnabled = false,
                                Provider = "Modrinth",
                                Warning = $"Incompatible with '{lookup.MatchedProject?.Title ?? Path.GetFileNameWithoutExtension(importedFileName)}'."
                            });
                        }
                    }
                }

                if (lookup.ResolvedDependencies.Count > 0)
                {
                    foreach (var dep in lookup.ResolvedDependencies)
                    {
                        if (dep.Type != DependencyType.Incompatible &&
                            !string.IsNullOrWhiteSpace(dep.ProjectId) &&
                            importedProjectIds.Contains(dep.ProjectId))
                        {
                            dep.IsAlreadyInstalled = true;
                            dep.IsSelected = false;
                            dep.IsCheckboxEnabled = true;
                            dep.Error = null;
                        }

                        var existing = mergedResolved.FirstOrDefault(r =>
                            r.ProjectId.Equals(dep.ProjectId, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(dep.IdAlias) && r.ProjectId.Equals(dep.IdAlias, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrWhiteSpace(r.IdAlias) && r.IdAlias.Equals(dep.ProjectId, StringComparison.OrdinalIgnoreCase)) ||
                            (!string.IsNullOrWhiteSpace(r.IdAlias) && !string.IsNullOrWhiteSpace(dep.IdAlias) && r.IdAlias.Equals(dep.IdAlias, StringComparison.OrdinalIgnoreCase)));

                        if (existing != null)
                        {
                            if (dep.Type == DependencyType.Incompatible && existing.Type != DependencyType.Incompatible)
                            {
                                existing.Type = DependencyType.Incompatible;
                                existing.IsSelected = false;
                                existing.IsCheckboxEnabled = false;
                                existing.Warning = dep.Warning ?? "Conflicts with another imported pack.";
                            }
                            else if (dep.Type == DependencyType.Required && existing.Type == DependencyType.Optional && existing.Type != DependencyType.Incompatible)
                            {
                                existing.Type = DependencyType.Required;
                                if (!existing.IsAlreadyInstalled)
                                {
                                    existing.IsSelected = true;
                                }
                                if (!string.Equals(existing.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase))
                                {
                                    existing.IsCheckboxEnabled = existing.IsAlreadyInstalled;
                                }
                            }
                            continue;
                        }

                        if (string.Equals(dep.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase) &&
                            dep.IsSelected &&
                            mergedResolved.Any(r => string.Equals(r.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase) && r.IsSelected))
                        {
                            dep.IsSelected = false;
                            dep.Warning = L.T("Companion resource pack — only one resource pack URL can be set in server.properties.");
                        }

                        mergedResolved.Add(dep);
                    }

                    continue;
                }

                if (lookup.InnerIdentity.RequiredDependencies.Count > 0 || lookup.InnerIdentity.OptionalDependencies.Count > 0)
                {
                    var depList = new List<string>();
                    foreach (string dep in lookup.InnerIdentity.RequiredDependencies)
                        depList.Add($"• [Required] {dep}");
                    foreach (string dep in lookup.InnerIdentity.OptionalDependencies)
                        depList.Add($"• [Optional] {dep}");

                    string displayTitle = lookup.InnerIdentity.BundledDisplayName
                        ?? lookup.InnerIdentity.PackId
                        ?? Path.GetFileNameWithoutExtension(importedFileName);

                    innerGroups.Add($"{displayTitle}:\n{string.Join("\n", depList)}");
                }
            }

            if (mergedResolved.Count > 0)
            {
                bool hasActionableOrBlocking = mergedResolved.Any(d =>
                    (!d.IsAlreadyInstalled && (d.IsSelected || d.IsCheckboxEnabled)) ||
                    d.Type == DependencyType.Incompatible ||
                    d.HasError);

                if (hasActionableOrBlocking)
                {
                    await InstallResolvedItemsWithDialogsAsync(mergedResolved, worldDir, reloadOnComplete: true);
                }
                else
                {
                    var skippedNotices = mergedResolved
                        .Where(d => !d.IsAlreadyInstalled && !string.IsNullOrWhiteSpace(d.Warning))
                        .Select(d => $"• {d.ProjectTitle}: {d.Warning}")
                        .ToList();
                    if (skippedNotices.Count > 0)
                    {
                        skippedGroups.Add(string.Join("\n", skippedNotices));
                    }
                }
            }

            if (skippedGroups.Count > 0)
            {
                _dialogService.ShowMessage(
                    L.T("Data Pack Dependencies"),
                    L.F("Some dependencies could not be auto-installed for this server:\n\n{0}", string.Join("\n\n", skippedGroups)),
                    DialogType.Information);
            }

            if (innerGroups.Count > 0)
            {
                _dialogService.ShowMessage(
                    L.T("Data Pack Dependencies"),
                    L.F("The imported data pack(s) declare the following dependencies in their metadata:\n\n{0}",
                        string.Join("\n\n", innerGroups)),
                    DialogType.Information);
            }
        }

        private async Task RunPackActionAsync(Func<Task> action)
        {
            try
            {
                if (_isRunningCheck()) throw new InvalidOperationException(L.T("Stop the server before changing data packs."));
                await action();
            }
            catch (Exception ex) { _dialogService.ShowMessage(L.T("Error"), ex.Message, DialogType.Error); }
            await LoadDataPacksAsync();
        }

        private void BrowseMaps()
        {
            var browserPage = ActivatorUtilities.CreateInstance<MapBrowserPage>(_serviceProvider, _mcVersion, MarketplacePackKind.World, _metadata.ServerType);
            browserPage.OnMapDownloaded += async (tempZip) =>
            {
                try
                {
                    string targetWorldPath = ResolveWorldDir();
                    string fileName = Path.GetFileName(tempZip);

                    await _dialogService.ShowProgressDialogAsync(
                        "Importing World",
                        L.F("Installing {0}...", fileName),
                        async (progress) =>
                        {
                            await _worldManager.ImportWorldZipAsync(
                                tempZip,
                                targetWorldPath,
                                (pct, msg) => progress.Report(new ProgressDialogUpdate
                                {
                                    Percentage = pct,
                                    Message = msg
                                }));
                        });

                    LoadWorldState();
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage("Import Failed", ex.Message, DialogType.Error);
                }
                finally
                {
                    if (File.Exists(tempZip))
                    {
                        try { File.Delete(tempZip); } catch { }
                    }
                }
            };
            _navigationService.NavigateToDetailPage(browserPage, "Maps", DetailRouteKind.PluginBrowser, DetailBackNavigation.PreviousDetail);
        }
    }
}
