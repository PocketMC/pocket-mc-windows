using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Instances.ImportExport;
using PocketMC.Desktop.Localization;
using PocketMC.Desktop.Core.Interfaces;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;

using PocketMC.Application.Interfaces.Instances;
using PocketMC.Infrastructure.Instances.Providers;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Application.Services.Mods;
using PocketMC.Infrastructure.Mods;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.OS;

namespace PocketMC.Desktop.Features.InstanceCreation
{
    public partial class NewInstancePage : Page, ISupportsKeyboardBackNavigation
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IAppNavigationService _navigationService;
        private readonly InstanceManager _instanceManager;
        private readonly InstanceRegistry _registry;
        private readonly VanillaProvider _vanillaProvider;
        private readonly PaperProvider _paperProvider;
        private readonly FabricProvider _fabricProvider;
        private readonly ForgeProvider _forgeProvider;
        private readonly NeoForgeProvider _neoForgeProvider;
        private readonly BedrockBdsProvider _bedrockProvider;
        private readonly PocketmineProvider _pocketmineProvider;
        private readonly GeyserProvisioningService _geyserProvisioning;
        private readonly DownloaderService _downloader;
        private readonly ILogger<NewInstancePage> _logger;
        private readonly IDialogService _dialogService;
        private readonly WorldManager _worldManager;
        private bool _isCreating;
        private bool _isLoadingVersions;
        private bool _hasLoadedInitialVersions;
        private int _versionLoadRequestId;
        private CancellationTokenSource? _downloadCts;
        private readonly MouseWheelEventHandler _previewMouseWheelHandler;
        private bool _isForwardingMouseWheel;

        public static readonly DependencyProperty IsLoadingProperty =
            DependencyProperty.Register(nameof(IsLoading), typeof(bool), typeof(NewInstancePage), new PropertyMetadata(true));

        public bool IsLoading
        {
            get => (bool)GetValue(IsLoadingProperty);
            set => SetValue(IsLoadingProperty, value);
        }

        public static bool IsDownloadInProgress { get; private set; }
        public static bool InstanceCreatePageIsOpen { get; private set; }

        public NewInstancePage(
            IAppNavigationService navigationService,
            InstanceManager instanceManager,
            InstanceRegistry registry,
            VanillaProvider vanillaProvider,
            PaperProvider paperProvider,
            FabricProvider fabricProvider,
            ForgeProvider forgeProvider,
            NeoForgeProvider neoForgeProvider,
            BedrockBdsProvider bedrockProvider,
            PocketmineProvider pocketmineProvider,
            GeyserProvisioningService geyserProvisioning,
            DownloaderService downloader,
            ILogger<NewInstancePage> logger,
            IDialogService dialogService,
            WorldManager worldManager,
            IServiceProvider serviceProvider)
        {
            InitializeComponent();
            _serviceProvider = serviceProvider;
            _navigationService = navigationService;
            _instanceManager = instanceManager;
            _registry = registry;
            _vanillaProvider = vanillaProvider;
            _paperProvider = paperProvider;
            _fabricProvider = fabricProvider;
            _forgeProvider = forgeProvider;
            _neoForgeProvider = neoForgeProvider;
            _bedrockProvider = bedrockProvider;
            _pocketmineProvider = pocketmineProvider;
            _geyserProvisioning = geyserProvisioning;
            _downloader = downloader;
            _logger = logger;
            _dialogService = dialogService;
            _worldManager = worldManager;

            _previewMouseWheelHandler = OnPagePreviewMouseWheel;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            InstanceCreatePageIsOpen = false;
            RemoveHandler(UIElement.PreviewMouseWheelEvent, _previewMouseWheelHandler);
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            InstanceCreatePageIsOpen = true;
            AddHandler(UIElement.PreviewMouseWheelEvent, _previewMouseWheelHandler, true);
            DisableParentScrollViewer(this);

            if (_hasLoadedInitialVersions)
            {
                IsLoading = false;
                UpdateCreateButtonState();
                return;
            }

            _hasLoadedInitialVersions = true;
            string serverType = GetSelectedServerType();
            UpdateAddonPanelVisibility(serverType);
            UpdateCreateButtonState();
            try
            {
                await LoadVersionsAsync(serverType);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (InputsPanel == null || LeftPanel == null || RightPanel == null)
                return;

            // When page width is narrow (e.g., less than 850 pixels), stack columns vertically
            if (e.NewSize.Width < 850)
            {
                // Stack vertically
                Col0.Width = new GridLength(1, GridUnitType.Star);
                Col1.Width = new GridLength(0);
                Col2.Width = new GridLength(0);

                Row1.Height = new GridLength(0); 
                Row2.Height = GridLength.Auto;
                Row3.Height = new GridLength(0); 
                Row4.Height = GridLength.Auto;

                Grid.SetColumn(LeftPanel, 0);
                Grid.SetRow(LeftPanel, 0);
                Grid.SetColumnSpan(LeftPanel, 3);
                LeftPanel.Margin = new Thickness(0, 0, 0, 24);

                Grid.SetColumn(RightPanel, 0);
                Grid.SetRow(RightPanel, 2);
                Grid.SetColumnSpan(RightPanel, 3);
                RightPanel.Margin = new Thickness(0, 0, 0, 24);


            }
            else
            {
                // Side-by-side
                Col0.Width = new GridLength(1, GridUnitType.Star);
                Col1.Width = new GridLength(0);
                Col2.Width = new GridLength(1, GridUnitType.Star);

                Row1.Height = new GridLength(0);
                Row2.Height = new GridLength(0);
                Row3.Height = new GridLength(0); 
                Row4.Height = GridLength.Auto;

                Grid.SetColumn(LeftPanel, 0);
                Grid.SetRow(LeftPanel, 0);
                Grid.SetColumnSpan(LeftPanel, 1);
                LeftPanel.Margin = new Thickness(0, 0, 12, 24);

                Grid.SetColumn(RightPanel, 2);
                Grid.SetRow(RightPanel, 0);
                Grid.SetColumnSpan(RightPanel, 1);
                RightPanel.Margin = new Thickness(12, 0, 0, 24);
            }
        }

        private async void CmbServerType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || CmbVersion == null)
            {
                return;
            }

            string serverType = GetSelectedServerType();
            UpdateAddonPanelVisibility(serverType);

            await LoadVersionsAsync(serverType);
        }

        private void UpdateAddonPanelVisibility(string serverType)
        {
            if (serverType.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase) ||
                serverType.StartsWith("Pocketmine", StringComparison.OrdinalIgnoreCase) ||
                serverType.StartsWith("Vanilla", StringComparison.OrdinalIgnoreCase) ||
                serverType.StartsWith("Forge", StringComparison.OrdinalIgnoreCase))
            {
                AddonPanel.Visibility = Visibility.Collapsed;
                ChkEnableGeyser.IsChecked = false;
            }
            else
            {
                AddonPanel.Visibility = Visibility.Visible;
            }
        }

        private async void ChkShowSnapshots_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || CmbServerType == null)
            {
                return;
            }

            await LoadVersionsAsync(GetSelectedServerType());
        }

        private async void CmbVersion_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateCreateButtonState();
            await UpdateLoaderVersionSelectorAsync();
        }

        private async Task UpdateLoaderVersionSelectorAsync()
        {
            string serverType = GetSelectedServerType();
            
            if (TxtLoaderVersionLabel != null)
            {
                TxtLoaderVersionLabel.Text = serverType == "Paper" ? L.T("Paper Build") : L.T("Loader Version");
            }

            if (CmbVersion.SelectedItem is MinecraftVersion version)
            {
                if (version is GameVersionWithLoaders gvl && gvl.LoaderVersions.Any())
                {
                    LoaderVersionPanel.Visibility = Visibility.Visible;
                    CmbLoaderVersion.ItemsSource = gvl.LoaderVersions;
                    CmbLoaderVersion.SelectedIndex = 0;
                    return;
                }

                if (serverType == "Paper")
                {
                    try
                    {
                        var provider = GetProvider(serverType);
                        var builds = await provider.GetBuildsAsync(version.Id);
                        if (builds.Any())
                        {
                            LoaderVersionPanel.Visibility = Visibility.Visible;
                            CmbLoaderVersion.ItemsSource = builds;
                            CmbLoaderVersion.SelectedIndex = 0;
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to fetch builds for {Version}", version.Id);
                    }
                }
            }

            LoaderVersionPanel.Visibility = Visibility.Collapsed;
            CmbLoaderVersion.ItemsSource = null;
        }

        private void ChkAcceptEula_Changed(object sender, RoutedEventArgs e)
        {
            UpdateCreateButtonState();
        }

        private void ChkAutoCreatePlayitTunnel_Changed(object sender, RoutedEventArgs e)
        {
            if (CustomTunnelPanel == null || ChkAutoCreatePlayitTunnel == null)
            {
                return;
            }

            CustomTunnelPanel.Visibility = ChkAutoCreatePlayitTunnel.IsChecked == false
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private async Task LoadVersionsAsync(string serverType)
        {
            int requestId = Interlocked.Increment(ref _versionLoadRequestId);

            try
            {
                ClearError();
                _isLoadingVersions = true;
                UpdateCreateButtonState();
                CmbVersion.IsEnabled = false;
                CmbVersion.ItemsSource = null;
                CmbVersion.SelectedItem = null;
                TxtVersionState.Text = L.F("Loading {0} versions...", serverType);

                if (serverType == "Forge" || serverType == "NeoForge")
                {
                    ChkShowSnapshots.IsEnabled = false;
                    ChkShowSnapshots.IsChecked = false;
                    ChkShowSnapshots.Opacity = 0.55;
                }
                else
                {
                    ChkShowSnapshots.IsEnabled = true;
                    ChkShowSnapshots.Opacity = 1.0;
                }

                IServerSoftwareProvider provider = GetProvider(serverType);
                var versions = await provider.GetAvailableVersionsAsync();

                if (requestId != Volatile.Read(ref _versionLoadRequestId))
                {
                    return;
                }

                if (ChkShowSnapshots.IsChecked != true)
                {
                    versions = versions.Where(v => v.Type == "release").ToList();
                }

                CmbVersion.ItemsSource = versions;
                if (versions.Count > 0)
                {
                    CmbVersion.SelectedIndex = 0;
                    TxtVersionState.Text = L.F("{0} version(s) available for {1}.", versions.Count, serverType);
                }
                else
                {
                    TxtVersionState.Text = L.F("No versions are currently available for {0}.", serverType);
                }
            }
            catch (Exception ex)
            {
                if (requestId != Volatile.Read(ref _versionLoadRequestId))
                {
                    return;
                }

                TxtVersionState.Text = L.T("Could not load versions right now.");
                ShowError(L.F("Failed to load versions: {0}", ex.Message));
                _logger.LogWarning(ex, "Failed to load versions for server type {ServerType}.", serverType);
            }
            finally
            {
                if (requestId == Volatile.Read(ref _versionLoadRequestId))
                {
                    _isLoadingVersions = false;
                    CmbVersion.IsEnabled = true;
                    UpdateCreateButtonState();
                }
            }
        }


        private async void BtnBrowseWorld_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = await _dialogService.OpenFileDialogAsync(
                    L.T("Select Custom World Archive"),
                    L.T("Minecraft World Archives (*.zip;*.mcworld)|*.zip;*.mcworld|All Files (*.*)|*.*"));
                if (result != null)
                {
                    TxtCustomWorldPath.Text = result;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to browse for custom world archive.");
                ShowError(L.F("Failed to browse for world: {0}", ex.Message));
            }
        }

        private void BtnImportInstance_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_isCreating)
                {
                    ShowError(L.T("Wait for the current server creation to finish before importing another instance."));
                    return;
                }

                var page = ActivatorUtilities.CreateInstance<InstanceImportPage>(_serviceProvider);
                _navigationService.NavigateToDetailPage(
                    page,
                    L.T("Import Instance"),
                    DetailRouteKind.InstanceImport,
                    DetailBackNavigation.PreviousDetail);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to open the instance import page.");
                ShowError(L.F("PocketMC could not open the import page: {0}", ex.Message));
            }
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (_isCreating)
            {
                var result = PocketMC.Desktop.Infrastructure.AppDialog.Confirm(
                    L.T("Cancel Download?"),
                    L.T("A download is in progress. Are you sure you want to cancel? All downloaded files will be deleted.")
                );

                if (!result)
                {
                    return;
                }

                CancelDownload();
            }

            NavigateToDashboard();
        }

        private void CancelDownload()
        {
            if (_isCreating && _downloadCts != null)
            {
                _logger.LogInformation("User cancelled the download on NewInstancePage.");
                _downloadCts.Cancel();
            }
        }

        private async void BtnImportModpack_Click(object sender, RoutedEventArgs e)
        {
            var result = await _dialogService.ShowDialogAsync(
                L.T("Modpacks (BETA)"),
                L.T("Modpacks are designed for clients and may crash on servers out-of-the-box. You will often need to resolve mod dependencies manually (using an LLM can help!) to fix crashes.\n\nTip: If the modpack author provides a dedicated 'Server Pack', it's highly recommended to download it and use 'Import Instance' instead. However, not all developers create Server Packs.\n\nContinue with automated modpack install?"),
                DialogType.Warning);

            if (result != DialogResult.Yes) return;

            var compat = new EngineCompatibility("Fabric"); // Dummy for Modpack Mode

            var browserPage = (PluginBrowserPage)ActivatorUtilities.CreateInstance(
                _serviceProvider,
                typeof(PluginBrowserPage),
                new object[]
                {
                    "", // serverDir
                    "", // mcVersion
                    "project_type:modpack", // projectType
                    (Action)(() => {}), // onCompleted
                    compat
                });

            browserPage.OnModpackDownloaded += (filePath) =>
            {
                var dialog = ActivatorUtilities.CreateInstance<ModpackInstallDialogWindow>(_serviceProvider, filePath);
                var mainWindow = System.Windows.Application.Current?.MainWindow;
                if (mainWindow != null && mainWindow.IsLoaded)
                {
                    dialog.Owner = mainWindow;
                }
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                dialog.ShowDialog();
            };

            _navigationService.NavigateToDetailPage(
                browserPage,
                L.T("Marketplace - Modpacks"),
                DetailRouteKind.PluginBrowser,
                DetailBackNavigation.PreviousDetail);
        }

        private async void BtnCreate_Click(object sender, RoutedEventArgs e)
        {
            ClearError();

            if (string.IsNullOrWhiteSpace(TxtName.Text))
            {
                ShowError(L.T("Enter a server name before creating the instance."));
                return;
            }

            if (CmbVersion.SelectedItem is not MinecraftVersion selectedVersion)
            {
                ShowError(L.T("Select a Minecraft version before continuing."));
                return;
            }

            if (!int.TryParse(TxtMaxPlayers.Text.Trim(), out int maxPlayers) || maxPlayers <= 0)
            {
                ShowError(L.T("Players Limit must be a positive integer."));
                return;
            }

            string customWorldPath = TxtCustomWorldPath.Text.Trim();
            if (!string.IsNullOrEmpty(customWorldPath) && !File.Exists(customWorldPath))
            {
                ShowError(L.T("The custom world archive file does not exist."));
                return;
            }

            string serverType = GetSelectedServerType();
            string? createdInstancePath = null;
            string? createdFolderName = null;

            SetCreationState(true);
            _downloadCts = new CancellationTokenSource();
            var ct = _downloadCts.Token;

            try
            {
                string loaderVersion = (CmbLoaderVersion.SelectedItem as ModLoaderVersion)?.Version ?? "";

                var metadata = _instanceManager.CreateInstance(
                    TxtName.Text.Trim(),
                    TxtDescription.Text.Trim(),
                    serverType,
                    selectedVersion.Id,
                    loaderVersion);

                createdInstancePath = _registry.GetPath(metadata.Id);
                if (createdInstancePath == null)
                {
                    throw new InvalidOperationException("Instance directory could not be resolved after creation.");
                }

                bool autoCreateTunnel = ChkAutoCreatePlayitTunnel?.IsChecked != false;
                metadata.AutoCreatePlayitTunnel = autoCreateTunnel;
                if (!autoCreateTunnel)
                {
                    string customAddress = TxtCustomTunnelAddress?.Text?.Trim() ?? string.Empty;
                    metadata.CustomTunnelAddress = string.IsNullOrWhiteSpace(customAddress) ? null : customAddress;
                }
                else
                {
                    metadata.CustomTunnelAddress = null;
                }
                _instanceManager.SaveMetadata(metadata, createdInstancePath);

                createdFolderName = Path.GetFileName(createdInstancePath);
                string jarFile = "server.jar";
                if (serverType == "Forge" || serverType == "NeoForge") jarFile = "installer.jar";
                else if (serverType.StartsWith("Pocketmine", StringComparison.OrdinalIgnoreCase)) jarFile = "PocketMine-MP.phar";
                string jarPath = Path.Combine(createdInstancePath, jarFile);

                IServerSoftwareProvider provider = GetProvider(serverType);
                var progress = new Progress<DownloadProgress>(progress =>
                {
                    Dispatcher.Invoke(() =>
                    {
                        PrgDownload.IsIndeterminate = progress.TotalBytes <= 0;
                        PrgDownload.Value = progress.Percentage;
                        TxtProgress.Text = progress.TotalBytes > 0
                            ? $"{FormatMegabytes(progress.BytesRead)} / {FormatMegabytes(progress.TotalBytes)}"
                            : $"{FormatMegabytes(progress.BytesRead)} downloaded";
                    });
                });

                TxtProgress.Text = L.T("Downloading server software...");

                bool isBedrock = serverType.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase);

                string? targetLoaderVersion = string.IsNullOrWhiteSpace(loaderVersion) ? null : loaderVersion;

                string actualLoaderVersion = string.Empty;
                if (isBedrock)
                {
                    // Ensure the instance directory exists before writing anything into it.
                    Directory.CreateDirectory(createdInstancePath);

                    // Use system temp dir — guaranteed writable, not inside the instance path.
                    string tempZip = Path.Combine(Path.GetTempPath(), $"pocketmc-bds-{Guid.NewGuid():N}.zip");
                    // Extract beside the instance and swap in only after the archive proved complete.
                    string stagingDir = createdInstancePath + ".staging";
                    try
                    {
                        // DownloadSoftwareAsync writes the ZIP to tempZip, then we extract.
                        actualLoaderVersion = await provider.DownloadSoftwareAsync(selectedVersion.Id, tempZip, targetLoaderVersion, progress, ct);
                        Dispatcher.Invoke(() => TxtProgress.Text = L.T("Extracting Bedrock server files..."));
                        if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
                        Directory.CreateDirectory(stagingDir);
                        await _downloader.ExtractZipAsync(tempZip, stagingDir, progress);
                        MoveDirectoryContents(stagingDir, createdInstancePath);
                    }
                    finally
                    {
                        try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
                        try { if (File.Exists(tempZip + ".partial")) File.Delete(tempZip + ".partial"); } catch { }
                        try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
                    }
                }
                else
                {
                    actualLoaderVersion = await provider.DownloadSoftwareAsync(selectedVersion.Id, jarPath, targetLoaderVersion, progress, ct);
                }

                if (!string.IsNullOrEmpty(actualLoaderVersion) && string.IsNullOrEmpty(metadata.LoaderVersion))
                {
                    metadata.LoaderVersion = actualLoaderVersion;
                    _instanceManager.SaveMetadata(metadata, createdInstancePath);
                }


                if (ChkAcceptEula.IsChecked == true && createdFolderName != null)
                {
                    _instanceManager.AcceptEula(createdFolderName);
                }

                // Apply World & Gameplay Settings
                if (createdInstancePath != null)
                {
                    string propsFile = Path.Combine(createdInstancePath, "server.properties");
                    var props = ServerPropertiesParser.Read(propsFile);

                    if (!string.IsNullOrWhiteSpace(TxtSeed.Text))
                    {
                        props["level-seed"] = TxtSeed.Text.Trim();
                    }

                    bool isPocketMine = serverType.StartsWith("Pocketmine", StringComparison.OrdinalIgnoreCase);

                    if (CmbLevelType.SelectedItem is ComboBoxItem levelTypeItem)
                    {
                        string levelTypeTag = levelTypeItem.Tag?.ToString() ?? "default";
                        props["level-type"] = ResolveInitialLevelType(levelTypeTag, isBedrock || isPocketMine, selectedVersion.Id);
                    }

                    if (CmbGamemode.SelectedItem is ComboBoxItem gamemodeItem)
                    {
                        string gamemode = gamemodeItem.Tag?.ToString() ?? "survival";
                        if ((isBedrock || isPocketMine) && string.Equals(gamemode, "spectator", StringComparison.OrdinalIgnoreCase))
                        {
                            gamemode = "survival";
                        }
                        props["gamemode"] = gamemode;
                    }

                    if (CmbDifficulty.SelectedItem is ComboBoxItem difficultyItem)
                    {
                        string difficulty = difficultyItem.Tag?.ToString() ?? "easy";
                        props["difficulty"] = difficulty;
                    }

                    props["max-players"] = maxPlayers.ToString();
                    metadata.MaxPlayers = maxPlayers;

                    // BDS defaults allow-list=true in its downloaded server.properties, which prevents joining.
                    // PocketMC defaults it to false upon creation (Bedrock uses allow-list; Java/PocketMine use white-list).
                    if (isBedrock)
                    {
                        props["allow-list"] = "false";
                        props.Remove("white-list");
                    }
                    else
                    {
                        props["white-list"] = "false";
                        props.Remove("allow-list");
                    }

                    ServerPropertiesParser.Write(propsFile, props);

                    // Import Custom World if selected
                    if (!string.IsNullOrWhiteSpace(customWorldPath))
                    {
                        string targetWorldPath = WorldPathResolver.Resolve(createdInstancePath, metadata, null);
                        Dispatcher.Invoke(() => TxtProgress.Text = L.T("Importing custom world..."));
                        await _worldManager.ImportWorldZipAsync(
                            customWorldPath,
                            targetWorldPath,
                            msg => Dispatcher.Invoke(() => TxtProgress.Text = msg)
                        );
                    }

                    _instanceManager.SaveMetadata(metadata, createdInstancePath);
                }

                if (ChkEnableGeyser.IsChecked == true && createdInstancePath != null)
                {
                    try
                    {
                        TxtProgress.Text = L.T("Setting up Geyser cross-play...");
                        await _geyserProvisioning.EnsureGeyserSetupAsync(createdInstancePath, serverType, selectedVersion.Id, progress, ct);

                        // Persist the HasGeyser flag so the dashboard shows the Bedrock IP row
                        metadata.HasGeyser = true;
                        _instanceManager.SaveMetadata(metadata, createdInstancePath);
                    }
                    catch (InvalidOperationException geyserEx)
                    {
                        // Cross-play failed (version/loader not supported, API down, etc.)
                        // but the server itself is still valid — don't destroy the instance.
                        _logger.LogWarning(geyserEx, "Geyser provisioning failed for {ServerType} {McVersion}. Continuing without cross-play.", serverType, selectedVersion.Id);

                        metadata.HasGeyser = false;
                        _instanceManager.SaveMetadata(metadata, createdInstancePath);

                        // Clean up any partial Geyser/Floodgate jars that may have been downloaded
                        CleanupGeyserFiles(createdInstancePath);

                        Dispatcher.Invoke(() =>
                        {
                            PocketMC.Desktop.Infrastructure.AppDialog.ShowWarning(
                                L.T("Cross-play Unavailable"),
                                L.F("Cross-play Setup Failed\n\n{0}\n\nYour server was created without cross-play. You can add it later from Server Settings.", geyserEx.Message));
                        });
                    }
                }

                SetCreationState(false);

                if (!NavigateToDashboard())
                {
                    _logger.LogWarning("Instance {InstanceName} was created, but PocketMC could not navigate back to the dashboard automatically.", TxtName.Text);
                    PocketMC.Desktop.Infrastructure.AppDialog.ShowInfo(L.T("Instance Created"), L.T("The instance was created successfully, but PocketMC could not return to the Dashboard automatically."));
                }
            }
            catch (Exception ex)
            {
                await CleanupFailedInstanceAsync(createdFolderName, createdInstancePath);
                SetCreationState(false);

                if (ex is OperationCanceledException)
                {
                    _logger.LogInformation("Instance creation cancelled by user.");
                }
                else
                {
                    ShowError(L.F("Could not create the instance: {0}", ex.Message));
                    _logger.LogError(ex, "Failed to create a new instance named {InstanceName}.", TxtName.Text);
                }
            }
            finally
            {
                _downloadCts?.Dispose();
                _downloadCts = null;
            }
        }

        private void SetCreationState(bool isCreating)
        {
            _isCreating = isCreating;
            IsDownloadInProgress = isCreating;
            InputsPanel.IsEnabled = !isCreating;
            BtnCancel.IsEnabled = true;
            ProgressOverlay.Visibility = isCreating ? Visibility.Visible : Visibility.Collapsed;
            if (EulaPanel != null)
            {
                EulaPanel.Visibility = isCreating ? Visibility.Collapsed : Visibility.Visible;
            }
            if (isCreating)
            {
                BtnCreate.Content = L.T("Creating...");
                PrgDownload.IsIndeterminate = true;
                PrgDownload.Value = 0;
                TxtProgress.Text = L.T("Preparing server files...");
            }
            else
            {
                BtnCreate.Content = L.T("Create and Download");
                PrgDownload.IsIndeterminate = false;
            }

            UpdateCreateButtonState();
        }

        private void UpdateCreateButtonState()
        {
            BtnCreate.IsEnabled =
                !_isCreating &&
                !_isLoadingVersions &&
                ChkAcceptEula.IsChecked == true &&
                CmbVersion.SelectedItem is MinecraftVersion;
        }

        private void ClearError()
        {
            TxtError.Text = string.Empty;
            ErrorCallout.Visibility = Visibility.Collapsed;
        }

        private void ShowError(string message)
        {
            TxtError.Text = message;
            ErrorCallout.Visibility = Visibility.Visible;
        }

        private string GetSelectedServerType()
        {
            if (CmbServerType.SelectedItem is ComboBoxItem item)
            {
                return item.Tag?.ToString() ?? item.Content?.ToString() ?? "Vanilla";
            }
            return "Vanilla";
        }

        private static void CleanupGeyserFiles(string instancePath)
        {
            // Remove any partial Geyser/Floodgate JARs from both possible target directories
            string[] targetDirs = { "plugins", "mods" };
            string[] geyserFiles = { "Geyser.jar", "Geyser.jar.partial", "Floodgate.jar", "Floodgate.jar.partial" };

            foreach (string dir in targetDirs)
            {
                string dirPath = Path.Combine(instancePath, dir);
                if (!Directory.Exists(dirPath)) continue;

                foreach (string fileName in geyserFiles)
                {
                    string filePath = Path.Combine(dirPath, fileName);
                    try { if (File.Exists(filePath)) File.Delete(filePath); } catch { }
                }
            }

            // Also remove the connect guide
            try
            {
                string guidePath = Path.Combine(instancePath, "BEDROCK-CONNECT.txt");
                if (File.Exists(guidePath)) File.Delete(guidePath);
            }
            catch { }
        }

        private async Task CleanupFailedInstanceAsync(string? folderName, string? instancePath)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(folderName))
                {
                    await _instanceManager.DeleteInstanceAsync(folderName);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(instancePath) && Directory.Exists(instancePath))
                {
                    await PocketMC.Domain.Storage.FileUtils.CleanDirectoryAsync(instancePath);
                }
            }
            catch (Exception cleanupEx)
            {
                _logger.LogWarning(cleanupEx, "Failed to clean up the partially created instance at {InstancePath}.", instancePath);
            }
        }

        private bool NavigateToDashboard()
        {
            return _navigationService.NavigateToDashboard();
        }

        private void MinecraftEulaLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = e.Uri.AbsoluteUri,
                    UseShellExecute = true
                });
                e.Handled = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to open the Minecraft EULA link.");
                ShowError(L.T("PocketMC could not open the Minecraft EULA link right now."));
            }
        }



        private static string FormatMegabytes(long bytes)
        {
            double megabytes = bytes / 1024d / 1024d;
            return $"{megabytes:0.0} MB";
        }

        /// <summary>Moves the staged tree into the instance folder without clobbering existing files.</summary>
        private static void MoveDirectoryContents(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string entry in Directory.EnumerateFileSystemEntries(sourceDir))
            {
                string target = Path.Combine(destinationDir, Path.GetFileName(entry));
                if (Directory.Exists(entry))
                {
                    if (Directory.Exists(target) || File.Exists(target))
                    {
                        throw new IOException($"Cannot stage Bedrock server files: '{target}' already exists.");
                    }

                    Directory.Move(entry, target);
                }
                else
                {
                    File.Move(entry, target, overwrite: false);
                }
            }
        }

        private IServerSoftwareProvider GetProvider(string serverType)
        {
            if (string.Equals(serverType, "Paper", StringComparison.OrdinalIgnoreCase))
            {
                return _paperProvider;
            }

            if (string.Equals(serverType, "Fabric", StringComparison.OrdinalIgnoreCase))
            {
                return _fabricProvider;
            }

            if (string.Equals(serverType, "Forge", StringComparison.OrdinalIgnoreCase))
            {
                return _forgeProvider;
            }

            if (string.Equals(serverType, "NeoForge", StringComparison.OrdinalIgnoreCase))
            {
                return _neoForgeProvider;
            }

            if (serverType.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase))
            {
                return _bedrockProvider;
            }

            if (serverType.StartsWith("Pocketmine", StringComparison.OrdinalIgnoreCase))
            {
                return _pocketmineProvider;
            }

            return _vanillaProvider;
        }

        private void OnPagePreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_isForwardingMouseWheel || e.OriginalSource is not DependencyObject source)
                return;

            // 1. Never intercept if a ScrollBar thumb is being dragged
            if (FindAncestor<ScrollBar>(source) != null)
                return;

            // 2. Skip if inside an OPEN ComboBox dropdown (let it scroll its own list)
            var comboBox = FindAncestor<ComboBox>(source);
            if (comboBox?.IsDropDownOpen == true)
                return;

            // 3. Skip if inside a Popup (ComboBox dropdown popup, tooltip, etc.)
            if (FindAncestor<Popup>(source) != null)
                return;

            // 4. Forward the scroll to Scroller ScrollViewer
            if (Scroller == null || Scroller.ScrollableHeight <= 0)
                return;

            e.Handled = true;

            try
            {
                _isForwardingMouseWheel = true;
                // Scroll by 3 lines per notch for responsive feel
                int steps = Math.Max(1, Math.Abs(e.Delta) / Mouse.MouseWheelDeltaForOneLine) * 3;
                for (int i = 0; i < steps; i++)
                {
                    if (e.Delta > 0)
                        Scroller.LineUp();
                    else
                        Scroller.LineDown();
                }
            }
            finally
            {
                _isForwardingMouseWheel = false;
            }
        }

        public bool HandleBackNavigation()
        {
            var focused = FocusManager.GetFocusedElement(Window.GetWindow(this));
            if (focused is System.Windows.Controls.Primitives.TextBoxBase ||
                focused is System.Windows.Controls.PasswordBox)
            {
                return false;
            }

            BtnBack_Click(BtnCancel, new RoutedEventArgs());
            return true;
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match)
                    return match;
                DependencyObject? visualParent = null;
                try { visualParent = VisualTreeHelper.GetParent(current); } catch { }
                current = visualParent ?? LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private void DisableParentScrollViewer(DependencyObject obj)
        {
            var parent = VisualTreeHelper.GetParent(obj);
            while (parent != null)
            {
                if (parent is ScrollViewer sv)
                {
                    sv.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                }
                parent = VisualTreeHelper.GetParent(parent);
            }
        }

        internal static string ResolveInitialLevelType(string levelTypeTag, bool isBedrockOrPocketMine, string? minecraftVersion)
        {
            string normalized = (levelTypeTag ?? "default").Trim().ToLowerInvariant();
            if (isBedrockOrPocketMine)
            {
                return normalized == "flat" ? "FLAT" : "DEFAULT";
            }

            bool usesNamespacedTypes = true;
            if (PocketMC.Infrastructure.Java.JavaRuntimeResolver.TryParseVersion(minecraftVersion, out var parsed) &&
                parsed < new Version(1, 19))
            {
                usesNamespacedTypes = false;
            }

            return normalized switch
            {
                "flat" => usesNamespacedTypes ? "minecraft:flat" : "flat",
                "large_biomes" => usesNamespacedTypes ? "minecraft:large_biomes" : "largeBiomes",
                "amplified" => usesNamespacedTypes ? "minecraft:amplified" : "amplified",
                _ => usesNamespacedTypes ? "minecraft:normal" : "default"
            };
        }
    }
}

