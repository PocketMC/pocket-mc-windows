using PocketMC.Infrastructure.Configuration;
using PocketMC.Infrastructure.Storage;
using PocketMC.Application.Services.Setup;
using PocketMC.Desktop.Core.Interfaces;
using System;
using System.IO;
using System.Linq;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Infrastructure.Tunnel;
using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Application.Interfaces;
using PocketMC.RemoteControl.Services;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Features.Intelligence;
using PocketMC.Application.Interfaces.AI;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.OS;
using PocketMC.Infrastructure.Power;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Shell;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Infrastructure.Diagnostics;
using PocketMC.Desktop.Localization;

namespace PocketMC.Desktop.Features.Setup
{
    public class DependencyHealthItem
    {
        public string Name { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public System.Windows.Media.Brush ColorBrush { get; set; } = System.Windows.Media.Brushes.White;
        public string Details { get; set; } = string.Empty;
    }

    public class AiModelInfo
    {
        public string ModelName { get; }

        public AiModelInfo(string modelName)
        {
            ModelName = modelName;
        }

        public override string ToString() => ModelName;
    }

    public partial class AppSettingsPage : Page
    {
        private readonly ApplicationState _applicationState;
        private readonly SettingsManager _settingsManager;
        private readonly SettingsBackupService _settingsBackupService;
        private readonly IDialogService _dialogService;
        private readonly ILlmProviderFactory _aiProviderFactory;
        private readonly UpdateService _updateService;
        private readonly PocketMC.Infrastructure.Diagnostics.DiagnosticReportingService _diagnosticService;
        private readonly PocketMC.Infrastructure.Diagnostics.DependencyHealthMonitor _healthMonitor;
        private readonly IDiscordRpcService _discordRpcService;
        private readonly WindowsStartupService _windowsStartupService;
        private readonly ServerSleepPreventionCoordinator _sleepPreventionCoordinator;
        private readonly AccentColorService _accentColorService;
        private readonly InstanceRegistry _registry;
        private readonly IServerLifecycleService _serverLifecycleService;
        private readonly PlayitAgentService _playitAgentService;
        private readonly IOllamaService _ollamaService;
        private bool _isLocalOllamaAvailable;
        private System.Windows.Threading.DispatcherTimer? _blurDebounceTimer;
        private bool _isInitializing = true;
        private static readonly (string Name, string Hex)[] AccentColorPresets =
        {
            ("Blue", "#0078D4"),
            ("Dark Blue", "#003E92"),
            ("Teal", "#008272"),
            ("Cyan", "#0099BC"),
            ("PocketMC Green", "#008B00"),
            ("Emerald", "#10893E"),
            ("Yellow", "#986F0B"),
            ("Orange", "#CA5010"),
            ("Red", "#D13438"),
            ("Rose", "#E3008C"),
            ("Purple", "#744DA9"),
            ("Violet", "#B146C2"),
            ("Slate", "#647687"),
            ("Steel", "#525E7D"),
            ("Gold", "#C19C00"),
            ("Coral", "#E74856")
        };

        public static readonly DependencyProperty IsLoadingProperty =
            DependencyProperty.Register(nameof(IsLoading), typeof(bool), typeof(AppSettingsPage), new PropertyMetadata(true));

        public bool IsLoading
        {
            get => (bool)GetValue(IsLoadingProperty);
            set => SetValue(IsLoadingProperty, value);
        }

        public CloudBackupSettingsViewModel CloudBackups { get; }

        public AppSettingsPage(
            ApplicationState applicationState,
            SettingsManager settingsManager,
            SettingsBackupService settingsBackupService,
            IDialogService dialogService,
            ILlmProviderFactory aiProviderFactory,
            UpdateService updateService,
            PocketMC.Infrastructure.Diagnostics.DiagnosticReportingService diagnosticService,
            PocketMC.Infrastructure.Diagnostics.DependencyHealthMonitor healthMonitor,
            CloudBackupSettingsViewModel cloudBackups,
            WindowsStartupService windowsStartupService,
            IDiscordRpcService discordRpcService,
            ServerSleepPreventionCoordinator sleepPreventionCoordinator,
            AccentColorService accentColorService,
            InstanceRegistry registry,
            IServerLifecycleService serverLifecycleService,
            PlayitAgentService playitAgentService,
            IOllamaService ollamaService)
        {
            InitializeComponent();
            _applicationState = applicationState;
            _settingsManager = settingsManager;
            _settingsBackupService = settingsBackupService;
            _dialogService = dialogService;
            _aiProviderFactory = aiProviderFactory;
            _updateService = updateService;
            _diagnosticService = diagnosticService;
            _healthMonitor = healthMonitor;
            _windowsStartupService = windowsStartupService;
            _discordRpcService = discordRpcService;
            _sleepPreventionCoordinator = sleepPreventionCoordinator;
            _accentColorService = accentColorService;
            _registry = registry;
            _serverLifecycleService = serverLifecycleService;
            _playitAgentService = playitAgentService;
            _ollamaService = ollamaService;
            CloudBackups = cloudBackups;

            Loaded += AppSettingsPage_Loaded;
            Unloaded += AppSettingsPage_Unloaded;
        }

        private void AppSettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            IsLoading = true;
            ScrollViewerHelper.EnableMouseWheelScrolling(this, MainScrollViewer);
            ScrollViewerHelper.DisableAncestorScrollViewers(this);

            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                LoadSettingsIntoUI();

                _healthMonitor.HealthChanged += UpdateDependencyHealth;
                _accentColorService.AccentChanged += OnServiceAccentChanged;
                UpdateDependencyHealth();

                IsLoading = false;
            }));
        }

        private void LoadSettingsIntoUI()
        {
            _isInitializing = true;
            RootDirectoryPathInput.Text = _applicationState.Settings.AppRootPath ?? "";
            CurseForgeKeyInput.Password = _applicationState.Settings.CurseForgeApiKey ?? "";

            // Setup Backdrop Combo
            BackdropCombo.Items.Clear();
            if (Environment.OSVersion.Version.Build >= 22000)
            {
                BackdropCombo.Items.Add(new ComboBoxItem { Content = L.T("Mica (Windows 11)"), Tag = "Mica" });
                BackdropCombo.Items.Add(new ComboBoxItem { Content = "Acrylic", Tag = "Acrylic" });
            }
            BackdropCombo.Items.Add(new ComboBoxItem { Content = L.T("Wallpaper Blur"), Tag = "FakeMica" });
            BackdropCombo.Items.Add(new ComboBoxItem { Content = L.T("Solid Dark"), Tag = "Dark" });
            BackdropCombo.Items.Add(new ComboBoxItem { Content = L.T("Solid Light"), Tag = "Light" });

            string savedBackdrop = _applicationState.Settings.WindowBackdrop ?? "Acrylic";
            foreach (ComboBoxItem item in BackdropCombo.Items)
            {
                if (item.Tag?.ToString() == savedBackdrop)
                {
                    BackdropCombo.SelectedItem = item;
                    break;
                }
            }

            if (BackdropCombo.SelectedItem == null && BackdropCombo.Items.Count > 0)
            {
                BackdropCombo.SelectedIndex = 0;
            }

            // Initialize custom background panel state
            UpdateCustomBackgroundPanelVisibility();
            UpdateCustomBackgroundUI();
            InitializeWallpaperEffects();
            InitializeUiScaling();
            InitializeAccentColorSection();

            // Set initial state
            ExternalBackupPathInput.Text = _applicationState.Settings.ExternalBackupDirectory ?? "";
            ToggleStartWithWindows.IsChecked = _applicationState.Settings.StartWithWindows;
            ToggleStartMinimizedToTray.IsChecked = _applicationState.Settings.StartMinimizedToTray;
            ToggleStartMinimizedToTray.IsEnabled = _applicationState.Settings.StartWithWindows;
            ToggleMinimizeToTrayOnClose.IsChecked = _applicationState.Settings.MinimizeToTrayOnClose;
            ToggleKeepComputerAwakeWhileServersRunning.IsChecked = _applicationState.Settings.KeepComputerAwakeWhileServersRunning;
            ToggleTelemetry.IsChecked = _applicationState.Settings.EnableTelemetry;

            // AI Settings
            AiApiKeyInput.Password = _applicationState.Settings.GetCurrentAiKey() ?? "";

            var initialProviderType = _aiProviderFactory.ParseProvider(_applicationState.Settings.AiProvider ?? "Gemini");
            var (initialDefaultModel, initialDefaultEndpoint) = _aiProviderFactory.GetProviderDefaults(initialProviderType);

            if (OllamaModeCombo != null && initialProviderType == AiProviderType.Ollama)
            {
                var isCloud = string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);
                OllamaModeCombo.SelectedIndex = isCloud ? 1 : 0;
                if (isCloud)
                {
                    initialDefaultEndpoint = "https://ollama.com/api/chat";
                    initialDefaultModel = "deepseek-v4.1-flash";
                }
            }

            PopulateModelsForProvider(initialProviderType);
            SetSelectedModel(_applicationState.Settings.GetCurrentAiModel() ?? initialDefaultModel);

            AiEndpointUrlInput.Text = _applicationState.Settings.GetCurrentAiEndpoint() ?? initialDefaultEndpoint;

            UpdateAiApiKeyUI(initialProviderType);

            ToggleAiSummarization.IsChecked = _applicationState.Settings.EnableAiSummarization;
            ToggleAutoSummarize.IsChecked = _applicationState.Settings.AlwaysAutoSummarize;

            // Set provider combo selection
            var savedProvider = _applicationState.Settings.AiProvider ?? "Gemini";
            var providerType = _aiProviderFactory.ParseProvider(savedProvider);
            var displayName = _aiProviderFactory.GetDisplayName(providerType);
            for (int i = 0; i < AiProviderCombo.Items.Count; i++)
            {
                if (AiProviderCombo.Items[i] is ComboBoxItem item && item.Content?.ToString() == displayName)
                {
                    AiProviderCombo.SelectedIndex = i;
                    break;
                }
            }

            // Discord RPC
            ToggleDiscordRpc.IsChecked = _applicationState.Settings.DiscordRpc.Enabled;
            ToggleDiscordShowIdle.IsChecked = _applicationState.Settings.DiscordRpc.ShowIdle;
            ToggleDiscordShowServerName.IsChecked = _applicationState.Settings.DiscordRpc.ShowServerName;
            ToggleDiscordShowPlayerCount.IsChecked = _applicationState.Settings.DiscordRpc.ShowPlayerCount;
            ToggleDiscordShowServerAddress.IsChecked = _applicationState.Settings.DiscordRpc.ShowServerAddress;
            ToggleDiscordShowVersionAndEngine.IsChecked = !_applicationState.Settings.DiscordRpc.ShowServerAddress && _applicationState.Settings.DiscordRpc.ShowVersionAndEngine;
            ToggleDiscordShowSoftwareIcon.IsChecked = _applicationState.Settings.DiscordRpc.ShowSoftwareIcon;
            ToggleDiscordShowDownloadButton.IsChecked = _applicationState.Settings.DiscordRpc.ShowDownloadButton;
            UpdateDiscordRpcPreview();

            // Notifications
            ToggleServerOnlineNotifications.IsChecked = _applicationState.Settings.EnableServerOnlineNotifications;
            ToggleServerRebootNotifications.IsChecked = _applicationState.Settings.EnableServerRebootNotifications;
            ToggleAgentConnectNotifications.IsChecked = _applicationState.Settings.EnableAgentConnectNotifications;
            ToggleRemoteControlNotifications.IsChecked = _applicationState.Settings.EnableRemoteControlNotifications;
            ToggleAiSummaryNotifications.IsChecked = _applicationState.Settings.EnableAiSummaryNotifications;

            // Language & Region
            LoadLanguageOptions();

            // Downloads & Mirrors
            DownloadMirrorsToggle.IsChecked = _applicationState.Settings.UseDownloadMirrors;
            CustomDownloadMirrorInput.IsEnabled = _applicationState.Settings.UseDownloadMirrors;
            CustomDownloadMirrorInput.Text = _applicationState.Settings.CustomDownloadMirror ?? string.Empty;
            LoadDownloadTuningOptions();

            _isInitializing = false;
        }

        private void LoadLanguageOptions()
        {
            var options = LocalizationService.Instance.Languages.ToList();
            LanguageCombo.ItemsSource = options;

            var preference = _applicationState.Settings.Language ?? LocalizationService.SystemPreference;
            LanguageCombo.SelectedItem = options.FirstOrDefault(o => string.Equals(o.Tag, preference, StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault(o => string.Equals(o.Tag, LocalizationService.SystemPreference, StringComparison.OrdinalIgnoreCase));
        }

        private void LoadDownloadTuningOptions()
        {
            var threadOptions = new List<int> { 1, 2, 4, 8, 16, 32, 64, 128 };
            int threads = Math.Clamp(_applicationState.Settings.DownloadThreads, DownloadTuning.MinThreads, DownloadTuning.MaxThreads);
            if (!threadOptions.Contains(threads)) threadOptions.Add(threads);
            threadOptions.Sort();
            DownloadThreadsCombo.ItemsSource = threadOptions;
            DownloadThreadsCombo.SelectedItem = threads;

            var concurrencyOptions = new List<int> { 1, 2, 3, 4, 6, 8 };
            int concurrency = Math.Clamp(_applicationState.Settings.DownloadConcurrency, DownloadTuning.MinConcurrency, DownloadTuning.MaxConcurrency);
            if (!concurrencyOptions.Contains(concurrency)) concurrencyOptions.Add(concurrency);
            concurrencyOptions.Sort();
            DownloadConcurrencyCombo.ItemsSource = concurrencyOptions;
            DownloadConcurrencyCombo.SelectedItem = concurrency;
        }

        private void DownloadThreadsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || DownloadThreadsCombo.SelectedItem is not int value) return;

            var settings = _applicationState.Settings;
            if (settings.DownloadThreads == value) return;

            int previous = settings.DownloadThreads;
            settings.DownloadThreads = value;
            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.DownloadThreads = previous;
                DownloadThreadsCombo.SelectedItem = previous;
                _dialogService.ShowMessage(L.T("Settings Error"), ex.Message, DialogType.Error);
            }
        }

        private void DownloadConcurrencyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || DownloadConcurrencyCombo.SelectedItem is not int value) return;

            var settings = _applicationState.Settings;
            if (settings.DownloadConcurrency == value) return;

            int previous = settings.DownloadConcurrency;
            settings.DownloadConcurrency = value;
            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.DownloadConcurrency = previous;
                DownloadConcurrencyCombo.SelectedItem = previous;
                _dialogService.ShowMessage(L.T("Settings Error"), ex.Message, DialogType.Error);
            }
        }

        private void ToggleUseDownloadMirrors_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            bool previous = settings.UseDownloadMirrors;
            bool value = DownloadMirrorsToggle.IsChecked == true;
            if (previous == value) return;

            settings.UseDownloadMirrors = value;
            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.UseDownloadMirrors = previous;
                DownloadMirrorsToggle.IsChecked = previous;
                _dialogService.ShowMessage(L.T("Settings Error"), ex.Message, DialogType.Error);
                return;
            }

            CustomDownloadMirrorInput.IsEnabled = value;
        }

        private void CustomDownloadMirrorInput_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            string? previous = settings.CustomDownloadMirror;
            string? value = string.IsNullOrWhiteSpace(CustomDownloadMirrorInput.Text)
                ? null
                : CustomDownloadMirrorInput.Text.Trim();

            if (value is not null && value != previous && !DownloadMirrorService.IsValidTemplate(value))
            {
                _dialogService.ShowMessage(
                    L.T("Settings Error"),
                    L.T("Use a full http(s) address that contains {url}, for example https://ghfast.top/{url}."),
                    DialogType.Error);
                CustomDownloadMirrorInput.Text = previous ?? string.Empty;
                return;
            }

            if (string.Equals(previous, value, StringComparison.Ordinal)) return;

            settings.CustomDownloadMirror = value;
            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.CustomDownloadMirror = previous;
                CustomDownloadMirrorInput.Text = previous ?? string.Empty;
                _dialogService.ShowMessage(L.T("Settings Error"), ex.Message, DialogType.Error);
            }
        }

        private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || LanguageCombo.SelectedItem is not LanguageOption option) return;

            var settings = _applicationState.Settings;
            var previous = settings.Language;
            if (string.Equals(previous, option.Tag, StringComparison.OrdinalIgnoreCase)) return;

            settings.Language = option.Tag;
            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.Language = previous;
                _dialogService.ShowMessage(L.T("Settings Error"), ex.Message, DialogType.Error);
                LoadLanguageOptions();
                return;
            }

            LocalizationService.Instance.SetLanguage(option.Tag);
        }

        private void AppSettingsPage_Unloaded(object sender, RoutedEventArgs e)
        {
            _blurDebounceTimer?.Stop();
            ScrollViewerHelper.DisableMouseWheelScrolling(this);
            _healthMonitor.HealthChanged -= UpdateDependencyHealth;
            _accentColorService.AccentChanged -= OnServiceAccentChanged;
        }

        private void OnServiceAccentChanged(Color color)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => OnServiceAccentChanged(color));
                return;
            }

            UpdateAccentPreview(color);
        }

        // Remote Control UI logic has been moved to RemoteControlSettingsViewModel.

        private void ToggleStartWithWindows_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            ToggleStartMinimizedToTray.IsEnabled = ToggleStartWithWindows.IsChecked == true;
            SaveStartupBehaviorSettings();
        }

        private void ToggleStartMinimizedToTray_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            SaveStartupBehaviorSettings();
        }

        private void ToggleMinimizeToTrayOnClose_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            bool previousMinimizeToTrayOnClose = settings.MinimizeToTrayOnClose;
            settings.MinimizeToTrayOnClose = ToggleMinimizeToTrayOnClose.IsChecked == true;

            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.MinimizeToTrayOnClose = previousMinimizeToTrayOnClose;
                RevertAppBehaviorToggles(
                    settings.StartWithWindows,
                    settings.StartMinimizedToTray,
                    previousMinimizeToTrayOnClose);
                _dialogService.ShowMessage(
                    "Settings Error",
                    L.F("Could not update app behavior settings:\n{0}", ex.Message),
                    DialogType.Error);
            }
        }

        private void ToggleTelemetry_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.EnableTelemetry = ToggleTelemetry.IsChecked == true;

            try
            {
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage(
                    "Settings Error",
                    L.F("Could not update telemetry settings:\n{0}", ex.Message),
                    DialogType.Error);
            }
        }

        private void ToggleKeepComputerAwakeWhileServersRunning_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            bool previousKeepAwake = settings.KeepComputerAwakeWhileServersRunning;
            settings.KeepComputerAwakeWhileServersRunning = ToggleKeepComputerAwakeWhileServersRunning.IsChecked == true;

            try
            {
                _settingsManager.Save(settings);
                _sleepPreventionCoordinator.Refresh();
            }
            catch (Exception ex)
            {
                settings.KeepComputerAwakeWhileServersRunning = previousKeepAwake;
                RevertPowerManagementToggle(previousKeepAwake);
                _sleepPreventionCoordinator.Refresh();
                _dialogService.ShowMessage(
                    "Settings Error",
                    L.F("Could not update power management settings:\n{0}", ex.Message),
                    DialogType.Error);
            }
        }

        private void SaveStartupBehaviorSettings()
        {
            var settings = _applicationState.Settings;
            bool previousStartWithWindows = settings.StartWithWindows;
            bool previousStartMinimizedToTray = settings.StartMinimizedToTray;
            bool previousMinimizeToTrayOnClose = settings.MinimizeToTrayOnClose;

            bool newStartWithWindows = ToggleStartWithWindows.IsChecked == true;
            bool newStartMinimizedToTray = ToggleStartMinimizedToTray.IsChecked == true;
            bool newMinimizeToTrayOnClose = ToggleMinimizeToTrayOnClose.IsChecked == true;

            if (newStartWithWindows == previousStartWithWindows &&
                newStartMinimizedToTray == previousStartMinimizedToTray &&
                newMinimizeToTrayOnClose == previousMinimizeToTrayOnClose)
            {
                return;
            }

            settings.StartWithWindows = newStartWithWindows;
            settings.StartMinimizedToTray = newStartMinimizedToTray;
            settings.MinimizeToTrayOnClose = newMinimizeToTrayOnClose;

            try
            {
                _windowsStartupService.Apply(settings);
                _settingsManager.Save(settings);
            }
            catch (Exception ex)
            {
                settings.StartWithWindows = previousStartWithWindows;
                settings.StartMinimizedToTray = previousStartMinimizedToTray;
                settings.MinimizeToTrayOnClose = previousMinimizeToTrayOnClose;

                try
                {
                    _windowsStartupService.Apply(settings);
                }
                catch
                {
                }

                RevertAppBehaviorToggles(
                    previousStartWithWindows,
                    previousStartMinimizedToTray,
                    previousMinimizeToTrayOnClose);
                _dialogService.ShowMessage(
                    "Windows Startup",
                    L.F("Could not update Windows startup settings:\n{0}", ex.Message),
                    DialogType.Error);
            }
        }

        private void RevertAppBehaviorToggles(
            bool startWithWindows,
            bool startMinimizedToTray,
            bool minimizeToTrayOnClose)
        {
            bool wasInitializing = _isInitializing;
            _isInitializing = true;
            ToggleStartWithWindows.IsChecked = startWithWindows;
            ToggleStartMinimizedToTray.IsChecked = startMinimizedToTray;
            ToggleStartMinimizedToTray.IsEnabled = startWithWindows;
            ToggleMinimizeToTrayOnClose.IsChecked = minimizeToTrayOnClose;
            _isInitializing = wasInitializing;
        }

        private void RevertPowerManagementToggle(bool keepComputerAwakeWhileServersRunning)
        {
            bool wasInitializing = _isInitializing;
            _isInitializing = true;
            ToggleKeepComputerAwakeWhileServersRunning.IsChecked = keepComputerAwakeWhileServersRunning;
            _isInitializing = wasInitializing;
        }

        private void UpdateDependencyHealth()
        {
            if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == false)
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(() => UpdateDependencyHealth());
                return;
            }

            var items = new System.Collections.Generic.List<DependencyHealthItem>();
            foreach (var health in _healthMonitor.GetAllHealth())
            {
                var brush = health.Status switch
                {
                    PocketMC.Domain.Models.DependencyHealthStatus.Healthy => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1)),
                    PocketMC.Domain.Models.DependencyHealthStatus.Degraded => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF9, 0xE2, 0xAF)),
                    PocketMC.Domain.Models.DependencyHealthStatus.Down => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0x8B, 0xA8)),
                    _ => new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xCD, 0xD6, 0xF4))
                };

                string details = health.ErrorMessage ?? $"{health.Latency.TotalMilliseconds:F0}ms";
                if (health.Status == PocketMC.Domain.Models.DependencyHealthStatus.Unknown) details = "Pending check...";

                items.Add(new DependencyHealthItem
                {
                    Name = health.Name,
                    Status = health.Status.ToString(),
                    ColorBrush = brush,
                    Details = details
                });
            }
            DependencyHealthList.ItemsSource = items;
        }

        private void BackdropCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;

            if (BackdropCombo.SelectedItem is ComboBoxItem item && item.Tag is string backdropTag)
            {
                var settings = _applicationState.Settings;
                settings.WindowBackdrop = backdropTag;
                _settingsManager.Save(settings);

                UpdateCustomBackgroundPanelVisibility();

                if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
                {
                    mainWin.ApplyTheme(); // Apply global resources
                    mainWin.RequestMicaUpdate(); // Apply backdrop layer
                }

                UpdateAccentSelection(AccentColorService.IsCustomMode(settings.AccentColorMode)
                    ? GetCurrentCustomAccentHex()
                    : null);
            }
        }

        private void InitializeAccentColorSection()
        {
            if (ColorSwatchPanel == null) return;

            bool wasInitializing = _isInitializing;
            _isInitializing = true;

            ColorSwatchPanel.Children.Clear();
            foreach (var preset in AccentColorPresets)
            {
                if (!AccentColorService.TryParseHexColor(preset.Hex, out Color presetColor, out string normalizedHex))
                {
                    continue;
                }

                var swatch = new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = CreateAccentBrush(presetColor),
                    BorderThickness = new Thickness(1),
                    BorderBrush = CreateAccentBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
                    Margin = new Thickness(0, 0, 8, 8),
                    Cursor = Cursors.Hand,
                    Tag = normalizedHex,
                    ToolTip = $"{preset.Name} ({normalizedHex})"
                };
                swatch.MouseLeftButtonDown += ColorSwatch_Click;
                ColorSwatchPanel.Children.Add(swatch);
            }

            var settings = _applicationState.Settings;
            bool useCustom = AccentColorService.IsCustomMode(settings.AccentColorMode);
            AccentModeCombo.SelectedIndex = useCustom ? 1 : 0;

            string selectedHex = useCustom && !string.IsNullOrWhiteSpace(settings.CustomAccentColor)
                ? settings.CustomAccentColor
                : AccentColorService.DefaultCustomAccentColor;

            HexColorInput.Text = selectedHex;
            UpdateCustomAccentPanelVisibility();
            UpdateAccentPreview(_accentColorService.GetCurrentAccentColor());
            UpdateAccentSelection(useCustom ? selectedHex : null);

            _isInitializing = wasInitializing;
        }

        private void AccentModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            bool useCustom = AccentModeCombo.SelectedIndex == 1;

            if (useCustom)
            {
                string hex = GetCurrentCustomAccentHex();
                if (!AccentColorService.TryParseHexColor(hex, out Color color, out string normalizedHex))
                {
                    normalizedHex = AccentColorService.DefaultCustomAccentColor;
                    AccentColorService.TryParseHexColor(normalizedHex, out color, out _);
                }

                settings.AccentColorMode = AccentColorService.CustomMode;
                settings.CustomAccentColor = normalizedHex;
                HexColorInput.Text = normalizedHex;
                _settingsManager.Save(settings);

                _accentColorService.ApplyCustomAccent(color);

                UpdateAccentPreview(color);
                UpdateAccentSelection(normalizedHex);

                _dialogService.ShowMessage(
                    "Accent Color Applied",
                    L.F("Successfully applied custom accent color {0}.", normalizedHex),
                    DialogType.Information);
            }
            else
            {
                settings.AccentColorMode = AccentColorService.AutomaticMode;
                _settingsManager.Save(settings);

                _accentColorService.ApplySystemAccent();

                UpdateAccentPreview(_accentColorService.GetCurrentAccentColor());
                UpdateAccentSelection(null);

                _dialogService.ShowMessage(L.T("Accent Color Applied"), L.T("Successfully applied Windows system accent color."),
                    DialogType.Information);
            }

            UpdateCustomAccentPanelVisibility();
        }

        private void ColorSwatch_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border { Tag: string hex } &&
                AccentColorService.TryParseHexColor(hex, out Color color, out string normalizedHex))
            {
                SaveAndApplyCustomAccent(color, normalizedHex);
            }
        }

        private void ApplyHexColor_Click(object sender, RoutedEventArgs e)
        {
            ApplyHexColorFromInput();
        }

        private void HexColorInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            ApplyHexColorFromInput();
            Keyboard.ClearFocus();
            Focus();
            e.Handled = true;
        }



        private void ApplyHexColorFromInput()
        {
            string input = HexColorInput.Text.Trim();
            if (!AccentColorService.TryParseHexColor(input, out Color color, out string normalizedHex))
            {
                _dialogService.ShowMessage(L.T("Invalid Accent Color"), L.T("Enter a 6-digit hex color, for example #0078D4."),
                    DialogType.Warning);
                return;
            }

            SaveAndApplyCustomAccent(color, normalizedHex);
        }

        private void SaveAndApplyCustomAccent(Color color, string normalizedHex)
        {
            var settings = _applicationState.Settings;
            settings.AccentColorMode = AccentColorService.CustomMode;
            settings.CustomAccentColor = normalizedHex;
            _settingsManager.Save(settings);

            bool wasInitializing = _isInitializing;
            _isInitializing = true;
            AccentModeCombo.SelectedIndex = 1;
            HexColorInput.Text = normalizedHex;
            _isInitializing = wasInitializing;

            _accentColorService.ApplyCustomAccent(color);

            UpdateCustomAccentPanelVisibility();
            UpdateAccentPreview(color);
            UpdateAccentSelection(normalizedHex);

            _dialogService.ShowMessage(
                "Accent Color Applied",
                L.F("Successfully applied custom accent color {0}.", normalizedHex),
                DialogType.Information);
        }

        private string GetCurrentCustomAccentHex()
        {
            if (AccentColorService.TryParseHexColor(
                    _applicationState.Settings.CustomAccentColor,
                    out _,
                    out string normalizedHex))
            {
                return normalizedHex;
            }

            return AccentColorService.DefaultCustomAccentColor;
        }

        private void UpdateCustomAccentPanelVisibility()
        {
            if (CustomAccentPanel == null) return;

            bool useCustom = AccentModeCombo.SelectedIndex == 1;
            CustomAccentPanel.Visibility = useCustom ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateAccentPreview(Color color)
        {
            if (AccentPreviewSwatch != null)
            {
                AccentPreviewSwatch.Background = CreateAccentBrush(color);
            }
        }

        private void UpdateAccentSelection(string? selectedHex)
        {
            if (ColorSwatchPanel == null) return;

            bool isLightTheme = string.Equals(_applicationState.Settings.WindowBackdrop, "Light", StringComparison.OrdinalIgnoreCase);
            Color selectedBorderColor = isLightTheme
                ? Color.FromArgb(0xD9, 0x1A, 0x1A, 0x1A)
                : Colors.White;
            Color unselectedBorderColor = isLightTheme
                ? Color.FromArgb(0x45, 0x00, 0x00, 0x00)
                : Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF);

            foreach (UIElement child in ColorSwatchPanel.Children)
            {
                if (child is not Border swatch) continue;

                bool isSelected = selectedHex != null &&
                                  string.Equals(swatch.Tag as string, selectedHex, StringComparison.OrdinalIgnoreCase);
                swatch.BorderThickness = isSelected ? new Thickness(2) : new Thickness(1);
                swatch.BorderBrush = isSelected
                    ? CreateAccentBrush(selectedBorderColor)
                    : CreateAccentBrush(unselectedBorderColor);
            }
        }

        private static SolidColorBrush CreateAccentBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        // ── Custom Background Image Handlers ────────────────────────────────

        private void BrowseCustomBackground_Click(object sender, RoutedEventArgs e)
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = L.T("Select Custom Background Image"),
                Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.tif;*.tiff|All Files|*.*",
                CheckFileExists = true
            };

            // Pre-select current custom image directory if one is set
            string? currentPath = _applicationState.Settings.CustomBackgroundImagePath;
            if (!string.IsNullOrWhiteSpace(currentPath) && File.Exists(currentPath))
            {
                openFileDialog.InitialDirectory = Path.GetDirectoryName(currentPath) ?? "";
            }

            if (openFileDialog.ShowDialog() == true)
            {
                var settings = _applicationState.Settings;
                settings.CustomBackgroundImagePath = openFileDialog.FileName;
                _settingsManager.Save(settings);

                UpdateCustomBackgroundUI();

                // Apply immediately
                if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
                {
                    mainWin.ApplyTheme();
                    mainWin.RequestMicaUpdate();
                }
            }
        }

        private void ClearCustomBackground_Click(object sender, RoutedEventArgs e)
        {
            var settings = _applicationState.Settings;
            settings.CustomBackgroundImagePath = "pack://application:,,,/Assets/default_wallpaper.png";
            _settingsManager.Save(settings);

            UpdateCustomBackgroundUI();

            if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
            {
                mainWin.ApplyTheme();
                mainWin.RequestMicaUpdate();
            }
        }

        private void UseDesktopBackground_Click(object sender, RoutedEventArgs e)
        {
            var settings = _applicationState.Settings;
            settings.CustomBackgroundImagePath = null;
            _settingsManager.Save(settings);

            UpdateCustomBackgroundUI();

            if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
            {
                mainWin.ApplyTheme();
                mainWin.RequestMicaUpdate();
            }
        }



        private void UpdateCustomBackgroundPanelVisibility()
        {
            if (CustomBackgroundPanel == null) return;

            bool isFakeMica = false;
            if (BackdropCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                isFakeMica = tag.Equals("FakeMica", StringComparison.OrdinalIgnoreCase);
            }

            CustomBackgroundPanel.Visibility = isFakeMica ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateCustomBackgroundUI()
        {
            if (CustomBgPathLabel == null || CustomBgPreviewImage == null) return;

            string? customPath = _applicationState.Settings.CustomBackgroundImagePath;
            bool isDesktop = string.IsNullOrWhiteSpace(customPath);
            bool isOfficial = customPath == "pack://application:,,,/Assets/default_wallpaper.png";
            bool isCustom = !isDesktop && !isOfficial && File.Exists(customPath);

            BtnClearCustomBg.Visibility = Visibility.Collapsed;
            BtnUseDesktopBg.Visibility = Visibility.Collapsed;

            if (isCustom)
            {
                CustomBgPathLabel.Text = Path.GetFileName(customPath);
                BtnClearCustomBg.Visibility = Visibility.Visible;
                BtnUseDesktopBg.Visibility = Visibility.Visible;
                CustomBgPlaceholderIcon.Visibility = Visibility.Collapsed;

                try
                {
                    var bi = new System.Windows.Media.Imaging.BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri(customPath!, UriKind.Absolute);
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 160;
                    bi.EndInit();
                    bi.Freeze();

                    CustomBgPreviewImage.Source = bi;
                    CustomBgPreviewImage.Visibility = Visibility.Visible;
                }
                catch
                {
                    CustomBgPreviewImage.Visibility = Visibility.Collapsed;
                    CustomBgPlaceholderIcon.Visibility = Visibility.Visible;
                }
            }
            else if (isOfficial)
            {
                CustomBgPathLabel.Text = L.T("PocketMC Default Wallpaper");
                BtnUseDesktopBg.Visibility = Visibility.Visible;
                CustomBgPlaceholderIcon.Visibility = Visibility.Collapsed;

                try
                {
                    var bi = new System.Windows.Media.Imaging.BitmapImage();
                    bi.BeginInit();
                    bi.UriSource = new Uri("pack://application:,,,/Assets/default_wallpaper.png", UriKind.Absolute);
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bi.DecodePixelWidth = 160;
                    bi.EndInit();
                    bi.Freeze();

                    CustomBgPreviewImage.Source = bi;
                    CustomBgPreviewImage.Visibility = Visibility.Visible;
                }
                catch
                {
                    CustomBgPreviewImage.Source = null;
                    CustomBgPreviewImage.Visibility = Visibility.Collapsed;
                    CustomBgPlaceholderIcon.Visibility = Visibility.Visible;
                }
            }
            else
            {
                CustomBgPathLabel.Text = L.T("Windows Desktop Wallpaper");
                BtnClearCustomBg.Visibility = Visibility.Visible;
                CustomBgPreviewImage.Source = null;
                CustomBgPreviewImage.Visibility = Visibility.Collapsed;
                CustomBgPlaceholderIcon.Visibility = Visibility.Visible;
            }
        }

        // ── Wallpaper Blur & Dimming Handlers ─────────────────────────

        private void InitializeWallpaperEffects()
        {
            var settings = _applicationState.Settings;

            double blurRadius = settings.WallpaperBlurRadius;
            if (WallpaperBlurSlider != null)
            {
                WallpaperBlurSlider.Value = blurRadius;
            }
            if (WallpaperBlurValueText != null)
            {
                WallpaperBlurValueText.Text = FormatBlurText(blurRadius);
            }

            double tintPercent = settings.WallpaperTintOpacity * 100.0;
            if (WallpaperTintSlider != null)
            {
                WallpaperTintSlider.Value = tintPercent;
            }
            if (WallpaperTintValueText != null)
            {
                WallpaperTintValueText.Text = $"{Math.Round(tintPercent):F0}%";
            }
        }

        private void InitializeUiScaling()
        {
            var settings = _applicationState.Settings;
            int[] options = [75, 100, 125, 150, 175, 200];
            int selected = options.OrderBy(v => Math.Abs(v - settings.UiScaling)).First();

            if (UiScalingCombo != null)
            {
                UiScalingCombo.Items.Clear();
                foreach (int value in options)
                {
                    UiScalingCombo.Items.Add(new ComboBoxItem { Content = $"{value}%", Tag = value });
                }

                foreach (ComboBoxItem item in UiScalingCombo.Items)
                {
                    if (item.Tag is int tag && tag == selected)
                    {
                        UiScalingCombo.SelectedItem = item;
                        break;
                    }
                }
            }
        }

        private static string FormatBlurText(double radius)
        {
            return radius <= 0.5 ? "Off (0 px)" : $"{Math.Round(radius):F0} px";
        }

        private void WallpaperBlurSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (WallpaperBlurValueText != null)
            {
                WallpaperBlurValueText.Text = FormatBlurText(e.NewValue);
            }

            if (_isInitializing) return;

            if (_blurDebounceTimer == null)
            {
                _blurDebounceTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(150)
                };
                _blurDebounceTimer.Tick += (s, ev) =>
                {
                    _blurDebounceTimer.Stop();
                    ApplyWallpaperBlurFromSlider();
                };
            }

            _blurDebounceTimer.Stop();
            _blurDebounceTimer.Start();
        }

        private void ApplyWallpaperBlurFromSlider()
        {
            if (WallpaperBlurSlider == null) return;

            var settings = _applicationState.Settings;
            settings.WallpaperBlurRadius = WallpaperBlurSlider.Value;
            _settingsManager.Save(settings);

            if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
            {
                mainWin.RequestMicaUpdate();
            }
        }

        private void WallpaperTintSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (WallpaperTintValueText != null)
            {
                WallpaperTintValueText.Text = $"{Math.Round(e.NewValue):F0}%";
            }

            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.WallpaperTintOpacity = Math.Clamp(e.NewValue / 100.0, 0.0, 1.0);
            _settingsManager.Save(settings);

            if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
            {
                var tintOverlay = mainWin.FindName("WallpaperTintOverlay") as Border;
                WallpaperMicaService.UpdateTintOverlay(tintOverlay, settings.WallpaperTintOpacity);
            }
        }

        private void ResetWallpaperEffects_Click(object sender, RoutedEventArgs e)
        {
            bool wasInitializing = _isInitializing;
            _isInitializing = true;

            var settings = _applicationState.Settings;
            settings.WallpaperBlurRadius = 80.0;
            settings.WallpaperTintOpacity = 0.72;
            _settingsManager.Save(settings);

            if (WallpaperBlurSlider != null)
            {
                WallpaperBlurSlider.Value = 80.0;
            }
            if (WallpaperBlurValueText != null)
            {
                WallpaperBlurValueText.Text = FormatBlurText(80.0);
            }
            if (WallpaperTintSlider != null)
            {
                WallpaperTintSlider.Value = 72.0;
            }
            if (WallpaperTintValueText != null)
            {
                WallpaperTintValueText.Text = "72%";
            }

            _isInitializing = wasInitializing;

            if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
            {
                mainWin.RequestMicaUpdate();
            }
        }

        private void UiScalingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || UiScalingCombo.SelectedItem is not ComboBoxItem { Tag: int newValue }) return;

            var settings = _applicationState.Settings;
            if (settings.UiScaling == newValue) return;

            int previous = settings.UiScaling;
            settings.UiScaling = newValue;

            try
            {
                _settingsManager.Save(settings);

                if (Window.GetWindow(this) is MainWindow mainWin)
                {
                    mainWin.ApplyUiScaling();
                }
            }
            catch (Exception ex)
            {
                settings.UiScaling = previous;

                foreach (ComboBoxItem item in UiScalingCombo.Items)
                {
                    if (item.Tag is int tag && tag == previous)
                    {
                        UiScalingCombo.SelectedItem = item;
                        break;
                    }
                }

                _dialogService.ShowMessage(
                    "Settings Error",
                    L.F("Could not update UI scaling setting:\n{0}", ex.Message),
                    DialogType.Error);
            }
        }

        private void SaveApiKey_Click(object sender, RoutedEventArgs e)
        {
            _applicationState.Settings.CurseForgeApiKey = CurseForgeKeyInput.Password.Trim();
            _settingsManager.Save(_applicationState.Settings);
            _dialogService.ShowMessage(L.T("Saved"), L.T("API Configuration saved successfully."));
        }

        // ── AI Summarization Handlers ──────────────────────────────────

        private void AiProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;

            // Suppress cascading saves while we update all UI fields atomically.
            // Without this, SetSelectedModel triggers AiModelCombo_SelectionChanged → SaveAiSettings()
            // before the endpoint URL text is updated, writing the OLD provider's endpoint under
            // the NEW provider's key (e.g. Gemini's Google URL saved as Mistral's endpoint).
            bool wasInitializing = _isInitializing;
            _isInitializing = true;

            var settings = _applicationState.Settings;
            var providerType = GetSelectedProvider();
            var providerStr = providerType.ToString();
            settings.AiProvider = providerStr;

            // Auto-fill the key for the newly selected provider
            settings.AiApiKeys.TryGetValue(providerStr, out var key);
            AiApiKeyInput.Password = key ?? string.Empty;

            settings.AiModels.TryGetValue(providerStr, out var model);
            settings.AiEndpoints.TryGetValue(providerStr, out var endpoint);

            PopulateModelsForProvider(providerType);

            var (defaultModel, defaultEndpoint) = _aiProviderFactory.GetProviderDefaults(providerType);
            // Update endpoint BEFORE model to prevent stale endpoint being saved by cascading handlers
            AiEndpointUrlInput.Text = !string.IsNullOrWhiteSpace(endpoint) ? endpoint : defaultEndpoint;
            SetSelectedModel(!string.IsNullOrWhiteSpace(model) ? model : defaultModel);

            UpdateAiApiKeyUI(providerType);

            _isInitializing = wasInitializing;

            // Single atomic save with all fields correctly set
            SaveAiSettings();
        }

        private void UpdateAiApiKeyUI(AiProviderType providerType)
        {
            bool isOllama = providerType == AiProviderType.Ollama;
            var isCloud = isOllama && string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);
            if (isOllama && !isCloud)
                _isLocalOllamaAvailable = false;

            UpdateLocalOllamaControlsVisibility();

            if (OllamaModePanel != null)
                OllamaModePanel.Visibility = isOllama ? Visibility.Visible : Visibility.Collapsed;
            if (OllamaStatusPanel != null)
                OllamaStatusPanel.Visibility = isOllama &&
                    !string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            if (isOllama)
            {
                if (OllamaModeCombo != null)
                {
                    OllamaModeCombo.SelectedIndex = isCloud ? 1 : 0;
                }

                if (isCloud)
                {
                    AiApiKeyTitle.Text = L.T("Ollama Cloud API Key");
                    AiApiKeySubtitle.Text = L.T("Required for Ollama Cloud. Get your key at ollama.com/settings/keys.");
                    AiApiKeyInput.PlaceholderText = L.T("Paste your Ollama Cloud API key...");
                    BtnValidateAiKey.Content = L.T("Validate Key");
                }
                else
                {
                    AiApiKeyTitle.Text = L.T("API Key (Optional)");
                    AiApiKeySubtitle.Text = L.T("Local Ollama models do not require an API key unless using an authenticated reverse proxy.");
                    AiApiKeyInput.PlaceholderText = L.T("Optional for local Ollama...");
                    BtnValidateAiKey.Content = L.T("Test Connection");
                    if (OllamaStatusTitle != null)
                        OllamaStatusTitle.Text = L.T("Daemon Status");
                }

                _ = RefreshOllamaDaemonStatusAsync();
            }
            else
            {
                AiApiKeyTitle.Text = L.T("API Key");
                AiApiKeySubtitle.Text = L.T("Enter your API key for the selected provider. Keys are stored locally.");
                AiApiKeyInput.PlaceholderText = L.T("Paste your API key here...");
                BtnValidateAiKey.Content = L.T("Validate");
            }
        }

        private void UpdateLocalOllamaControlsVisibility()
        {
            bool isOllama = _aiProviderFactory.ParseProvider(_applicationState.Settings.AiProvider ?? "Gemini") == AiProviderType.Ollama;
            bool isCloud = string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);
            bool showModelConfiguration = !isOllama || isCloud || _isLocalOllamaAvailable;

            if (AiModelConfigPanel != null)
                AiModelConfigPanel.Visibility = showModelConfiguration ? Visibility.Visible : Visibility.Collapsed;
            if (EndpointUrlPanel != null)
                EndpointUrlPanel.Visibility = isOllama ? Visibility.Visible : Visibility.Collapsed;
            if (BtnManageOllamaModels != null)
                BtnManageOllamaModels.Visibility = isOllama && !isCloud && _isLocalOllamaAvailable
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            if (AiModelCombo != null)
                AiModelCombo.IsEditable = !isOllama || isCloud;
            if (AiModelPlaceholder != null)
                AiModelPlaceholder.Visibility = isOllama && !isCloud && _isLocalOllamaAvailable && AiModelCombo?.Items.Count == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        private void OllamaModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            var isCloud = OllamaModeCombo.SelectedIndex == 1;
            settings.OllamaMode = isCloud ? "Cloud" : "Local";

            bool wasInit = _isInitializing;
            _isInitializing = true;

            if (isCloud)
            {
                AiEndpointUrlInput.Text = L.T("https://ollama.com/api/chat");
            }
            else
            {
                AiEndpointUrlInput.Text = L.T("http://localhost:11434/api/chat");
            }

            PopulateModelsForProvider(AiProviderType.Ollama);

            var currentModel = AiModelCombo?.Text?.Trim();
            if (AiModelCombo != null && !ContainsModel(AiModelCombo, currentModel ?? string.Empty))
            {
                var defaultModel = isCloud ? "deepseek-v4.1-flash" : "qwen3:8b";
                SetSelectedModel(defaultModel);
            }

            _isInitializing = wasInit;

            UpdateAiApiKeyUI(AiProviderType.Ollama);
            SaveAiSettings();
        }

        private async Task RefreshOllamaDaemonStatusAsync()
        {
            if (OllamaStatusText == null) return;

            var isCloud = OllamaModeCombo?.SelectedIndex == 1 ||
                string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);

            var endpoint = AiEndpointUrlInput?.Text?.Trim();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                endpoint = isCloud ? "https://ollama.com/api/chat" : "http://localhost:11434";
            }

            if (OllamaStatusTitle != null)
                OllamaStatusTitle.Text = isCloud ? "Cloud Service Status" : "Daemon Status";

            OllamaStatusText.Text = isCloud ? "Checking Ollama Cloud connection..." : "Checking Ollama status...";
            OllamaStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x89, 0xB4, 0xFA));
            if (!isCloud)
            {
                _isLocalOllamaAvailable = false;
                UpdateLocalOllamaControlsVisibility();
            }

            try
            {
                var status = await _ollamaService.CheckDaemonHealthAsync(endpoint);
                if (status.IsRunning)
                {
                    if (!isCloud)
                    {
                        _isLocalOllamaAvailable = true;
                        UpdateLocalOllamaControlsVisibility();
                    }

                    if (isCloud)
                    {
                        OllamaStatusText.Text = L.T("Connected - Ollama Cloud API");
                    }
                    else
                    {
                        OllamaStatusText.Text = L.F("Online - Ollama v{0}", status.Version);
                    }
                    OllamaStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xA6, 0xE3, 0xA1));
                    await LoadOllamaModelsAsync(endpoint);
                }
                else
                {
                    if (!isCloud)
                    {
                        _isLocalOllamaAvailable = false;
                        UpdateLocalOllamaControlsVisibility();
                    }

                    if (isCloud)
                    {
                        OllamaStatusText.Text = L.T("Ollama Cloud API unreachable.");
                    }
                    else
                    {
                        OllamaStatusText.Text = status.ErrorMessage ?? "Ollama is not running.";
                    }
                    OllamaStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0x8B, 0xA8));
                    if (isCloud && (AiModelCombo?.Items.Count ?? 0) == 0)
                    {
                        PopulateModelsForProvider(AiProviderType.Ollama);
                    }
                }
            }
            catch (Exception ex)
            {
                if (!isCloud)
                {
                    _isLocalOllamaAvailable = false;
                    UpdateLocalOllamaControlsVisibility();
                }

                OllamaStatusText.Text = $"Error: {ex.Message}";
                OllamaStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF3, 0x8B, 0xA8));
                if (isCloud && (AiModelCombo?.Items.Count ?? 0) == 0)
                {
                    PopulateModelsForProvider(AiProviderType.Ollama);
                }
            }
        }

        private async Task LoadOllamaModelsAsync(string endpoint)
        {
            if (AiModelCombo == null) return;

            var apiKey = AiApiKeyInput?.Password?.Trim();
            var isCloud = OllamaModeCombo?.SelectedIndex == 1 ||
                string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);

            var models = await _ollamaService.GetInstalledModelsAsync(endpoint, apiKey);

            bool wasInit = _isInitializing;
            _isInitializing = true;

            var currentText = AiModelCombo.Text;
            AiModelCombo.Items.Clear();

            foreach (var model in models)
            {
                if (model.SupportsCompletion)
                {
                    AiModelCombo.Items.Add(new AiModelInfo(model.Name));
                }
            }

            var staticModels = isCloud ? GetOllamaCloudModels() : new System.Collections.Generic.List<AiModelInfo>();
            foreach (var staticModel in staticModels)
            {
                bool alreadyExists = false;
                foreach (var existing in AiModelCombo.Items)
                {
                    if (existing is AiModelInfo info &&
                        string.Equals(info.ModelName, staticModel.ModelName, StringComparison.OrdinalIgnoreCase))
                    {
                        alreadyExists = true;
                        break;
                    }
                }
                if (!alreadyExists)
                    AiModelCombo.Items.Add(staticModel);
            }

            if (!string.IsNullOrWhiteSpace(currentText) && ContainsModel(AiModelCombo, currentText))
            {
                SetSelectedModel(currentText);
            }
            else if (isCloud)
            {
                var preferred = ContainsModel(AiModelCombo, "deepseek-v4.1-flash")
                    ? "deepseek-v4.1-flash"
                    : (AiModelCombo.Items.Count > 0 && AiModelCombo.Items[0] is AiModelInfo first ? first.ModelName : "");
                if (!string.IsNullOrEmpty(preferred))
                    SetSelectedModel(preferred);
            }
            else if (AiModelCombo.Items.Count > 0)
            {
                AiModelCombo.SelectedIndex = 0;
            }
            else
            {
                AiModelCombo.SelectedIndex = -1;
                AiModelCombo.Text = string.Empty;
            }

            _isInitializing = wasInit;
            UpdateLocalOllamaControlsVisibility();
        }

        private static bool ContainsModel(ComboBox combo, string modelName)
        {
            if (string.IsNullOrWhiteSpace(modelName)) return false;
            foreach (var item in combo.Items)
            {
                if (item is AiModelInfo info && string.Equals(info.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private async void ManageOllamaModels_Click(object sender, RoutedEventArgs e)
        {
            var endpoint = AiEndpointUrlInput?.Text?.Trim() ?? "http://localhost:11434";
            var apiKey = AiApiKeyInput?.Password?.Trim();

            var isCloud = OllamaModeCombo?.SelectedIndex == 1 ||
                string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);

            if (isCloud)
            {
                await RefreshOllamaDaemonStatusAsync();
                return;
            }

            var dialog = new OllamaModelManagerDialog(_ollamaService, endpoint, apiKey);
            dialog.Owner = Window.GetWindow(this);

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.SelectedModelName))
            {
                bool wasInit = _isInitializing;
                _isInitializing = true;
                SetSelectedModel(dialog.SelectedModelName);
                _isInitializing = wasInit;
                SaveAiSettings();
            }

            _ = RefreshOllamaDaemonStatusAsync();
        }

        private void AiModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            SaveAiSettings();
        }

        private void AiModelCombo_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            SaveAiSettings();
        }

        private void PopulateModelsForProvider(AiProviderType provider)
        {
            if (AiModelCombo == null) return;

            AiModelCombo.Items.Clear();

            var models = GetModelsForProvider(provider);
            foreach (var m in models)
            {
                AiModelCombo.Items.Add(m);
            }
        }

        private System.Collections.Generic.List<AiModelInfo> GetModelsForProvider(AiProviderType provider)
        {
            var list = new System.Collections.Generic.List<AiModelInfo>();
            switch (provider)
            {
                case AiProviderType.Gemini:
                    // Gemini 4 (latest frontier reasoning & agentic)
                    list.Add(new AiModelInfo("gemini-4-carbon"));
                    list.Add(new AiModelInfo("gemini-4-neon"));
                    list.Add(new AiModelInfo("gemini-4-hydrogen"));
                    // Gemini 3.x (Flash & Flash-Lite)
                    list.Add(new AiModelInfo("gemini-3.8-flash"));
                    list.Add(new AiModelInfo("gemini-3.5-flash-lite"));
                    break;
                case AiProviderType.OpenAI:
                    // GPT-6 family (latest)
                    list.Add(new AiModelInfo("gpt-6.3-astra"));
                    list.Add(new AiModelInfo("gpt-6.2-sol"));
                    list.Add(new AiModelInfo("gpt-6.1-terra"));
                    list.Add(new AiModelInfo("gpt-6-luna"));
                    // GPT-5.6 generation
                    list.Add(new AiModelInfo("gpt-5.6-sol"));
                    list.Add(new AiModelInfo("gpt-5.6-terra"));
                    list.Add(new AiModelInfo("gpt-5.6-luna"));
                    // Legacy
                    list.Add(new AiModelInfo("gpt-4o-mini"));
                    break;
                case AiProviderType.Claude:
                    // Claude 5.2 / 5.5 generation (latest)
                    list.Add(new AiModelInfo("claude-fable-5-2"));
                    list.Add(new AiModelInfo("claude-opus-5-5"));
                    list.Add(new AiModelInfo("claude-sonnet-5-5"));
                    list.Add(new AiModelInfo("claude-haiku-5-5"));
                    // Active legacy 4.x generation
                    list.Add(new AiModelInfo("claude-opus-4-8"));
                    list.Add(new AiModelInfo("claude-sonnet-4-6"));
                    list.Add(new AiModelInfo("claude-opus-4-6"));
                    list.Add(new AiModelInfo("claude-haiku-4-5-20251001"));
                    break;
                case AiProviderType.Mistral:
                    list.Add(new AiModelInfo("mistral-large-latest"));
                    list.Add(new AiModelInfo("mistral-medium-latest"));
                    list.Add(new AiModelInfo("mistral-small-latest"));
                    list.Add(new AiModelInfo("ministral-14b-latest"));
                    list.Add(new AiModelInfo("ministral-8b-latest"));
                    list.Add(new AiModelInfo("ministral-3b-latest"));
                    list.Add(new AiModelInfo("devstral-latest"));
                    break;
                case AiProviderType.Groq:
                    // Self-serve Production & Preview chat models
                    list.Add(new AiModelInfo("openai/gpt-oss-20b"));
                    list.Add(new AiModelInfo("openai/gpt-oss-120b"));
                    list.Add(new AiModelInfo("qwen/qwen3.8-27b"));
                    // Enterprise Production & Preview chat models
                    list.Add(new AiModelInfo("llama-3.3-70b-versatile"));
                    list.Add(new AiModelInfo("llama-3.1-8b-instant"));
                    list.Add(new AiModelInfo("meta-models/muse-spark-open"));
                    list.Add(new AiModelInfo("minimaxai/minimax-m2.7"));
                    break;
                case AiProviderType.Ollama:
                    var isCloud = OllamaModeCombo?.SelectedIndex == 1 ||
                        string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);
                    return isCloud ? GetOllamaCloudModels() : list;
            }
            return list;
        }

        private static System.Collections.Generic.List<AiModelInfo> GetOllamaCloudModels()
        {
            return new System.Collections.Generic.List<AiModelInfo>
            {
                new("deepseek-v4.1-flash"),
                new("glm-5.4"),
                new("glm-5.3-flash"),
                new("glm-5.3"),
                new("kimi-k3.1-pro"),
                new("kimi-k3"),
                new("kimi-k2.7-code"),
                new("minimax-m3.1-flash"),
                new("minimax-m3"),
                new("mimo-v2.6-pro"),
                new("mimo-v2.6-flash"),
                new("mistral-large-4"),
                new("nemotron-3-ultra"),
                new("nemotron-3-super"),
                new("deepseek-v4-pro:0813"),
                new("gemma4:31b"),
                new("gpt-oss:120b"),
                new("gpt-oss:20b"),
                new("muse-spark-open")
            };
        }

        private void SetSelectedModel(string modelName)
        {
            if (AiModelCombo == null) return;

            foreach (var item in AiModelCombo.Items)
            {
                if (item is AiModelInfo info && string.Equals(info.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
                {
                    AiModelCombo.SelectedItem = info;
                    return;
                }
            }

            AiModelCombo.SelectedItem = null;
            AiModelCombo.Text = modelName;
        }

        private async void ValidateAiKey_Click(object sender, RoutedEventArgs e)
        {
            var apiKey = AiApiKeyInput.Password.Trim();
            var modelName = AiModelCombo.Text.Trim();
            var endpointUrl = AiEndpointUrlInput.Text.Trim();
            var provider = GetSelectedProvider();
            bool isOllamaCloud = provider == AiProviderType.Ollama &&
                string.Equals(_applicationState.Settings.OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase);

            if ((provider != AiProviderType.Ollama || isOllamaCloud) && string.IsNullOrWhiteSpace(apiKey))
            {
                var message = isOllamaCloud
                    ? "Please enter your Ollama Cloud API key first."
                    : "Please enter an API key first.";
                AppDialog.ShowWarning("API Key Required", message);
                return;
            }

            var originalContent = BtnValidateAiKey.Content;
            BtnValidateAiKey.IsEnabled = false;
            BtnValidateAiKey.Content = L.T("Validating...");

            try
            {
                var result = await _aiProviderFactory.GetProvider(provider).ValidateKeyAsync(apiKey, modelName, endpointUrl);
                if (result.Success)
                {
                    var title = isOllamaCloud
                        ? "Ollama Cloud Connected"
                        : provider == AiProviderType.Ollama
                            ? "Ollama Connected"
                            : $"{_aiProviderFactory.GetDisplayName(provider)} Connected";

                    var message = isOllamaCloud
                        ? "Ollama Cloud API key is valid. Connection successful."
                        : provider == AiProviderType.Ollama
                            ? "Connection to Ollama successful."
                            : L.F("{0} API key is valid. Connection successful.", _aiProviderFactory.GetDisplayName(provider));

                    if (provider == AiProviderType.Ollama)
                    {
                        _ = RefreshOllamaDaemonStatusAsync();
                    }

                    AppDialog.ShowInfo(title, message);
                }
                else
                {
                    var title = isOllamaCloud
                        ? "Ollama Cloud Validation Failed"
                        : provider == AiProviderType.Ollama
                            ? "Connection Failed"
                            : L.F("{0} Validation Failed", _aiProviderFactory.GetDisplayName(provider));

                    var errorMessage = string.IsNullOrWhiteSpace(result.Error)
                        ? "Validation failed. Please verify your API key and connection settings."
                        : result.Error;

                    AppDialog.ShowError(title, errorMessage);
                }
            }
            catch (Exception ex)
            {
                AppDialog.ShowError(
                    "Connection Error",
                    L.F("An error occurred while validating:\n\n{0}", ex.Message));
            }
            finally
            {
                BtnValidateAiKey.IsEnabled = true;
                BtnValidateAiKey.Content = originalContent;
            }
        }

        private void SaveAiKey_Click(object sender, RoutedEventArgs e)
        {
            var settings = _applicationState.Settings;
            var provider = GetSelectedProvider().ToString();
            settings.AiApiKeys[provider] = AiApiKeyInput.Password.Trim();
            _settingsManager.Save(settings);
            _dialogService.ShowMessage(L.T("Saved"), L.T("AI API key saved successfully."));
        }

        private void ToggleAiSummarization_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            SaveAiSettings();
        }

        private void ToggleAutoSummarize_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;
            SaveAiSettings();
        }

        private void AiEndpointUrlInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            SaveAiSettings();
            Keyboard.ClearFocus();
            Focus();
            e.Handled = true;
        }

        private void AiEndpointUrlInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            SaveAiSettings();
        }

        private void SaveAiSettings()
        {
            var settings = _applicationState.Settings;
            var provider = GetSelectedProvider().ToString();

            settings.AiProvider = provider;
            if (OllamaModeCombo != null)
            {
                settings.OllamaMode = OllamaModeCombo.SelectedIndex == 1 ? "Cloud" : "Local";
            }
            settings.AiModels[provider] = AiModelCombo.Text.Trim();
            settings.AiEndpoints[provider] = AiEndpointUrlInput.Text.Trim();

            settings.EnableAiSummarization = ToggleAiSummarization.IsChecked == true;
            settings.AlwaysAutoSummarize = ToggleAutoSummarize.IsChecked == true;
            _settingsManager.Save(settings);
        }

        private AiProviderType GetSelectedProvider()
        {
            if (AiProviderCombo.SelectedItem is ComboBoxItem item)
            {
                string? name = item.Content?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                    return _aiProviderFactory.ParseProvider(name);
            }
            return AiProviderType.Gemini;
        }

        private void OpenDiscord_Click(object sender, RoutedEventArgs e)
        {
            // Handled in AboutPage now
        }

        // ── Discord RPC Toggles ────────────────────────────────────────────

        private void ToggleDiscordRpc_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.DiscordRpc.Enabled = ToggleDiscordRpc.IsChecked == true;
            _settingsManager.Save(settings);

            if (settings.DiscordRpc.Enabled)
                _discordRpcService.Initialize();
            else
                _discordRpcService.Shutdown();

            UpdateDiscordRpcPreview();
        }

        private bool _isUpdatingMutualRpcOptions;

        private void DiscordRpcOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing || _isUpdatingMutualRpcOptions) return;

            try
            {
                _isUpdatingMutualRpcOptions = true;

                // Mutually exclusive: Server Address and Server Software & Version cannot both be enabled simultaneously
                if (sender == ToggleDiscordShowServerAddress && ToggleDiscordShowServerAddress.IsChecked == true)
                {
                    ToggleDiscordShowVersionAndEngine.IsChecked = false;
                }
                else if (sender == ToggleDiscordShowVersionAndEngine && ToggleDiscordShowVersionAndEngine.IsChecked == true)
                {
                    ToggleDiscordShowServerAddress.IsChecked = false;
                }

                var settings = _applicationState.Settings;
                settings.DiscordRpc.ShowIdle = ToggleDiscordShowIdle.IsChecked == true;
                settings.DiscordRpc.ShowServerName = ToggleDiscordShowServerName.IsChecked == true;
                settings.DiscordRpc.ShowPlayerCount = ToggleDiscordShowPlayerCount.IsChecked == true;
                settings.DiscordRpc.ShowServerAddress = ToggleDiscordShowServerAddress.IsChecked == true;
                settings.DiscordRpc.ShowVersionAndEngine = ToggleDiscordShowVersionAndEngine.IsChecked == true;
                settings.DiscordRpc.ShowSoftwareIcon = ToggleDiscordShowSoftwareIcon.IsChecked == true;
                settings.DiscordRpc.ShowDownloadButton = ToggleDiscordShowDownloadButton.IsChecked == true;
                _settingsManager.Save(settings);

                _discordRpcService.UpdatePresence();
                UpdateDiscordRpcPreview();
            }
            finally
            {
                _isUpdatingMutualRpcOptions = false;
            }
        }

        private void UpdateDiscordRpcPreview()
        {
            if (PreviewOnlineCard == null || PreviewIdleCard == null) return;

            bool masterEnabled = ToggleDiscordRpc.IsChecked == true;
            bool showIdle = ToggleDiscordShowIdle.IsChecked == true;
            bool showServerName = ToggleDiscordShowServerName.IsChecked == true;
            bool showPlayerCount = ToggleDiscordShowPlayerCount.IsChecked == true;
            bool showServerAddress = ToggleDiscordShowServerAddress.IsChecked == true;
            bool showVersionAndEngine = ToggleDiscordShowVersionAndEngine.IsChecked == true;
            bool showSoftwareIcon = ToggleDiscordShowSoftwareIcon.IsChecked == true;
            bool showDownloadButton = ToggleDiscordShowDownloadButton.IsChecked == true;

            // Overall card dimming if master RPC toggle is off
            PreviewOnlineCard.Opacity = masterEnabled ? 1.0 : 0.35;
            PreviewIdleCard.Opacity = masterEnabled ? (showIdle ? 1.0 : 0.35) : 0.35;

            // Idle status label above card
            if (PreviewIdleStatusText != null)
            {
                PreviewIdleStatusText.Visibility = (masterEnabled && !showIdle) ? Visibility.Visible : Visibility.Collapsed;
            }

            // Action buttons on both cards
            if (PreviewOnlineButton != null)
                PreviewOnlineButton.Visibility = showDownloadButton ? Visibility.Visible : Visibility.Collapsed;
            if (PreviewIdleButton != null)
                PreviewIdleButton.Visibility = showDownloadButton ? Visibility.Visible : Visibility.Collapsed;

            // Line 2: Details
            if (PreviewOnlineDetails != null)
            {
                PreviewOnlineDetails.Text = showServerName ? "Hosting Survival World" : "Hosting Minecraft Server";
            }

            // Line 3: State (Player Count, followed by either Server Address OR Engine/Version)
            if (PreviewOnlineState != null)
            {
                var parts = new System.Collections.Generic.List<string>();

                // 1. Player Count
                if (showPlayerCount)
                {
                    parts.Add("0/20 Players");
                }

                // 2. Server Address OR Software Version (Mutually exclusive)
                if (showServerAddress)
                {
                    parts.Add("cynthia-publishing.tun.ply.gg");
                }
                else if (showVersionAndEngine)
                {
                    parts.Add("Paper 1.21.1");
                }

                PreviewOnlineState.Text = parts.Count > 0 ? string.Join(" • ", parts) : "Server Online";
            }

            // Artwork & Small Badge
            if (PreviewOnlineSoftwareBorder != null && PreviewOnlinePocketFallback != null && PreviewOnlineSmallBadge != null)
            {
                if (showSoftwareIcon)
                {
                    PreviewOnlineSoftwareBorder.Visibility = Visibility.Visible;
                    PreviewOnlinePocketFallback.Visibility = Visibility.Collapsed;
                    PreviewOnlineSmallBadge.Visibility = Visibility.Visible;
                }
                else
                {
                    PreviewOnlineSoftwareBorder.Visibility = Visibility.Collapsed;
                    PreviewOnlinePocketFallback.Visibility = Visibility.Visible;
                    PreviewOnlineSmallBadge.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void ToggleServerOnlineNotifications_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.EnableServerOnlineNotifications = ToggleServerOnlineNotifications.IsChecked == true;
            _settingsManager.Save(settings);
        }

        private void ToggleServerRebootNotifications_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.EnableServerRebootNotifications = ToggleServerRebootNotifications.IsChecked == true;
            _settingsManager.Save(settings);
        }

        private void ToggleAgentConnectNotifications_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.EnableAgentConnectNotifications = ToggleAgentConnectNotifications.IsChecked == true;
            _settingsManager.Save(settings);
        }

        private void ToggleRemoteControlNotifications_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.EnableRemoteControlNotifications = ToggleRemoteControlNotifications.IsChecked == true;
            _settingsManager.Save(settings);
        }

        private void ToggleAiSummaryNotifications_Changed(object sender, RoutedEventArgs e)
        {
            if (_isInitializing) return;

            var settings = _applicationState.Settings;
            settings.EnableAiSummaryNotifications = ToggleAiSummaryNotifications.IsChecked == true;
            _settingsManager.Save(settings);
        }

        private void CopyDiscordInvite_Click(object sender, RoutedEventArgs e)
        {
            // Handled in AboutPage now
        }

        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            BtnCheckUpdates.IsEnabled = false;
            UpdateStatusText.Visibility = Visibility.Visible;
            UpdateStatusText.Text = L.T("⏳ Checking for updates...");
            UpdateStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x89, 0xB4, 0xFA));

            try
            {
                await _updateService.CheckAndDownloadAsync();

                if (_updateService.HasPendingUpdate)
                {
                    UpdateStatusText.Text = L.F("✅ Update ready: {0}. See the top banner to restart.", _updateService.PendingVersion);
                    UpdateStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1));
                }
                else
                {
                    UpdateStatusText.Text = L.T("✅ PocketMC is up to date!");
                    UpdateStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1));
                }
            }
            catch (Exception ex)
            {
                UpdateStatusText.Text = $"❌ Error: {ex.Message}";
                UpdateStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0x8B, 0xA8));
            }
            finally
            {
                BtnCheckUpdates.IsEnabled = true;
            }
        }

        private void BrowseExternalBackup_Click(object sender, RoutedEventArgs e)
        {
            var folderDialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = L.T("Select External Backup Folder (e.g. Google Drive/Dropbox sync folder)")
            };

            if (folderDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                ExternalBackupPathInput.Text = folderDialog.SelectedPath;
            }
        }

        private void SaveExternalBackup_Click(object sender, RoutedEventArgs e)
        {
            var path = ExternalBackupPathInput.Text.Trim();

            if (!string.IsNullOrWhiteSpace(path) && !System.IO.Directory.Exists(path))
            {
                _dialogService.ShowMessage(L.T("Invalid Path"), L.T("The selected directory does not exist or is inaccessible."));
                return;
            }

            var settings = _applicationState.Settings;
            settings.ExternalBackupDirectory = string.IsNullOrWhiteSpace(path) ? null : path;
            _settingsManager.Save(settings);

            _dialogService.ShowMessage(L.T("Saved"), L.T("External backup location saved. Next time a server backup runs, it will be automatically replicated here."));
        }

        private async void ExportBundle_Click(object sender, RoutedEventArgs e)
        {
            BtnExportBundle.IsEnabled = false;
            ExportBundleStatusText.Visibility = Visibility.Visible;
            ExportBundleStatusText.Text = L.T("⏳ Generating support bundle (This may take a moment)...");
            ExportBundleStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x89, 0xB4, 0xFA));

            try
            {
                // Put it on Desktop by default
                string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string bundlePath = await _diagnosticService.GenerateSupportBundleAsync(desktopPath);

                ExportBundleStatusText.Text = L.F("✅ Bundle saved to Desktop: {0}", System.IO.Path.GetFileName(bundlePath));
                ExportBundleStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1));

                // Select file in explorer
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{bundlePath}\"");
            }
            catch (Exception ex)
            {
                ExportBundleStatusText.Text = L.F("❌ Failed to generate bundle: {0}", ex.Message);
                ExportBundleStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0x38, 0xA8));
            }
            finally
            {
                BtnExportBundle.IsEnabled = true;
            }
        }

        // ── UWP Loopback Fix ─────────────────────────────────────────────────
        // "Fix Bedrock LAN / Localhost" button — wires to UwpLoopbackHelper.
        // The button and its status TextBlock should be named BtnFixUwpLoopback
        // and UwpLoopbackStatusText in the XAML (add them to the Network section).

        private async void BtnFixUwpLoopback_Click(object sender, RoutedEventArgs e)
        {
            // Guard: check if element exists (XAML may not have it yet in older builds).
            if (FindName("BtnFixUwpLoopback") is not System.Windows.Controls.Button btn) return;
            System.Windows.Controls.TextBlock? statusText = FindName("UwpLoopbackStatusText") as System.Windows.Controls.TextBlock;

            btn.IsEnabled = false;

            try
            {
                // Fast-path: already exempt — no need for another UAC prompt.
                // Awaited on the UI thread so the check (up to ~5s for CheckNetIsolation.exe)
                // can never block/park the UI thread.
                if (await UwpLoopbackHelper.IsExemptionPresentAsync())
                {
                    if (statusText != null)
                    {
                        statusText.Text = L.T("✅ Loopback exemption is already active. Bedrock can connect to localhost.");
                        statusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1));
                        statusText.Visibility = Visibility.Visible;
                    }
                    return;
                }

                if (statusText != null)
                {
                    statusText.Text = L.T("⏳ Requesting elevation — please approve the UAC prompt...");
                    statusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x89, 0xB4, 0xFA));
                    statusText.Visibility = Visibility.Visible;
                }

                bool success = await UwpLoopbackHelper.ApplyExemptionAsync();

                if (statusText != null)
                {
                    if (success)
                    {
                        statusText.Text = L.T("✅ Loopback exemption applied! Restart Minecraft Bedrock and try connecting to localhost.");
                        statusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xA6, 0xE3, 0xA1));
                    }
                    else
                    {
                        statusText.Text = L.T("⚠ Could not apply the exemption. You may have cancelled the UAC prompt, or CheckNetIsolation.exe is unavailable.");
                        statusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF9, 0xE2, 0xAF));
                    }
                    statusText.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                if (statusText != null)
                {
                    statusText.Text = $"❌ Error: {ex.Message}";
                    statusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0x8B, 0xA8));
                    statusText.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                btn.IsEnabled = true;
            }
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
                e.Handled = true;
            }
            catch
            {
                // Ignore
            }
        }

        private async void ChangeRootDirectory_Click(object sender, RoutedEventArgs e)
        {
            BtnChangeRootDirectory.IsEnabled = false;
            try
            {
                string? selectedPath = await _dialogService.OpenFolderDialogAsync("Select a new PocketMC Root Directory");
                if (string.IsNullOrWhiteSpace(selectedPath))
                {
                    return;
                }

                string currentRoot = _applicationState.Settings.AppRootPath ?? "";
                string targetPath = RootDirectorySetupHelper.ResolveRootPath(selectedPath);

                if (string.Equals(currentRoot, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    _dialogService.ShowMessage(L.T("Invalid Directory"), L.T("The selected directory is the same as the current root folder."), DialogType.Warning);
                    return;
                }

                // Check bi-directional nesting/containment
                if (!string.IsNullOrEmpty(currentRoot) && !string.IsNullOrEmpty(targetPath))
                {
                    string normCurrent = Path.GetFullPath(currentRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string normTarget = Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

                    if (normTarget.StartsWith(normCurrent, StringComparison.OrdinalIgnoreCase) ||
                        normCurrent.StartsWith(normTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        _dialogService.ShowMessage(L.T("Invalid Directory"), L.T("The selected directory cannot be nested within or overlap with the current root directory."), DialogType.Error);
                        return;
                    }
                }

                // Check if any server is running
                var instances = _registry.GetAll();
                bool anyRunning = instances.Any(i => _serverLifecycleService.IsRunning(i.Id));
                if (anyRunning)
                {
                    _dialogService.ShowMessage(L.T("Active Servers Running"), L.T("All running servers must be stopped before changing the root directory."), DialogType.Error);
                    return;
                }

                // Show confirmation dialog with Transfer vs Update options
                var confirmResult = await _dialogService.ShowDialogAsync(
                    "Change Location & Transfer Data",
                    "Do you want to transfer (move) all your existing servers, runtimes, and playit binaries to the new location?\n\n" +
                    "• Transfer Data: Moves everything to the new folder. (Recommended)\n" +
                    "• Update Reference Only: Only updates the path settings, leaving your files in the old folder.",
                    DialogType.Question,
                    showCancel: true,
                    primaryButtonText: "Transfer Data",
                    secondaryButtonText: "Update Reference Only",
                    cancelButtonText: "Cancel");

                if (confirmResult == DialogResult.Cancel || confirmResult == DialogResult.Dismiss)
                {
                    return;
                }

                using var maintenance = await new PocketMC.Application.Services.Instances.InstanceOperationCoordinator().BeginMaintenanceAsync();
                bool playitWasRunning = _playitAgentService.IsRunning;
                if (playitWasRunning)
                {
                    await _playitAgentService.StopAsync();
                }

                try
                {
                    if (confirmResult == DialogResult.Yes) // Transfer Data
                    {
                        // Copy files to target path
                        try
                        {
                            if (Directory.Exists(currentRoot))
                            {
                                await _dialogService.ShowProgressDialogAsync(
                                    "Transferring Data",
                                    "Transferring files to the new root directory... Do not close PocketMC.",
                                    async (progress) =>
                                    {
                                        await PocketMC.Domain.Storage.FileUtils.CopyDirectoryAsync(currentRoot, targetPath, progress);
                                    });
                            }
                        }
                        catch (Exception ex)
                        {
                            _dialogService.ShowMessage("Transfer Failed", L.F("Failed to copy data to the new folder:\n\n{0}", ex.Message), DialogType.Error);
                            return;
                        }

                        // Rewrite only paths contained in the old root; genuine external paths stay external.
                        foreach (string metadataPath in (Directory.Exists(Path.Combine(targetPath, "servers")) ? Directory.EnumerateFiles(Path.Combine(targetPath, "servers"), ".pocket-mc.json", SearchOption.AllDirectories) : Array.Empty<string>()))
                        {
                            var metadata = System.Text.Json.JsonSerializer.Deserialize<PocketMC.Domain.Models.InstanceMetadata>(File.ReadAllText(metadataPath));
                            if (metadata == null) continue;
                            string? Relocate(string? value)
                            {
                                if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value)) return value;
                                string relative = Path.GetRelativePath(currentRoot, value);
                                return PocketMC.Domain.Security.PathSafety.ValidateContainedPath(targetPath, relative) ?? value;
                            }
                            metadata.CustomJavaPath = Relocate(metadata.CustomJavaPath);
                            metadata.CustomBackupDirectory = Relocate(metadata.CustomBackupDirectory);
                            metadata.SimpleVoiceChatConfigPath = Relocate(metadata.SimpleVoiceChatConfigPath);
                            PocketMC.Domain.Storage.FileUtils.AtomicWriteAllText(metadataPath, System.Text.Json.JsonSerializer.Serialize(metadata));
                        }
                        // Update Settings
                        var settings = _settingsManager.Load();
                        settings.AppRootPath = targetPath;
                        _settingsManager.Save(settings);
                        _applicationState.ApplySettings(settings);
                        _registry.Refresh();

                        if (!string.Equals(_settingsManager.Load().AppRootPath, targetPath, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("The new location could not be persisted. Original files have been preserved.");

                        // Try delete old directory
                        try
                        {
                            if (Directory.Exists(currentRoot))
                            {
                                await PocketMC.Domain.Storage.FileUtils.CleanDirectoryAsync(currentRoot);
                            }
                        }
                        catch (Exception ex)
                        {
                            _dialogService.ShowMessage("Cleanup Warning", L.F("The data was transferred successfully and settings updated, but some files in the old folder could not be deleted:\n\n{0}\n\nYou can safely delete the old folder manually.", ex.Message), DialogType.Warning);
                            RootDirectoryPathInput.Text = targetPath;
                            return;
                        }

                        _dialogService.ShowMessage(L.T("Success"), L.T("The data has been successfully transferred and the root directory updated."), DialogType.Information);
                    }
                    else if (confirmResult == DialogResult.No) // Update Reference Only
                    {
                        var settings = _settingsManager.Load();
                        settings.AppRootPath = targetPath;
                        _settingsManager.Save(settings);
                        _applicationState.ApplySettings(settings);
                        _registry.Refresh();

                        _dialogService.ShowMessage(L.T("Success"), L.T("Root directory reference updated. No files were moved."), DialogType.Information);
                    }

                    RootDirectoryPathInput.Text = targetPath;
                }
                finally
                {
                    if (playitWasRunning)
                    {
                        if (await _playitAgentService.EnsurePlayitRuntimeAsync())
                        {
                            _playitAgentService.Start();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Error", L.F("An unexpected error occurred: {0}", ex.Message), DialogType.Error);
            }
            finally
            {
                BtnChangeRootDirectory.IsEnabled = true;
            }
        }

        // ── Backup & Restore Handlers ────────────────────────────────────────

        private void BackupSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new SettingsBackupDialogWindow(SettingsBackupDialogMode.Backup)
                {
                    Owner = Window.GetWindow(this)
                };

                dialog.ShowDialog();
                if (!dialog.Confirmed)
                {
                    return;
                }

                var categories = dialog.GetSelectedCategories();
                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = L.T("Save Settings Backup"),
                    Filter = "PocketMC Settings Backup (*.json)|*.json|All Files (*.*)|*.*",
                    FileName = $"PocketMC-Settings-Backup-{DateTime.Now:yyyy-MM-dd}.json",
                    DefaultExt = ".json"
                };

                if (saveFileDialog.ShowDialog() == true)
                {
                    var currentSettings = _settingsManager.Load();
                    string json = _settingsBackupService.ExportToJson(currentSettings, categories);
                    File.WriteAllText(saveFileDialog.FileName, json);

                    _dialogService.ShowMessage(
                        "Backup Saved",
                        L.F("Your settings backup has been saved successfully to:\n{0}", saveFileDialog.FileName),
                        DialogType.Information);
                }
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Backup Failed", L.F("Could not save settings backup:\n{0}", ex.Message), DialogType.Error);
            }
        }

        private async void RestoreSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var openFileDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = L.T("Select PocketMC Settings Backup File"),
                    Filter = "PocketMC Settings Backup (*.json)|*.json|All Files (*.*)|*.*",
                    CheckFileExists = true
                };

                if (openFileDialog.ShowDialog() != true)
                {
                    return;
                }

                string fileContent = File.ReadAllText(openFileDialog.FileName);
                SettingsBackupPackage package;
                try
                {
                    package = _settingsBackupService.DeserializePackage(fileContent);
                }
                catch (Exception ex)
                {
                    _dialogService.ShowMessage(
                        "Invalid Backup File",
                        L.F("The selected file is not a valid PocketMC settings backup package.\n\nDetails: {0}", ex.Message),
                        DialogType.Error);
                    return;
                }

                var available = _settingsBackupService.GetAvailableCategories(package);
                var dialog = new SettingsBackupDialogWindow(SettingsBackupDialogMode.Restore, available)
                {
                    Owner = Window.GetWindow(this)
                };

                dialog.ShowDialog();
                if (!dialog.Confirmed)
                {
                    return;
                }

                var categoriesToRestore = dialog.GetSelectedCategories();
                var currentSettings = _settingsManager.Load();
                var mergedSettings = _settingsBackupService.RestoreFromPackage(currentSettings, package, categoriesToRestore);

                _settingsManager.Save(mergedSettings);
                _applicationState.ApplySettings(mergedSettings);
                LocalizationService.Instance.SetLanguage(mergedSettings.Language);
                PocketMC.Infrastructure.Storage.DownloadTuning.Apply(mergedSettings);

                // Apply visual/theme changes
                if (Window.GetWindow(this) as MainWindow is MainWindow mainWin)
                {
                    mainWin.ApplyTheme();
                    mainWin.RequestMicaUpdate();
                }

                // Apply startup & sleep services
                try
                {
                    _windowsStartupService.Apply(mergedSettings);
                }
                catch { }

                _sleepPreventionCoordinator.Refresh();

                if (mergedSettings.EnableDiscordRpc)
                    _discordRpcService.Initialize();
                else
                    _discordRpcService.Shutdown();

                // Refresh Page UI
                LoadSettingsIntoUI();

                await _dialogService.ShowDialogAsync(
                    "Settings Restored",
                    "The selected settings have been successfully restored.\n\nPocketMC will now restart to apply all configuration changes.",
                    DialogType.Information,
                    showCancel: false,
                    primaryButtonText: "Restart");

                RestartApplication();
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Restore Failed", L.F("Could not restore settings:\n{0}", ex.Message), DialogType.Error);
            }
        }

        private static void RestartApplication()
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    using var proc = Process.GetCurrentProcess();
                    exePath = proc.MainModule?.FileName;
                }

                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    var startInfo = new ProcessStartInfo
                    {
                        FileName = exePath,
                        UseShellExecute = true
                    };

                    if (Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    {
                        var entryAssembly = System.Reflection.Assembly.GetEntryAssembly()?.Location;
                        if (!string.IsNullOrWhiteSpace(entryAssembly))
                        {
                            startInfo.ArgumentList.Add(entryAssembly);
                        }
                    }

                    Process.Start(startInfo);
                }
            }
            catch { }

            System.Windows.Application.Current.Shutdown();
        }

        private async void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            var confirmResult = await _dialogService.ShowDialogAsync(
                "Reset All Settings",
                "Are you sure you want to reset all app settings to default values?\n\n" +
                "• Your server instances, worlds, and files will NOT be deleted.\n" +
                "• Appearance, behavior toggles, API configurations, and notifications will be reset to factory defaults.",
                DialogType.Question,
                showCancel: false,
                primaryButtonText: "Reset Settings",
                secondaryButtonText: "Cancel");

            if (confirmResult != DialogResult.Yes)
            {
                return;
            }

            try
            {
                var defaultSettings = new AppSettings();
                _settingsManager.Save(defaultSettings);
                _applicationState.ApplySettings(defaultSettings);

                try { _windowsStartupService.Apply(defaultSettings); } catch { }

                await _dialogService.ShowDialogAsync(
                    "Settings Reset",
                    "PocketMC settings have been reset to defaults.\n\nPocketMC will now restart to apply default configurations.",
                    DialogType.Information,
                    showCancel: false,
                    primaryButtonText: "Restart");

                RestartApplication();
            }
            catch (Exception ex)
            {
                _dialogService.ShowMessage("Reset Failed", L.F("Could not reset settings:\n{0}", ex.Message), DialogType.Error);
            }
        }
    }
}
