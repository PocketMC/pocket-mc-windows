using PocketMC.Infrastructure.Configuration;
using PocketMC.RemoteControl.Models;
using PocketMC.RemoteControl.Hosting;
using PocketMC.Domain.Models;
using PocketMC.RemoteControl.Tunnels;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Application.Services.Shell;

namespace PocketMC.RemoteControl.Services;

public sealed class RemoteControlCoordinator
{
    private readonly ApplicationState _applicationState;
    private readonly SettingsManager _settingsManager;
    private readonly RemoteDashboardHost _dashboardHost;
    private readonly RemoteTunnelManager _tunnelManager;
    private readonly LocalNetworkAddressService _localNetworkAddressService;
    private readonly Infrastructure.WindowsToastNotificationService? _toastNotificationService;
    private string? _lastNotifiedTunnelUrl;
    private string? _tunnelBlockedError;

    public RemoteControlCoordinator(
        ApplicationState applicationState,
        SettingsManager settingsManager,
        RemoteDashboardHost dashboardHost,
        RemoteTunnelManager tunnelManager,
        LocalNetworkAddressService localNetworkAddressService,
        Infrastructure.WindowsToastNotificationService? toastNotificationService = null)
    {
        _applicationState = applicationState;
        _settingsManager = settingsManager;
        _dashboardHost = dashboardHost;
        _tunnelManager = tunnelManager;
        _localNetworkAddressService = localNetworkAddressService;
        _toastNotificationService = toastNotificationService;
    }

    public RemoteDashboardStatus GetStatus()
    {
        RemoteControlSettings settings = _applicationState.Settings.RemoteControl;
        RemoteTunnelStatus tunnelStatus = _tunnelManager.GetStatus();
        return new RemoteDashboardStatus
        {
            Enabled = settings.Enabled,
            HostRunning = _dashboardHost.IsRunning,
            Port = settings.Port,
            AccessMode = settings.AccessMode,
            LocalUrls = _localNetworkAddressService.GetLocalUrls(settings.Port),
            PublicUrl = tunnelStatus.PublicUrl,
            TunnelRunning = tunnelStatus.IsRunning,
            TunnelError = _tunnelBlockedError ?? tunnelStatus.ErrorMessage
        };
    }

    public async Task StartHostAsync(CancellationToken cancellationToken = default)
    {
        var settings = _applicationState.Settings;
        bool previousEnabled = settings.RemoteControl.Enabled;

        settings.RemoteControl.Enabled = true;

        try
        {
            await _dashboardHost.StartAsync(cancellationToken);
            _settingsManager.Save(settings);
        }
        catch
        {
            settings.RemoteControl.Enabled = previousEnabled;
            _settingsManager.Save(settings);
            throw;
        }
    }

    public async Task StopHostAsync(CancellationToken cancellationToken = default)
    {
        _lastNotifiedTunnelUrl = null;
        _tunnelBlockedError = null;
        _applicationState.Settings.RemoteControl.Enabled = false;
        _settingsManager.Save(_applicationState.Settings);
        await _tunnelManager.StopAsync(cancellationToken);
        await _dashboardHost.StopAsync(cancellationToken);
    }

    public async Task RestartAllAsync(CancellationToken cancellationToken = default)
    {
        if (!_applicationState.Settings.RemoteControl.Enabled)
        {
            return;
        }

        await StopAllAsync(cancellationToken);
        await StartTunnelAsync(cancellationToken);
    }

    public async Task<RemoteTunnelStartResult> StartTunnelAsync(CancellationToken cancellationToken = default)
    {
        var remoteSettings = _applicationState.Settings.RemoteControl;
        if (!remoteSettings.Enabled)
        {
            return RemoteTunnelStartResult.Failed("Remote Control is disabled.");
        }

        // Publishing the dashboard over an internet-facing tunnel with authentication disabled
        // would hand out an unauthenticated remote admin console. Only the public tunnel is
        // refused in that case - the dashboard host itself is always started:
        //  - in public access modes it binds to 127.0.0.1 (loopback only, nothing exposed), and
        //  - it is safe to run while only the (refused) internet tunnel is withheld.
        // The public tunnel can only ever be started from this one guarded path
        // (the host itself only queries tunnel status, never starts it), so refusing the tunnel
        // here is airtight. Note: refusing the HOST too would break LAN/loopback dashboard
        // access for no-auth public-mode users - the regression this layout prevents.
        bool publicTunnelWithoutAuth =
            !remoteSettings.RequireAuthentication &&
            remoteSettings.AccessMode != RemoteAccessMode.LanOnly;

        await _dashboardHost.StartAsync(cancellationToken);

        if (publicTunnelWithoutAuth)
        {
            await _tunnelManager.StopAsync(cancellationToken);
            _tunnelBlockedError =
                "Can't start public tunnel because password authentication is off. " +
                "Remote Control is running on LAN only.";
            return RemoteTunnelStartResult.Failed(_tunnelBlockedError);
        }

        _tunnelBlockedError = null;
        var result = await _tunnelManager.StartAsync(cancellationToken);

        if (result.Success && !string.IsNullOrEmpty(result.PublicUrl))
        {
            _ = NotifyDiscordOfRemoteControlUrlAsync(result.PublicUrl);

            if (_applicationState.Settings.EnableRemoteControlNotifications &&
                _lastNotifiedTunnelUrl != result.PublicUrl &&
                _toastNotificationService != null)
            {
                _lastNotifiedTunnelUrl = result.PublicUrl;
                _toastNotificationService.ShowRemoteControlStarted();
            }
        }

        return result;
    }

    private string? _lastNotifiedUrl;

    private async Task NotifyDiscordOfRemoteControlUrlAsync(string publicUrl)
    {
        var settings = _applicationState.Settings;
        if (!settings.EnableDiscordNotifications || string.IsNullOrEmpty(settings.DiscordUserId) || string.IsNullOrEmpty(settings.DiscordApiKey))
        {
            return;
        }

        if (_lastNotifiedUrl == publicUrl)
        {
            return; // Avoid duplicate DMs
        }
        
        var candidateUrls = new List<string>();
        if (!string.IsNullOrEmpty(settings.DiscordApiUrl))
        {
            candidateUrls.Add(settings.DiscordApiUrl);
        }
        candidateUrls.AddRange(PocketMC.Infrastructure.Configuration.AppConfig.DiscordApiUrls);
        
        if (candidateUrls.Count == 0)
        {
            return;
        }

        using var client = new System.Net.Http.HttpClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.DiscordApiKey);

        var payload = new
        {
            user_id = settings.DiscordUserId,
            message = $"Hey! Your PocketMC Remote Control Dashboard is now online at: {publicUrl}"
        };

        var jsonString = System.Text.Json.JsonSerializer.Serialize(payload);

        foreach (var url in candidateUrls)
        {
            try
            {
                using var content = new System.Net.Http.StringContent(jsonString, System.Text.Encoding.UTF8, "application/json");
                var response = await client.PostAsync($"{url.TrimEnd('/')}/send-dm", content);
                if (response.IsSuccessStatusCode)
                {
                    _lastNotifiedUrl = publicUrl;
                    break; // Success, stop trying fallbacks
                }
            }
            catch (Exception)
            {
                // Ignore failure and try the next fallback URL
            }
        }
    }

    public Task StopTunnelAsync(CancellationToken cancellationToken = default)
    {
        _lastNotifiedTunnelUrl = null;
        _tunnelBlockedError = null;
        return _tunnelManager.StopAsync(cancellationToken);
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        _lastNotifiedTunnelUrl = null;
        _tunnelBlockedError = null;
        await _tunnelManager.StopAsync(cancellationToken);
        await _dashboardHost.StopAsync(cancellationToken);
    }
}

