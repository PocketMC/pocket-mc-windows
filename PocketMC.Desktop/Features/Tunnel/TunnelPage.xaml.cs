using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Desktop.Localization;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Domain.Models;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.OS;
using PocketMC.Infrastructure.Tunnel;

namespace PocketMC.Desktop.Features.Tunnel
{
    public partial class TunnelPage : Page
    {
        private enum TunnelUiState
        {
            Missing,
            Downloading,
            CheckingRuntime,
            UpdatingRuntime,
            UpdateRequired,
            AwaitingSetupCode,
            Provisioning,
            Ready,
            Starting,
            ReauthRequired,
            Connected
        }

        private readonly ApplicationState _applicationState;
        private readonly PlayitAgentService _playitAgentService;
        private readonly PlayitApiClient _playitApiClient;
        private readonly PlayitPartnerProvisioningClient _partnerProvisioningClient;
        private readonly IAppNavigationService _navigationService;
        private readonly IDialogService _dialogService;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<TunnelPage> _logger;
        private bool _isSubscribed;
        private int _refreshVersion;
        private TunnelUiState _currentUiState = TunnelUiState.Missing;
        private bool _hasInitialLoaded;

        /// <summary>
        /// Tracks the current tunnel inventory so management actions can look up tunnel data by ID.
        /// </summary>
        public static readonly DependencyProperty IsLoadingProperty =
            DependencyProperty.Register(nameof(IsLoading), typeof(bool), typeof(TunnelPage), new PropertyMetadata(true));

        public bool IsLoading
        {
            get => (bool)GetValue(IsLoadingProperty);
            set => SetValue(IsLoadingProperty, value);
        }

        private readonly ObservableCollection<TunnelData> _currentTunnels = new();

        public TunnelPage(
            ApplicationState applicationState,
            PlayitAgentService playitAgentService,
            PlayitApiClient playitApiClient,
            PlayitPartnerProvisioningClient partnerProvisioningClient,
            IAppNavigationService navigationService,
            IDialogService dialogService,
            IServiceProvider serviceProvider,
            ILogger<TunnelPage> logger)
        {
            InitializeComponent();
            _applicationState = applicationState;
            _playitAgentService = playitAgentService;
            _playitApiClient = playitApiClient;
            _partnerProvisioningClient = partnerProvisioningClient;
            _navigationService = navigationService;
            _dialogService = dialogService;
            _serviceProvider = serviceProvider;
            _logger = logger;

            TunnelList.ItemsSource = _currentTunnels;
            ScrollViewerHelper.EnableMouseWheelScrolling(this, TunnelScrollViewer);

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_hasInitialLoaded)
            {
                IsLoading = true;
            }
            SubscribeToAgent();
            await RefreshStatusAsync();
            _hasInitialLoaded = true;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ScrollViewerHelper.DisableMouseWheelScrolling(this);
            UnsubscribeFromAgent();
            // Important: we no longer cancel download on unload,
            // as it runs statefully in the background and can complete while another tab is active.
        }

        private void SubscribeToAgent()
        {
            if (_isSubscribed) return;

            _playitAgentService.OnStateChanged += OnPlayitAgentStateChanged;
            _playitAgentService.OnTunnelRunning += OnPlayitTunnelRunning;
            _playitAgentService.OnDownloadStatusChanged += OnPlayitDownloadStatusChanged;
            _playitAgentService.OnDownloadProgressChanged += OnPlayitDownloadProgressChanged;
            _isSubscribed = true;
        }

        private void UnsubscribeFromAgent()
        {
            if (!_isSubscribed) return;

            _playitAgentService.OnStateChanged -= OnPlayitAgentStateChanged;
            _playitAgentService.OnTunnelRunning -= OnPlayitTunnelRunning;
            _playitAgentService.OnDownloadStatusChanged -= OnPlayitDownloadStatusChanged;
            _playitAgentService.OnDownloadProgressChanged -= OnPlayitDownloadProgressChanged;
            _isSubscribed = false;
        }

        private void OnPlayitDownloadStatusChanged(object? sender, bool isDownloading)
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshStatusAsync()));
        }

        private void OnPlayitDownloadProgressChanged(object? sender, DownloadProgress progressValue)
        {
            Dispatcher.Invoke(() =>
            {
                if (!_playitAgentService.IsDownloadingBinary) return;

                DownloadProgressBar.Visibility = Visibility.Visible;
                TxtDownloadProgress.Visibility = Visibility.Visible;

                if (progressValue.TotalBytes > 0)
                {
                    DownloadProgressBar.IsIndeterminate = false;
                    DownloadProgressBar.Value = progressValue.Percentage;
                    TxtDownloadProgress.Text =
                        $"{Math.Round(progressValue.Percentage)}% \u2022 {FormatBytes(progressValue.BytesRead)} / {FormatBytes(progressValue.TotalBytes)}";
                }
                else
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    TxtDownloadProgress.Text = L.F("Downloaded {0}...", FormatBytes(progressValue.BytesRead));
                }
            });
        }

        private void OnPlayitAgentStateChanged(object? sender, PlayitAgentState state)
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshStatusAsync()));
        }

        private void OnPlayitTunnelRunning(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshStatusAsync()));
        }

        private async Task RefreshStatusAsync()
        {
            int refreshVersion = Interlocked.Increment(ref _refreshVersion);

            try
            {
                if (!_applicationState.IsConfigured)
                {
                    ToolTipService.SetToolTip(AgentPathInfoIcon, "App root not configured");
                    SetUiState(TunnelUiState.Missing, "Missing", L.T("PocketMC is not configured with an app root path yet."), Brushes.Orange);
                    ShowNoTunnels(L.T("Finish PocketMC setup before managing tunnels."));
                    UpdateActionButtons(binaryExists: false);
                    return;
                }

                string executablePath = _applicationState.GetPlayitExecutablePath();
                ToolTipService.SetToolTip(AgentPathInfoIcon, executablePath);
                bool binaryExists = File.Exists(executablePath);
                bool partialExists = File.Exists(executablePath + ".partial");

                bool isDownloading = _playitAgentService.IsDownloadingBinary;

                if (!isDownloading)
                {
                    DownloadProgressBar.Visibility = Visibility.Collapsed;
                    DownloadProgressBar.IsIndeterminate = false;
                    TxtDownloadProgress.Visibility = Visibility.Collapsed;
                    TxtDownloadProgress.Text = string.Empty;
                }

                if (isDownloading)
                {
                    SetUiState(TunnelUiState.UpdatingRuntime, L.T("Updating Playit..."), L.T("PocketMC is downloading and verifying a compatible Playit runtime."), Brushes.DeepSkyBlue);
                    ShowNoTunnels(L.T("The tunnel list will appear after the agent is downloaded and connected."));
                    UpdateActionButtons(binaryExists);
                    return;
                }

                if (_playitAgentService.State == PlayitAgentState.CheckingRuntime)
                {
                    SetUiState(TunnelUiState.CheckingRuntime, L.T("Checking Playit..."), L.T("PocketMC is validating the installed Playit runtime."), Brushes.DeepSkyBlue);
                    ShowNoTunnels(L.T("Waiting for Playit runtime validation."));
                    UpdateActionButtons(binaryExists);
                    return;
                }

                if (_playitAgentService.State == PlayitAgentState.UpdatingRuntime)
                {
                    SetUiState(TunnelUiState.UpdatingRuntime, L.T("Updating Playit..."), L.T("PocketMC is replacing the incompatible Playit runtime."), Brushes.DeepSkyBlue);
                    ShowNoTunnels(L.T("Waiting for Playit runtime repair."));
                    UpdateActionButtons(binaryExists);
                    return;
                }

                if (!binaryExists)
                {
                    string detail = partialExists
                        ? "A partial agent download was found. Click Download Agent to resume the transfer."
                        : "playit.exe is missing from the tunnel folder. Download the agent to enable public tunnels.";
                    SetUiState(TunnelUiState.Missing, "Missing", detail, Brushes.Orange);
                    ShowNoTunnels(L.T("Download the Playit agent to begin tunnel setup."));
                    UpdateActionButtons(binaryExists: false);
                    return;
                }

                if (!_playitAgentService.IsRuntimeReady)
                {
                    SetUiState(
                        TunnelUiState.UpdateRequired,
                        "Playit update required",
                        _playitAgentService.LastErrorMessage ?? "The installed Playit runtime has not passed compatibility verification. Retry the update before connecting.",
                        Brushes.Orange);
                    ShowNoTunnels(L.T("Repair the Playit runtime before managing tunnels."));
                    UpdateActionButtons(binaryExists);
                    return;
                }

                switch (_playitAgentService.State)
                {
                    case PlayitAgentState.ProvisioningAgent:
                        SetUiState(TunnelUiState.Provisioning, "Provisioning", L.T("PocketMC is linking your Playit account and creating a self-managed agent."), Brushes.DeepSkyBlue);
                        ShowNoTunnels(L.T("Waiting for Playit provisioning to finish."));
                        UpdateActionButtons(binaryExists: true);
                        return;

                    case PlayitAgentState.Starting:
                        SetUiState(TunnelUiState.Starting, "Starting", L.T("Launching the Playit agent and waiting for the tunnel service to come online."), Brushes.Gold);
                        ShowNoTunnels(L.T("Waiting for the Playit agent to finish starting."));
                        UpdateActionButtons(binaryExists: true);
                        return;

                    case PlayitAgentState.AwaitingSetupCode:
                        SetUiState(TunnelUiState.AwaitingSetupCode, L.T("Awaiting Setup"), L.T("Click Setup Agent to link your Playit.gg account."), Brushes.Gold);
                        ShowNoTunnels(L.T("Link Playit with a setup code to load tunnel information."));
                        UpdateActionButtons(binaryExists: true);
                        return;

                    case PlayitAgentState.Connected:
                        await RefreshTunnelInventoryAsync(refreshVersion);
                        UpdateActionButtons(binaryExists: true);
                        return;

                    case PlayitAgentState.ReauthRequired:
                        SetUiState(
                            TunnelUiState.ReauthRequired,
                            "Reconnect Required",
                            _playitAgentService.LastErrorMessage ?? "The saved Playit credentials are no longer valid. Click Setup Agent to connect again.",
                            Brushes.Orange);
                        ShowNoTunnels(L.T("Reconnect Playit to restore tunnel access."));
                        UpdateActionButtons(binaryExists: true);
                        return;

                    case PlayitAgentState.Error:
                    case PlayitAgentState.Disconnected:
                    case PlayitAgentState.Stopped:
                    default:
                        bool hasPartnerConnection = !string.IsNullOrWhiteSpace(_playitAgentService.PartnerConnection?.AgentSecretKey);
                        SetUiState(
                            hasPartnerConnection ? TunnelUiState.Ready : TunnelUiState.AwaitingSetupCode,
                            hasPartnerConnection ? "Ready" : "Awaiting Setup",
                            hasPartnerConnection
                                ? "PocketMC has Playit credentials saved. Click Connect to start the embedded agent."
                                : "Click Setup Agent to link your Playit.gg account.",
                            hasPartnerConnection ? Brushes.Silver : Brushes.Gold);
                        ShowNoTunnels(
                            hasPartnerConnection
                                ? "Connect the Playit agent to load tunnel information."
                                : "Link Playit with the setup wizard to load tunnel information.");
                        UpdateActionButtons(binaryExists: true);
                        return;
                }
            }
            finally
            {
                if (refreshVersion == _refreshVersion)
                {
                    IsLoading = false;
                }
            }
        }

        private async Task RefreshTunnelInventoryAsync(int refreshVersion)
        {
            try
            {
                TunnelListResult result = await _playitApiClient.GetTunnelsAsync();
                if (refreshVersion != _refreshVersion)
                {
                    return;
                }

                if (result.Success)
                {
                    int tunnelCount = result.Tunnels.Count;
                    string detail = tunnelCount > 0
                        ? L.F("Connected. {0} tunnel(s) currently available.", tunnelCount)
                        : "Connected. The agent is online, but no tunnels have been created yet.";

                    SetUiState(TunnelUiState.Connected, "Connected", detail, Brushes.LimeGreen);
                    ShowTunnels(
                        result.Tunnels,
                        tunnelCount > 0
                            ? "Tunnel routing is active."
                            : "Create or start a server tunnel to see entries here.");
                    return;
                }

                if (result.RequiresClaim)
                {
                    SetUiState(
                        TunnelUiState.AwaitingSetupCode,
                        "Awaiting Setup",
                        result.ErrorMessage ?? "PocketMC needs a Playit setup code. Click Setup Agent to get started.",
                        Brushes.Gold);
                    ShowNoTunnels(L.T("Link Playit to load your tunnels."));
                    return;
                }

                if (result.IsTokenInvalid)
                {
                    _playitAgentService.RecoverFromInvalidSecret("The Playit agent was deleted from playit.gg. Click Setup Agent to link a new agent.");
                    SetUiState(
                        TunnelUiState.AwaitingSetupCode,
                        "Awaiting Setup",
                        "The Playit agent was deleted from playit.gg. Click Setup Agent to link a new agent.",
                        Brushes.Gold);
                    ShowNoTunnels(L.T("Click Setup Agent to link your Playit.gg account."));
                    UpdateActionButtons(binaryExists: true);
                    return;
                }

                SetUiState(TunnelUiState.Connected, "Connected", L.T("The Playit agent is online, but the tunnel API could not be reached right now."), Brushes.LimeGreen);
                ShowNoTunnels(result.ErrorMessage ?? L.T("Tunnel data is temporarily unavailable."));
            }
            catch (Exception ex)
            {
                if (refreshVersion != _refreshVersion)
                {
                    return;
                }

                _logger.LogWarning(ex, "Failed to refresh Playit tunnel inventory.");
                SetUiState(TunnelUiState.Connected, "Connected", L.T("The Playit agent is online, but PocketMC could not refresh the tunnel list."), Brushes.LimeGreen);
                ShowNoTunnels(L.T("Retry in a moment or click Refresh to try again."));
            }
        }

        private void SetUiState(TunnelUiState uiState, string status, string detail, Brush foreground)
        {
            _currentUiState = uiState;
            TxtStatusValue.Text = status;
            TxtStatusValue.Foreground = foreground;
            TxtStatusDetail.Text = detail;
        }

        private void ShowNoTunnels(string message)
        {
            IsLoading = false;
            _currentTunnels.Clear();
            TunnelList.Visibility = Visibility.Collapsed;
            TxtTunnelListStatus.Visibility = Visibility.Collapsed;
            EmptyStateCard.Visibility = Visibility.Visible;
            TxtEmptyStateMessage.Text = string.IsNullOrEmpty(message) ? "Click 'Create Tunnel' to expose your server to the internet." : message;
        }

        private void ShowTunnels(IReadOnlyCollection<TunnelData> tunnels, string message)
        {
            IsLoading = false;
            if (tunnels.Count == 0)
            {
                ShowNoTunnels(message);
                return;
            }

            var existingIds = _currentTunnels.Select(t => t.Id).ToList();
            var newIds = tunnels.Select(t => t.Id).ToList();

            foreach (var id in existingIds.Except(newIds))
            {
                var toRemove = _currentTunnels.First(t => t.Id == id);
                _currentTunnels.Remove(toRemove);
            }

            foreach (var newTunnel in tunnels)
            {
                var existing = _currentTunnels.FirstOrDefault(t => t.Id == newTunnel.Id);
                if (existing != null)
                {
                    existing.Name = newTunnel.Name;
                    existing.Port = newTunnel.Port;
                    existing.PublicAddress = newTunnel.PublicAddress;
                    existing.NumericAddress = newTunnel.NumericAddress;
                    existing.TunnelType = newTunnel.TunnelType;
                    existing.Protocol = newTunnel.Protocol;
                    existing.IsEnabled = newTunnel.IsEnabled;
                    existing.HasAgentOrigin = newTunnel.HasAgentOrigin;
                    existing.AgentId = newTunnel.AgentId;
                    existing.LocalIp = newTunnel.LocalIp;
                }
                else
                {
                    _currentTunnels.Add(newTunnel);
                }
            }

            TunnelList.Visibility = Visibility.Visible;
            EmptyStateCard.Visibility = Visibility.Collapsed;
            TxtTunnelListStatus.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            TxtTunnelListStatus.Text = message;

            if (_currentTunnels.Any(t => !t.HasPublicAddress))
            {
                _ = QueueContinuousCheckAsync(_refreshVersion);
            }
        }

        private async Task QueueContinuousCheckAsync(int version)
        {
            await Task.Delay(2500);
            if (_refreshVersion == version)
            {
                _ = RefreshStatusAsync();
            }
        }

        // ─── Attribution ─────────────────────────────────────────────────

        private void BtnVisitPlayit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = PocketMC.Infrastructure.Configuration.AppConfig.LinkPlayitWebsite,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to open playit.gg in browser.");
            }
        }

        private void BtnManageAgents_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = PocketMC.Infrastructure.Configuration.AppConfig.LinkPlayitAgents,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to open playit.gg/account/agents in browser.");
            }
        }

        // ─── Clipboard ───────────────────────────────────────────────────

        private async void BtnCopyAddress_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Wpf.Ui.Controls.Button btn && btn.Tag is string address && !string.IsNullOrEmpty(address))
            {
                bool ok = await Infrastructure.ClipboardHelper.TrySetTextAsync(address, isCurrent: () => btn.IsLoaded && Equals(btn.Tag, address));
                if (ok)
                {
                    btn.Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Checkmark24 };
                    var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    timer.Tick += (s, args) =>
                    {
                        btn.Icon = new Wpf.Ui.Controls.SymbolIcon { Symbol = Wpf.Ui.Controls.SymbolRegular.Copy24 };
                        timer.Stop();
                    };
                    timer.Start();
                }
                else
                {
                    _logger.LogWarning("Failed to copy tunnel address to clipboard.");
                    AppDialog.ShowWarning(L.T("Clipboard Error"), L.T("Failed to copy. The clipboard may be locked by another application."));
                }
            }
        }

        // ─── Rename ──────────────────────────────────────────────────────

        private void TunnelName_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is not TextBox tb || tb.Tag is not string tunnelId) return;
            TunnelData? tunnel = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
            if (tunnel == null) return;

            bool changed = !string.Equals(tb.Text?.Trim(), tunnel.Name, StringComparison.Ordinal);
            SetSaveButtonEnabled(tb, changed);
        }

        private void TunnelName_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is TextBox tb)
            {
                // Trigger the adjacent Save button
                Wpf.Ui.Controls.Button? saveBtn = FindSiblingButton(tb);
                if (saveBtn != null && saveBtn.IsEnabled)
                {
                    saveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                Keyboard.ClearFocus();
                Focus();
                e.Handled = true;
            }
        }

        private async void BtnSaveName_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not string tunnelId) return;

            TunnelData? tunnel = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
            if (tunnel == null) return;

            // Find the name TextBox in the same row
            TextBox? tb = FindSiblingTextBox(btn);
            string newName = tb?.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(newName))
            {
                if (tb != null) tb.Text = tunnel.Name;
                btn.IsEnabled = false;
                return;
            }

            if (string.Equals(newName, tunnel.Name, StringComparison.Ordinal))
            {
                btn.IsEnabled = false;
                return;
            }

            btn.IsEnabled = false;
            TunnelActionResult result = await _playitApiClient.RenameTunnelAsync(tunnelId, newName);
            if (result.Success)
            {
                tunnel.Name = newName;
            }
            else
            {
                if (tb != null) tb.Text = tunnel.Name;
                ShowInlineError(tunnelId, L.F("Rename failed: {0}", result.ErrorMessage));
            }
        }

        // ─── Enable / Disable ────────────────────────────────────────────

        private bool _suppressToggle;

        private async void ToggleEnabled_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressToggle) return;
            if (sender is not Wpf.Ui.Controls.ToggleSwitch toggle || toggle.Tag is not string tunnelId) return;

            bool desiredEnabled = toggle.IsChecked == true;
            TunnelData? tunnel = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
            if (tunnel == null) return;

            // Optimistic update
            tunnel.IsEnabled = desiredEnabled;

            TunnelActionResult result = await _playitApiClient.EnableTunnelAsync(tunnelId, desiredEnabled);
            if (!result.Success)
            {
                // Rollback
                tunnel.IsEnabled = !desiredEnabled;
                _suppressToggle = true;
                toggle.IsChecked = !desiredEnabled;
                _suppressToggle = false;
                ShowInlineError(tunnelId, L.F("Toggle failed: {0}", result.ErrorMessage));
            }
        }

        // ─── Delete ──────────────────────────────────────────────────────

        private async void BtnDeleteTunnel_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not string tunnelId) return;

            TunnelData? tunnel = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
            string displayName = tunnel?.Name ?? tunnelId;

            DialogResult confirm = await _dialogService.ShowDialogAsync(
                "Delete Tunnel",
                L.F("Are you sure you want to delete \"{0}\"?\n\nThis action cannot be undone.", displayName),
                DialogType.Question,
                showCancel: true);

            if (confirm != Core.Interfaces.DialogResult.Ok && confirm != Core.Interfaces.DialogResult.Yes)
            {
                return;
            }

            TunnelActionResult result = await _playitApiClient.DeleteTunnelAsync(tunnelId);
            if (result.Success)
            {
                // Remove from local state and refresh
                var toRemove = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
                if (toRemove != null)
                {
                    _currentTunnels.Remove(toRemove);
                }

                if (_currentTunnels.Count == 0)
                {
                    ShowNoTunnels(L.T("All tunnels deleted. Create or start a server tunnel to see entries here."));
                }
            }
            else
            {
                ShowInlineError(tunnelId, L.F("Delete failed: {0}", result.ErrorMessage));
            }
        }

        // ─── Update Local Port ───────────────────────────────────────────

        private void TunnelPort_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is not TextBox tb || tb.Tag is not string tunnelId) return;
            TunnelData? tunnel = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
            if (tunnel == null) return;

            bool changed = !string.Equals(tb.Text?.Trim(), tunnel.Port.ToString(), StringComparison.Ordinal);
            SetSaveButtonEnabled(tb, changed);
        }

        private void TunnelPort_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && sender is TextBox tb)
            {
                Wpf.Ui.Controls.Button? saveBtn = FindSiblingButton(tb);
                if (saveBtn != null && saveBtn.IsEnabled)
                {
                    saveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                Keyboard.ClearFocus();
                Focus();
                e.Handled = true;
            }
        }

        private async void BtnSavePort_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Wpf.Ui.Controls.Button btn || btn.Tag is not string tunnelId) return;

            TunnelData? tunnel = _currentTunnels.FirstOrDefault(t => t.Id == tunnelId);
            if (tunnel == null || !tunnel.HasAgentOrigin) return;

            TextBox? tb = FindSiblingTextBox(btn);
            if (!int.TryParse(tb?.Text?.Trim(), out int newPort) || newPort < 1 || newPort > 65535)
            {
                if (tb != null) tb.Text = tunnel.Port.ToString();
                btn.IsEnabled = false;
                ShowInlineError(tunnelId, "Invalid port number (1–65535).");
                return;
            }

            if (newPort == tunnel.Port)
            {
                btn.IsEnabled = false;
                return;
            }

            int previousPort = tunnel.Port;
            string localIp = tunnel.LocalIp ?? "127.0.0.1";

            btn.IsEnabled = false;
            TunnelActionResult result = await _playitApiClient.UpdateTunnelAsync(
                tunnelId, localIp, newPort, tunnel.AgentId, tunnel.IsEnabled);

            if (result.Success)
            {
                tunnel.Port = newPort;
            }
            else
            {
                if (tb != null) tb.Text = previousPort.ToString();
                ShowInlineError(tunnelId, L.F("Port update failed: {0}", result.ErrorMessage));
            }
        }

        // ─── Inline error display ────────────────────────────────────────

        /// <summary>
        /// Finds the error TextBlock for a tunnel row and shows a transient inline error message.
        /// Auto-hides after 6 seconds.
        /// </summary>
        private void ShowInlineError(string tunnelId, string message)
        {
            _logger.LogWarning("Tunnel action error ({TunnelId}): {Message}", tunnelId, message);

            // Walk the visual tree to find the error TextBlock in the correct tunnel row
            TextBlock? errorBlock = FindErrorBlockForTunnel(tunnelId);
            if (errorBlock == null)
            {
                _logger.LogDebug("Could not find inline error TextBlock for tunnel {TunnelId}.", tunnelId);
                return;
            }

            errorBlock.Text = message;
            errorBlock.Visibility = Visibility.Visible;

            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            timer.Tick += (s, args) =>
            {
                errorBlock.Visibility = Visibility.Collapsed;
                errorBlock.Text = string.Empty;
                timer.Stop();
            };
            timer.Start();
        }

        private TextBlock? FindErrorBlockForTunnel(string tunnelId)
        {
            for (int i = 0; i < TunnelList.Items.Count; i++)
            {
                if (TunnelList.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter container)
                {
                    TextBlock? tb = FindChildByTag<TextBlock>(container, tunnelId);
                    if (tb != null) return tb;
                }
            }

            return null;
        }

        private static T? FindChildByTag<T>(DependencyObject parent, string tag) where T : FrameworkElement
        {
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T element && element.Tag is string s && s == tag)
                {
                    return element;
                }

                T? found = FindChildByTag<T>(child, tag);
                if (found != null) return found;
            }

            return null;
        }

        // ─── Save-button helpers ─────────────────────────────────────────

        /// <summary>
        /// Walks up from a TextBox to its parent panel and finds the adjacent
        /// <see cref="Wpf.Ui.Controls.Button"/> with Content == "Save".
        /// </summary>
        private static Wpf.Ui.Controls.Button? FindSiblingButton(TextBox textBox)
        {
            DependencyObject? parent = VisualTreeHelper.GetParent(textBox);
            // Walk up until we hit a Grid (the row container)
            while (parent != null && parent is not Grid)
            {
                parent = VisualTreeHelper.GetParent(parent);
            }

            if (parent == null) return null;

            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is Wpf.Ui.Controls.Button btn && btn.Content is string s && s == "Save")
                {
                    return btn;
                }
            }

            return null;
        }

        /// <summary>
        /// From a Save button, walks its parent to find the TextBox that shares the same Tag (tunnel ID).
        /// </summary>
        private static TextBox? FindSiblingTextBox(Wpf.Ui.Controls.Button button)
        {
            string? targetTag = button.Tag as string;
            if (targetTag == null) return null;

            DependencyObject? parent = VisualTreeHelper.GetParent(button);
            while (parent != null && parent is not Grid)
            {
                parent = VisualTreeHelper.GetParent(parent);
            }

            if (parent == null) return null;

            return FindChildByTag<TextBox>(parent, targetTag);
        }

        /// <summary>
        /// Enables or disables the Save button adjacent to the given TextBox.
        /// </summary>
        private static void SetSaveButtonEnabled(TextBox textBox, bool enabled)
        {
            Wpf.Ui.Controls.Button? saveBtn = FindSiblingButton(textBox);
            if (saveBtn != null)
            {
                saveBtn.IsEnabled = enabled;
            }
        }

        // ─── Action buttons ──────────────────────────────────────────────

        private void UpdateActionButtons(bool binaryExists)
        {
            bool partialExists = _applicationState.IsConfigured && File.Exists(_applicationState.GetPlayitExecutablePath() + ".partial");
            bool isDownloading = _playitAgentService.IsDownloadingBinary;
            bool hasSavedConnection = !string.IsNullOrWhiteSpace(_playitAgentService.PartnerConnection?.AgentSecretKey);

            bool runtimeReady = _playitAgentService.IsRuntimeReady;
            BtnDownloadAgent.Visibility = binaryExists && runtimeReady ? Visibility.Collapsed : Visibility.Visible;
            BtnDownloadAgent.IsEnabled = !isDownloading;
            BtnDownloadAgent.Content = partialExists ? "Resume Download" : binaryExists ? "Repair Playit" : "Download Agent";

            // Setup Agent is ONLY shown when no saved connection exists (needs setup)
            BtnSetupAgent.Visibility = (!hasSavedConnection && binaryExists && runtimeReady) ? Visibility.Visible : Visibility.Collapsed;
            BtnSetupAgent.IsEnabled = !isDownloading && binaryExists && runtimeReady;

            // Connect is shown when there IS a saved connection (just needs to start the agent)
            BtnConnect.Visibility = hasSavedConnection ? Visibility.Visible : Visibility.Collapsed;
            BtnConnect.Content = L.T("Connect");
            BtnConnect.IsEnabled =
                !isDownloading &&
                binaryExists &&
                runtimeReady &&
                _currentUiState is TunnelUiState.Ready or TunnelUiState.AwaitingSetupCode;

            BtnDisconnect.Visibility = hasSavedConnection ? Visibility.Visible : Visibility.Collapsed;
            BtnDisconnect.IsEnabled = !isDownloading && hasSavedConnection;

            BtnDeleteAgent.Visibility = binaryExists ? Visibility.Visible : Visibility.Collapsed;
            BtnDeleteAgent.IsEnabled = !isDownloading && !_playitAgentService.IsRunning;

            BtnRefresh.IsEnabled = !isDownloading;
        }

        private void BtnDownloadAgent_Click(object sender, RoutedEventArgs e)
        {
            if (!_applicationState.IsConfigured || _playitAgentService.IsDownloadingBinary)
            {
                return;
            }

            TxtDownloadProgress.Visibility = Visibility.Visible;
            TxtDownloadProgress.Text = L.T("Starting download...");

            _ = _playitAgentService.DownloadAgentAsync();
        }

        /// <summary>
        /// Opens the Setup Agent wizard as a detail page.
        /// </summary>
        private async void BtnSetupAgent_Click(object sender, RoutedEventArgs e)
        {
            var dialog = ActivatorUtilities.CreateInstance<PlayitSetupWizardDialog>(_serviceProvider);
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowDialog();

            if (dialog.SetupCompleted)
            {
                await RefreshStatusAsync();
            }
        }

        /// <summary>
        /// Starts or restarts the Playit agent when saved credentials already exist.
        /// </summary>
        private async void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            if (!_applicationState.IsConfigured || _playitAgentService.IsDownloadingBinary)
            {
                await RefreshStatusAsync();
                return;
            }

            if (!await _playitAgentService.EnsurePlayitRuntimeAsync())
            {
                await RefreshStatusAsync();
                return;
            }

            if (!File.Exists(_applicationState.GetPlayitExecutablePath()))
            {
                await RefreshStatusAsync();
                return;
            }

            if (string.IsNullOrWhiteSpace(_playitAgentService.PartnerConnection?.AgentSecretKey))
            {
                BtnSetupAgent_Click(sender, e);
                return;
            }

            try
            {
                SetUiState(TunnelUiState.Starting, "Starting", L.T("Launching the Playit agent and waiting for it to connect."), Brushes.Gold);
                ShowNoTunnels(L.T("Waiting for the Playit agent to come online."));

                if (_playitAgentService.IsRunning)
                {
                    await _playitAgentService.RestartAsync();
                }
                else
                {
                    _playitAgentService.Start();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Manual Playit connection attempt failed.");
                SetUiState(TunnelUiState.UpdateRequired, L.T("Playit update required"), L.F("PocketMC could not start the validated agent: {0}", ex.Message), Brushes.Orange);
            }

            UpdateActionButtons(binaryExists: true);
            await RefreshStatusAsync();
        }

        private async void BtnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            var confirm = await _dialogService.ShowDialogAsync(
                "Disconnect Playit Agent",
                "Are you sure you want to disconnect?\n\nThis will completely wipe your local agent secret key and configuration, making this agent unusable.\n\nNote: The old agent will still exist on your playit.gg account. You will need to manually delete it from their website.",
                PocketMC.Desktop.Core.Interfaces.DialogType.Warning,
                showCancel: true);

            if (confirm != PocketMC.Desktop.Core.Interfaces.DialogResult.Ok && confirm != PocketMC.Desktop.Core.Interfaces.DialogResult.Yes)
            {
                return;
            }

            _playitAgentService.Disconnect();
            await RefreshStatusAsync();
        }

        private async void BtnDeleteAgent_Click(object sender, RoutedEventArgs e)
        {
            var confirm = await _dialogService.ShowDialogAsync(
                "Delete Agent Binary",
                "Are you sure you want to delete the playit.exe binary?\n\nThis will remove the executable from the PocketMC folder. You can download it again later.",
                PocketMC.Desktop.Core.Interfaces.DialogType.Question,
                showCancel: true);

            if (confirm != PocketMC.Desktop.Core.Interfaces.DialogResult.Ok && confirm != PocketMC.Desktop.Core.Interfaces.DialogResult.Yes)
            {
                return;
            }

            bool success = false;
            while (!success)
            {
                try
                {
                    success = await _playitAgentService.DeleteAgentBinaryAsync();
                    if (success)
                    {
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete Playit agent binary.");
                }

                var result = await _dialogService.ShowDialogAsync(
                    "Could not delete Playit agent",
                    "PocketMC stopped the agent, but Windows is still blocking access to playit.exe.",
                    PocketMC.Desktop.Core.Interfaces.DialogType.Error,
                    showCancel: true,
                    primaryButtonText: "Force Stop & Retry",
                    secondaryButtonText: "Open Folder",
                    cancelButtonText: "Restart Required");

                if (result == PocketMC.Desktop.Core.Interfaces.DialogResult.Yes)
                {
                    continue;
                }
                else if (result == PocketMC.Desktop.Core.Interfaces.DialogResult.No)
                {
                    try
                    {
                        string tunnelDir = Path.Combine(_applicationState.GetRequiredAppRootPath(), "tunnel");
                        if (Directory.Exists(tunnelDir))
                        {
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = tunnelDir,
                                UseShellExecute = true
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to open tunnel directory.");
                    }
                    break;
                }
                else
                {
                    break;
                }
            }

            await RefreshStatusAsync();
        }

        private async void BtnCreateTunnel_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new CreateTunnelDialog(_playitApiClient);
            dialog.Owner = Window.GetWindow(this);
            dialog.ShowDialog();

            if (dialog.TunnelCreated)
            {
                // Refresh the tunnel list so the newly created tunnel appears immediately
                await RefreshStatusAsync();
            }
        }

        private PlayitConsoleWindow? _consoleWindow;

        private void BtnViewLogs_Click(object sender, RoutedEventArgs e)
        {
            if (_consoleWindow == null || !_consoleWindow.IsLoaded)
            {
                _consoleWindow = new PlayitConsoleWindow(_playitAgentService, _applicationState)
                {
                    Owner = Window.GetWindow(this)
                };
                _consoleWindow.Closed += (s, args) => _consoleWindow = null;
                _consoleWindow.Show();
            }
            else
            {
                _consoleWindow.Activate();
                if (_consoleWindow.WindowState == WindowState.Minimized)
                {
                    _consoleWindow.WindowState = WindowState.Normal;
                }
            }
        }

        private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            await RefreshStatusAsync();
        }

        private void BtnNetworkStatus_Click(object sender, RoutedEventArgs e)
        {
            var playitStatusPage = _serviceProvider.GetRequiredService<PlayitStatusPage>();
            _navigationService.NavigateToDetailPage(
                playitStatusPage,
                "Playit Network Status",
                DetailRouteKind.PlayitNetworkStatus,
                DetailBackNavigation.Tunnel);
        }

        private void BtnPortsMap_Click(object sender, RoutedEventArgs e)
        {
            var portsMapPage = _serviceProvider.GetRequiredService<PortsMapPage>();
            _navigationService.NavigateToDetailPage(
                portsMapPage,
                "Ports Map",
                DetailRouteKind.PortsMap,
                DetailBackNavigation.Tunnel);
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }

            string[] units = { "B", "KB", "MB", "GB" };
            double size = bytes;
            int unitIndex = 0;

            while (size >= 1024 && unitIndex < units.Length - 1)
            {
                size /= 1024;
                unitIndex++;
            }

            return $"{size:0.#} {units[unitIndex]}";
        }
    }
}

