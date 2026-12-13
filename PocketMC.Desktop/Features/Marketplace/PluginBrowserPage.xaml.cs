using PocketMC.Domain.Security;
using PocketMC.Domain.Storage;
using PocketMC.Desktop.Localization;
using PocketMC.Domain.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Desktop.Features.Marketplace.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Domain.Models;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Application.Services.Mods;
using PocketMC.Application.Interfaces.Instances;
using PocketMC.Infrastructure.Instances.Providers;
using Wpf.Ui.Controls;
using System.Collections.ObjectModel;
using PocketMC.Infrastructure.Security;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;

namespace PocketMC.Desktop.Features.Marketplace
{
    public partial class PluginBrowserPage : Page
    {
        private readonly IAppNavigationService _navigationService;
        private readonly ModrinthService _modrinth;
        private readonly CurseForgeService _curseForge;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly MarketplaceFileInstaller _fileInstaller;
        private readonly string? _serverDir;
        private readonly string _mcVersion;
        private readonly string _projectType;
        private readonly bool _isModpackMode;
        private readonly Action? _onCompleted;
        private readonly EngineCompatibility _compat;
        private readonly ObservableCollection<MarketplaceItemViewModel> _results = new();
        private int _currentOffset = 0;
        private bool _isLoadingMore = false;
        private bool _hasMoreResults = true;
        private System.Threading.CancellationTokenSource? _searchCts;
        private int _searchGeneration;

        public event Action<string>? OnModpackDownloaded;

        private readonly DependencyResolverService _resolver;
        private readonly AddonManifestService _manifestService;

        public PluginBrowserPage(
            IAppNavigationService navigationService,
            ModrinthService modrinth,
            CurseForgeService curseForge,
            DependencyResolverService resolver,
            AddonManifestService manifestService,
            IHttpClientFactory httpClientFactory,
            MarketplaceFileInstaller fileInstaller,
            string? serverDir,
            string mcVersion,
            string projectType,
            Action? onCompleted = null,
            EngineCompatibility? compat = null)
        {
            InitializeComponent();
            _navigationService = navigationService;
            _modrinth = modrinth;
            _curseForge = curseForge;
            _resolver = resolver;
            _manifestService = manifestService;
            _httpClientFactory = httpClientFactory;
            _fileInstaller = fileInstaller;
            _serverDir = serverDir;
            _mcVersion = mcVersion;
            _projectType = projectType;
            _isModpackMode = projectType.Contains("modpack");
            _onCompleted = onCompleted;
            _compat = compat ?? new EngineCompatibility("Vanilla");
            ListResults.ItemsSource = _results;

            string baseTitle = _isModpackMode ? "Modpack Marketplace" : (_projectType.Contains("plugin") ? "Plugin Marketplace" : "Mod Marketplace");
            if (_compat.Family == EngineFamily.Bedrock) baseTitle = L.T("Bedrock Add-Ons Marketplace");
            if (_compat.Family == EngineFamily.Pocketmine)
            {
                baseTitle = L.T("Pocketmine Plugins");
                CmbSource.Items.Clear();
            }
            TxtTitle.Text = baseTitle;
            TxtMcVersion.Text = MarketplaceFilterFormatter.FormatCompatibilityLabel(_compat.ServerType, _mcVersion);
            TxtMcVersion.ToolTip = MarketplaceFilterFormatter.FormatCompatibilityTooltip(_compat.ServerType, _mcVersion);
            IconMcVersion.ToolTip = TxtMcVersion.ToolTip;

            if (_isModpackMode) TxtSearch.PlaceholderText = L.T("Search modpacks...");
            else if (_compat.Family == EngineFamily.Bedrock) TxtSearch.PlaceholderText = L.T("Search Bedrock Add-Ons...");
            else if (_compat.Family == EngineFamily.Pocketmine && _projectType.Contains("plugin")) TxtSearch.PlaceholderText = L.T("Search Pocketmine plugins (*.phar)...");
            else if (_projectType.Contains("plugin")) TxtSearch.PlaceholderText = L.T("Search Spigot/Paper plugins...");
            else if (_projectType.Contains("mod"))
            {
                string loaderLabel = string.IsNullOrWhiteSpace(_compat.LoaderName) ? "mods" : $"{ToDisplayLoader(_compat.LoaderName)} mods";
                TxtSearch.PlaceholderText = L.F("Search {0}...", loaderLabel);
            }
            else TxtSearch.PlaceholderText = L.T("Search mods...");

            if (_isModpackMode)
            {
                TxtMcVersion.Visibility = Visibility.Collapsed;
                IconMcVersion.Visibility = Visibility.Collapsed;
                
                BtnLocalImport.Visibility = Visibility.Visible;
                TxtLoaderLabel.Visibility = Visibility.Visible;
                CmbLoader.Visibility = Visibility.Visible;
                TxtMcVersionLabel.Visibility = Visibility.Visible;
                CmbMcVersion.Visibility = Visibility.Visible;
            }

            Loaded += async (s, e) =>
            {
                if (_serverDir != null)
                {
                    // Run sync in the background so it doesn't block the UI loading
                    _ = Task.Run(() => _manifestService.SyncManifestAsync(_serverDir, _modrinth, _compat));
                }
                
                if (_isModpackMode)
                {
                    await LoadVersionsForLoaderAsync();
                }
                else
                {
                    await RefreshResultsAsync();
                }
            };
            ScrollViewerHelper.EnableMouseWheelScrolling(this, ResultsScrollViewer);
            Unloaded += (s, e) => ScrollViewerHelper.DisableMouseWheelScrolling(this);
            KeyDown += PluginBrowserPage_KeyDown;
        }


        private static string ToDisplayLoader(string loader)
        {
            return loader.ToLowerInvariant() switch
            {
                "neoforge" => "NeoForge",
                "fabric" => "Fabric",
                "forge" => "Forge",
                "quilt" => "Quilt",
                _ => loader
            };
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            _navigationService.NavigateBack();
        }

        private async void RefreshList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
            {
                if (CmbSort != null && CmbSource != null)
                {
                    CmbSort.IsEnabled = (CmbSource.SelectedIndex == 0);
                }
                await RefreshResultsAsync();
            }
        }

        private async void CmbLoader_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
            {
                await LoadVersionsForLoaderAsync();
            }
        }

        private async Task LoadVersionsForLoaderAsync()
        {
            if (CmbLoader.SelectedItem is not ComboBoxItem item) return;
            string loader = item.Tag?.ToString() ?? "";
            var services = ((App)System.Windows.Application.Current).Services;
            
            IServerSoftwareProvider provider = loader switch
            {
                "fabric" => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<PocketMC.Infrastructure.Instances.Providers.FabricProvider>(services),
                "forge" => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<PocketMC.Infrastructure.Instances.Providers.ForgeProvider>(services),
                "neoforge" => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<PocketMC.Infrastructure.Instances.Providers.NeoForgeProvider>(services),
                _ => Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<PocketMC.Infrastructure.Instances.Providers.VanillaProvider>(services)
            };

            var versions = await provider.GetAvailableVersionsAsync();
            var list = new List<MinecraftVersion> { new MinecraftVersion { Id = "Any" } };
            list.AddRange(versions.Where(v => v.Type == "release"));
            
            CmbMcVersion.ItemsSource = list;
            CmbMcVersion.SelectedIndex = 0;
            // Setting SelectedIndex = 0 will trigger RefreshList_SelectionChanged, so we don't need to call RefreshResultsAsync here manually.
        }

        private async void BtnLocalImport_Click(object sender, RoutedEventArgs e)
        {
            var dialogService = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<PocketMC.Desktop.Core.Interfaces.IDialogService>(((App)System.Windows.Application.Current).Services);
            var file = await dialogService.OpenFileDialogAsync("Select Modpack Archive", "Modpack Files (*.zip;*.mrpack)|*.zip;*.mrpack|ZIP Files (*.zip)|*.zip|Modrinth Packs (*.mrpack)|*.mrpack");
            if (file != null)
            {
                OnModpackDownloaded?.Invoke(file);
                _navigationService.NavigateBack();
            }
        }

        private async Task RefreshResultsAsync(bool append = false)
        {
            int generation = append
                ? _searchGeneration
                : System.Threading.Interlocked.Increment(ref _searchGeneration);

            if (!append)
            {
                _currentOffset = 0;
                _results.Clear();
                ProgressSearching.Visibility = Visibility.Visible;
                EmptyStatePanel.Visibility = Visibility.Collapsed;
                CurseForgeKeyPanel.Visibility = Visibility.Collapsed;
                ResultsScrollViewer.Visibility = Visibility.Visible;
                ListResults.Visibility = Visibility.Collapsed;
            }

            CurseForgeApiKeyException? keyError = null;

            try
            {
                bool isCurseForge = CmbSource.SelectedItem is ComboBoxItem c && c.Content.ToString() == "CurseForge";
                string query = TxtSearch.Text ?? "";
                string sort = (CmbSort.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "relevance";

                List<ModrinthHit> hits;
                string mcVersionArg = (_compat.Family == EngineFamily.Bedrock || _compat.Family == EngineFamily.Pocketmine) ? "" : _mcVersion;
                IReadOnlyList<string> loaderNames = _compat.CompatibleLoaderNames;
                string loaderArg = _compat.LoaderName;

                if (!_isModpackMode && _compat.SupportsMods && _compat.SupportsPlugins)
                {
                    if (_projectType.Contains("plugin", StringComparison.OrdinalIgnoreCase))
                    {
                        loaderNames = new[] { "spigot", "bukkit" };
                        loaderArg = "spigot";
                    }
                    else if (_projectType.Contains("mod", StringComparison.OrdinalIgnoreCase))
                    {
                        loaderNames = new[] { "forge" };
                        loaderArg = "forge";
                    }
                }

                if (_isModpackMode)
                {
                    var selectedMc = CmbMcVersion.SelectedItem as MinecraftVersion;
                    mcVersionArg = (selectedMc != null && selectedMc.Id != "Any") ? selectedMc.Id : "";

                    string selectedLoader = (CmbLoader.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(selectedLoader))
                    {
                        loaderNames = new List<string> { selectedLoader };
                        loaderArg = selectedLoader;
                    }
                    else
                    {
                        loaderNames = new List<string>();
                        loaderArg = "";
                    }
                }

                if (isCurseForge)
                {
                    // Standard CurseForge uses 432 for Java. If it's bedrock, we override type to '6945' inside the CurseForgeService search...
                    hits = await _curseForge.SearchAsync(_compat.Family == EngineFamily.Bedrock ? "6945" : _projectType, mcVersionArg, loaderArg, query, _currentOffset);
                }
                else
                {
                    hits = await _modrinth.SearchAsync(_projectType, mcVersionArg, loaderNames, sort, query, _currentOffset);
                }

                if (generation != _searchGeneration) return;

                foreach (var hit in hits)
                {
                    if (!_results.Any(r => r.Slug == hit.Slug))
                    {
                        var vm = new MarketplaceItemViewModel
                        {
                            Title = hit.Title,
                            Description = hit.Description,
                            IconUrl = hit.IconUrl,
                            Downloads = hit.Downloads,
                            Slug = hit.Slug,
                            ProjectId = hit.ProjectId,
                            Provider = isCurseForge ? "CurseForge" : "Modrinth"
                        };

                        if (_serverDir != null)
                        {
                            bool installed = await _manifestService.IsInstalledAsync(_serverDir, vm.Provider, vm.ProjectId, _compat, vm.Title, vm.Slug);
                            if (generation != _searchGeneration) return;
                            vm.State = installed ? InstallState.Installed : InstallState.NotInstalled;
                        }

                        _results.Add(vm);
                    }
                }

                _currentOffset += hits.Count;
                _hasMoreResults = hits.Count >= 20;
            }
            catch (CurseForgeApiKeyException ex)
            {
                keyError = ex;
            }
            catch (Exception ex)
            {
                PocketMC.Desktop.Infrastructure.AppDialog.ShowError("Search Error", L.F("Search failed: {0}", ex.Message));
            }
            finally
            {
                if (generation == _searchGeneration)
                {
                    ProgressSearching.Visibility = Visibility.Collapsed;
                }

                if (keyError != null)
                {
                    CurseForgeKeyPanel.Visibility = Visibility.Visible;
                    EmptyStatePanel.Visibility = Visibility.Collapsed;
                    ResultsScrollViewer.Visibility = Visibility.Collapsed;
                    ListResults.Visibility = Visibility.Collapsed;

                    if (keyError.IsMissingKey)
                    {
                        TxtCurseForgeKeyTitle.Text = L.T("CurseForge API Key Required");
                        TxtCurseForgeKeyDetail.Text = L.T("CurseForge requires a free API key to browse and install addons. Enter your key to continue.");
                    }
                    else
                    {
                        TxtCurseForgeKeyTitle.Text = L.T("Invalid CurseForge API Key");
                        TxtCurseForgeKeyDetail.Text = L.T("Your CurseForge API key was rejected (403 Forbidden). Please check that your key is entered correctly and has active permissions.");
                    }
                }
                else
                {
                    CurseForgeKeyPanel.Visibility = Visibility.Collapsed;
                    bool isEmpty = _results.Count == 0;
                    EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
                    ResultsScrollViewer.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
                    ListResults.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;

                    if (isEmpty)
                    {
                        string query = TxtSearch.Text?.Trim() ?? "";
                        string itemType = _isModpackMode ? "modpacks" : (_projectType.Contains("plugin") ? "plugins" : "mods");
                        if (_compat.Family == EngineFamily.Bedrock) itemType = "add-ons";
                        else if (_compat.Family == EngineFamily.Pocketmine) itemType = "pocketmine plugins";

                        if (!string.IsNullOrEmpty(query))
                        {
                            TxtEmptyStateDetail.Text = L.F("No {0} matched \"{1}\". Try checking for spelling errors or adjusting your filters.", itemType, query);
                        }
                        else
                        {
                            TxtEmptyStateDetail.Text = L.F("No {0} matched the selected filter criteria. Try selecting 'Any' for loader or version.", itemType);
                        }
                    }
                }

                if (append)
                {
                    ProgressLoadMore.Visibility = Visibility.Collapsed;
                    _isLoadingMore = false;
                }
            }
        }

        private async void BtnResetFilters_Click(object sender, RoutedEventArgs e)
        {
            _searchCts?.Cancel();
            TxtSearch.Text = "";
            if (_isModpackMode)
            {
                CmbLoader.SelectedIndex = 0;
                if (CmbMcVersion.Items.Count > 0)
                {
                    CmbMcVersion.SelectedIndex = 0;
                }
            }
            CmbSort.SelectedIndex = 0;
            await RefreshResultsAsync();
        }

        private async void BtnConfigureCurseForgeKey_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CurseForgeApiKeyDialogWindow { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.ApiKey))
            {
                if (System.Windows.Application.Current is App app)
                {
                    var appState = app.Services.GetService<ApplicationState>();
                    var settingsManager = app.Services.GetService<PocketMC.Infrastructure.Configuration.SettingsManager>();
                    if (appState != null)
                    {
                        appState.Settings.CurseForgeApiKey = dialog.ApiKey;
                        settingsManager?.Save(appState.Settings);
                    }
                }
                await RefreshResultsAsync();
            }
        }

        private async void BtnSwitchToModrinth_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in CmbSource.Items)
            {
                if (item is ComboBoxItem c && (c.Content?.ToString() == "Modrinth" || c.Tag?.ToString() == "Modrinth"))
                {
                    CmbSource.SelectedItem = item;
                    break;
                }
            }
            await RefreshResultsAsync();
        }

        private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = e.Uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
            e.Handled = true;
        }

        private async void TxtSearch_TextChanged(Wpf.Ui.Controls.AutoSuggestBox sender, Wpf.Ui.Controls.AutoSuggestBoxTextChangedEventArgs e)
        {
            if (!IsLoaded) return;
            _searchCts?.Cancel();
            _searchCts = new System.Threading.CancellationTokenSource();
            var ct = _searchCts.Token;

            try
            {
                await Task.Delay(500, ct);
                if (!ct.IsCancellationRequested)
                {
                    await RefreshResultsAsync();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async void ResultsScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange > 0)
            {
                var scrollViewer = (ScrollViewer)sender;
                if (scrollViewer.VerticalOffset + scrollViewer.ViewportHeight >= scrollViewer.ExtentHeight - 50)
                {
                    if (!_isLoadingMore && _hasMoreResults)
                    {
                        _isLoadingMore = true;
                        ProgressLoadMore.Visibility = Visibility.Visible;
                        await RefreshResultsAsync(append: true);
                    }
                }
            }
        }

        private async void BtnInstall_Click(object sender, RoutedEventArgs e)
        {
            var btn = (System.Windows.Controls.Button)sender;
            var vm = (MarketplaceItemViewModel)btn.DataContext;

            vm.IsActionEnabled = false;
            vm.State = InstallState.Installing;

            try
            {
                string projectId = vm.ProjectId;
                if (string.IsNullOrEmpty(projectId)) projectId = vm.Slug;

                string mcVersionArg = (_compat.Family == EngineFamily.Bedrock || _compat.Family == EngineFamily.Pocketmine) ? "" : (_mcVersion == "*" ? "" : _mcVersion);
                string loaderArg = _compat.LoaderName;
                EngineCompatibility compat = _compat;

                if (!_isModpackMode && _compat.SupportsMods && _compat.SupportsPlugins)
                {
                    if (_projectType.Contains("plugin", StringComparison.OrdinalIgnoreCase))
                    {
                        loaderArg = "spigot";
                        compat = new EngineCompatibility("Spigot");
                    }
                    else if (_projectType.Contains("mod", StringComparison.OrdinalIgnoreCase))
                    {
                        loaderArg = "forge";
                        compat = new EngineCompatibility("Forge");
                    }
                }

                if (_isModpackMode)
                {
                    var selectedMc = CmbMcVersion.SelectedItem as MinecraftVersion;
                    mcVersionArg = (selectedMc != null && selectedMc.Id != "Any") ? selectedMc.Id : "";

                    string selectedLoader = (CmbLoader.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";
                    if (!string.IsNullOrEmpty(selectedLoader))
                    {
                        loaderArg = selectedLoader;
                        compat = new EngineCompatibility(selectedLoader);
                    }
                    else
                    {
                        loaderArg = "";
                        compat = new EngineCompatibility("Vanilla");
                    }
                }

                IAddonProvider provider = vm.Provider switch
                {
                    "CurseForge" => _curseForge,
                    _ => _modrinth
                };
                var resolved = await _resolver.ResolveAsync(provider, _serverDir ?? "", projectId, mcVersionArg, loaderArg, compat);
                var rootResolved = resolved.FirstOrDefault();
                if (rootResolved == null || string.IsNullOrEmpty(rootResolved.DownloadUrl) || !string.IsNullOrEmpty(rootResolved.Error))
                {
                    string details = rootResolved?.Error ?? "No compatible version found.";
                    string mcMessage = string.IsNullOrEmpty(mcVersionArg) ? "" : L.F(" for Minecraft {0}", mcVersionArg);
                    PocketMC.Desktop.Infrastructure.AppDialog.ShowError(
                        "No compatible version found",
                        L.F("PocketMC could not find a compatible version of {0}{1}.{2}{3}Details: {4}", vm.Title, mcMessage, Environment.NewLine, Environment.NewLine, details));

                    vm.State = InstallState.NotInstalled;
                    vm.IsActionEnabled = true;
                    return;
                }



                // --- 2. User Confirmation ---
                var confVm = new DependencyConfirmationViewModel(resolved);
                var win = new DependencyConfirmationWindow(confVm) { Owner = Window.GetWindow(this) };
                if (win.ShowDialogWithResult() != true)
                {
                    vm.IsActionEnabled = true;
                    vm.State = InstallState.NotInstalled;
                    return;
                }

                // --- 3. Batch Installation ---
                var itemsToInstall = resolved.Where(d => d.IsSelected).Select(item => new AddonInstallRowViewModel
                {
                    ResolvedItem = item
                }).ToList();

                var installDialog = new AddonInstallDialogWindow();
                installDialog.SetItems(itemsToInstall);
                installDialog.InstallAction = async (row, progress, ct) =>
                {
                    var item = row.ResolvedItem;
                    bool isRoot = item.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase);
                    string? title = isRoot ? vm.Title : item.ProjectTitle;
                    string? icon = isRoot ? vm.IconUrl : null;
                    string? disp = isRoot ? vm.Title : item.ProjectTitle;

                    await InstallSingleFileAsync(item.DownloadUrl, item.FileName, vm.Provider, item.ProjectId, item.VersionId ?? "", item.Hash, item.HashType, title, icon, disp, item.ClientSide, item.ServerSide, isRoot ? vm.Slug : null, progress, ct, item.TargetLocation, item.SelectedLoader);
                };

                installDialog.OnAllInstallsCompleted = () =>
                {
                    if (installDialog.AnyInstalled)
                    {
                        vm.State = InstallState.Installed;
                        _onCompleted?.Invoke();
                    }
                    else
                    {
                        vm.State = InstallState.NotInstalled;
                    }
                    vm.IsActionEnabled = true;
                    if (_isModpackMode)
                    {
                        installDialog.Close();
                    }
                };

                installDialog.Owner = Window.GetWindow(this);
                installDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                PocketMC.Desktop.Infrastructure.AppDialog.ShowError(L.T("Error"), L.F("Install failed: {0}", ex.Message));
                vm.State = InstallState.Failed;
                vm.IsActionEnabled = true;
            }
        }



        private async Task InstallSingleFileAsync(
            string url,
            string fileName,
            string providerName,
            string projectId,
            string versionId,
            string? hash,
            string? hashType,
            string? projectTitle = null,
            string? iconUrl = null,
            string? displayName = null,
            string? clientSide = null,
            string? serverSide = null,
            string? projectSlug = null,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken cancellationToken = default,
            string? targetLocation = null,
            string? selectedLoader = null)
        {
            if (_serverDir == null && !_isModpackMode) return;
            string safeFileName = MarketplaceDownloadPolicy.RequireCompatibleFileName(fileName, _compat, _isModpackMode);
            bool isPluginInstall = (string.Equals(targetLocation, "plugins/", StringComparison.OrdinalIgnoreCase) && _compat.SupportsPlugins) ||
                                   (_projectType.Contains("plugin", StringComparison.OrdinalIgnoreCase) && _compat.SupportsPlugins &&
                                    !string.Equals(targetLocation, "mods/", StringComparison.OrdinalIgnoreCase));

            string destFile;
            if (_isModpackMode)
            {
                destFile = PathSafety.ValidateContainedPath(Path.GetTempPath(), safeFileName)
                    ?? throw new InvalidOperationException(L.F("Invalid marketplace download file name '{0}'.", safeFileName));
            }
            else
            {
                string subDir = isPluginInstall
                    ? "plugins"
                    : (string.Equals(targetLocation, "mods/", StringComparison.OrdinalIgnoreCase) && _compat.SupportsMods
                        ? "mods"
                        : _compat.PrimaryAddonSubDir);
                string destDir = PathSafety.ValidateContainedPath(_serverDir!, subDir)
                    ?? throw new InvalidOperationException(L.F("Invalid add-on directory '{0}'.", subDir));
                if (!Directory.Exists(destDir)) Directory.CreateDirectory(destDir);
                destFile = PathSafety.ValidateContainedPath(destDir, safeFileName)
                    ?? throw new InvalidOperationException(L.F("Invalid marketplace add-on file name '{0}'.", safeFileName));
            }

            await _fileInstaller.InstallAsync(url, destFile, hash, hashType, progress, cancellationToken);
            
            if (!_isModpackMode)
            {
                IReadOnlyList<string> metadataWarnings = MarketplaceArchiveInspector.InspectServerCompatibilityWarnings(destFile, isPlugin: isPluginInstall);
                if (metadataWarnings.Count > 0)
                {
                    File.Delete(destFile);
                    throw new InvalidOperationException(metadataWarnings[0]);
                }

                if (MarketplaceArchiveInspector.IsClientOnlyAddon(destFile))
                {
                    File.Delete(destFile);
                    throw new InvalidOperationException("Client-side only mods cannot be installed on a server.");
                }
            }

            if (_isModpackMode)
            {
                // Dispatch to UI thread to safely show Modpack Dialog
                _ = System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    OnModpackDownloaded?.Invoke(destFile);
                    _navigationService.NavigateBack();
                });
                return;
            }

            // Register in manifest if not modpack
            if (_serverDir != null)
            {
                await _manifestService.RegisterInstallAsync(
                    _serverDir,
                    providerName,
                    projectId,
                    versionId,
                    safeFileName,
                    projectTitle,
                    iconUrl,
                    displayName,
                    clientSide,
                    serverSide,
                    hash,
                    hashType,
                    _mcVersion,
                    string.IsNullOrWhiteSpace(selectedLoader) ? _compat.LoaderName : selectedLoader,
                    downloadUrl: url,
                    projectSlug: projectSlug);
            }
        }

        private async void PluginBrowserPage_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                TxtSearch.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.F5 || (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control))
            {
                await RefreshResultsAsync();
                e.Handled = true;
            }
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(TxtSearch.Text))
                {
                    TxtSearch.Text = string.Empty;
                }
                else
                {
                    Keyboard.ClearFocus();
                }
                e.Handled = true;
            }
        }
    }
}

