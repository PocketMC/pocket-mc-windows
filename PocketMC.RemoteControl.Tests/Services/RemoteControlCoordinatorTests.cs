using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.RemoteControl.Services;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Configuration;
using Moq;
using PocketMC.RemoteControl;
using PocketMC.RemoteControl;

namespace PocketMC.RemoteControl.Tests.Services;

public sealed class RemoteControlCoordinatorTests
{
    [Fact]
    public async Task StartHostAsync_FailureDoesNotPersistEnabledState()
    {
        var appState = new ApplicationState();
        appState.Settings.RemoteControl.Enabled = false;
        appState.Settings.RemoteControl.Port = -1; // Invalid port, will cause StartAsync to fail

        string tempFile = Path.GetTempFileName();
        try
        {
            var settingsManager = new SettingsManager(tempFile);

            var host = new RemoteDashboardHost(
                appState, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
                new Mock<Microsoft.Extensions.Logging.ILogger<RemoteDashboardHost>>().Object, null, null, null);

            var coordinator = new RemoteControlCoordinator(
                appState, settingsManager, host, null!, null!, null!);

            await Assert.ThrowsAnyAsync<Exception>(() => coordinator.StartHostAsync());

            Assert.False(appState.Settings.RemoteControl.Enabled);

            var reloadedSettings = settingsManager.Load();
            Assert.False(reloadedSettings.RemoteControl.Enabled);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    // Regression (ticket "remote host not even starting"): a security guard once refused the
    // WHOLE StartTunnelAsync flow when authentication was off, so the dashboard host - which
    // binds to the LAN and is safe without auth - never started, and only the LAN IP remained
    // in the UI. The host must ALWAYS start; only the public tunnel is refused.
    [Fact]
    public async Task StartTunnelAsync_WithoutAuthentication_StartsTheHostButRefusesThePublicTunnel()
    {
        var appState = new ApplicationState();
        appState.Settings.AppRootPath = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appState.Settings.AppRootPath);
        appState.Settings.RemoteControl.Enabled = true;
        appState.Settings.RemoteControl.RequireAuthentication = false;
        appState.Settings.RemoteControl.AccessMode = RemoteAccessMode.CloudflaredQuickTunnel;
        appState.Settings.RemoteControl.TunnelProviderId = "cloudflared-quick";
        using var portListener = new TcpListener(IPAddress.Loopback, 0);
        portListener.Start();
        appState.Settings.RemoteControl.Port = ((IPEndPoint)portListener.LocalEndpoint).Port;
        portListener.Stop();

        string tempFile = Path.GetTempFileName();
        RemoteDashboardHost? host = null;
        try
        {
            var settingsManager = new SettingsManager(tempFile);
            var paths = new InstancePathService(appState);
            var registry = new InstanceRegistry(paths, NullLogger<InstanceRegistry>.Instance);
            var manager = new InstanceManager(registry, paths, appState, Mock.Of<IAssetProvider>(), NullLogger<InstanceManager>.Instance, Mock.Of<IServiceProvider>());
            var detector = new PocketMC.Infrastructure.Instances.GeyserDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService());
            var lifecycle = new Mock<IServerLifecycleService>();
            var address = new PocketMC.RemoteControl.Services.LocalNetworkAddressService();
            var tunnelManager = new RemoteTunnelManager(appState, Array.Empty<IRemoteTunnelProvider>());
            host = new RemoteDashboardHost(appState,
                new RemoteStatusService(registry, lifecycle.Object, null!, address, appState, null!, detector),
                new RemoteInstanceControlService(registry, lifecycle.Object),
                new RemotePlayerActionService(appState, registry, lifecycle.Object, new RemoteAuditLogService()),
                new RemoteConsoleWebSocketHandler(lifecycle.Object), new RemoteAuditLogService(), new RemoteRequestLimiter(), lifecycle.Object,
                tunnelManager, address, new RemoteAuthenticationService(), NullLogger<RemoteDashboardHost>.Instance,
                registry, new ServerConfigurationService(manager, detector));

            var coordinator = new RemoteControlCoordinator(
                appState, settingsManager, host, tunnelManager, address, null!);

            RemoteTunnelStartResult result = await coordinator.StartTunnelAsync();

            // The public tunnel is refused (auth is off) ...
            Assert.False(result.Success);
            Assert.Contains("authentication", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            // ... but the dashboard host itself must be running and GetStatus() must surface the tunnel error.
            Assert.True(host.IsRunning, "The dashboard host must start even when the public tunnel is refused.");

            var status = coordinator.GetStatus();
            Assert.True(status.HostRunning);
            Assert.False(status.TunnelRunning);
            Assert.Null(status.PublicUrl);
            Assert.Contains("authentication", status.TunnelError, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LAN only", status.TunnelError, StringComparison.OrdinalIgnoreCase);

            // Verify the dashboard host is actually serving requests without authentication.
            using var httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{appState.Settings.RemoteControl.Port}") };
            using var response = await httpClient.GetAsync("/api/status");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            if (host is { } runningHost && runningHost.IsRunning)
            {
                await runningHost.StopAsync();
            }
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task StartTunnelAsync_WithoutAuthentication_AllowsLanOnlyAccessMode()
    {
        var appState = new ApplicationState();
        appState.Settings.AppRootPath = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(appState.Settings.AppRootPath);
        appState.Settings.RemoteControl.Enabled = true;
        appState.Settings.RemoteControl.RequireAuthentication = false;
        appState.Settings.RemoteControl.AccessMode = RemoteAccessMode.LanOnly;
        using var portListener = new TcpListener(IPAddress.Loopback, 0);
        portListener.Start();
        appState.Settings.RemoteControl.Port = ((IPEndPoint)portListener.LocalEndpoint).Port;
        portListener.Stop();

        string tempFile = Path.GetTempFileName();
        RemoteDashboardHost? host = null;
        try
        {
            var settingsManager = new SettingsManager(tempFile);
            var paths = new InstancePathService(appState);
            var registry = new InstanceRegistry(paths, NullLogger<InstanceRegistry>.Instance);
            var manager = new InstanceManager(registry, paths, appState, Mock.Of<IAssetProvider>(), NullLogger<InstanceManager>.Instance, Mock.Of<IServiceProvider>());
            var detector = new PocketMC.Infrastructure.Instances.GeyserDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService());
            var lifecycle = new Mock<IServerLifecycleService>();
            var address = new PocketMC.RemoteControl.Services.LocalNetworkAddressService();
            var tunnelManager = new RemoteTunnelManager(appState, Array.Empty<IRemoteTunnelProvider>());
            host = new RemoteDashboardHost(appState,
                new RemoteStatusService(registry, lifecycle.Object, null!, address, appState, null!, detector),
                new RemoteInstanceControlService(registry, lifecycle.Object),
                new RemotePlayerActionService(appState, registry, lifecycle.Object, new RemoteAuditLogService()),
                new RemoteConsoleWebSocketHandler(lifecycle.Object), new RemoteAuditLogService(), new RemoteRequestLimiter(), lifecycle.Object,
                tunnelManager, address, new RemoteAuthenticationService(), NullLogger<RemoteDashboardHost>.Instance,
                registry, new ServerConfigurationService(manager, detector));

            var coordinator = new RemoteControlCoordinator(
                appState, settingsManager, host, tunnelManager, address, null!);

            RemoteTunnelStartResult result = await coordinator.StartTunnelAsync();

            // LAN-only mode: no auth guard applies at all. The host is up; with an empty
            // provider set the tunnel manager reports "provider not available", which proves
            // the flow reached it (the auth refusal message would have been different).
            Assert.True(host.IsRunning);
            Assert.DoesNotContain("authentication", result.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (host is { } runningHost && runningHost.IsRunning)
            {
                await runningHost.StopAsync();
            }
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}

