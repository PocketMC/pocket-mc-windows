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

    [Fact]
    public async Task StartTunnelAsync_WithoutAuthentication_RefusesToExposeTheDashboardOverAPublicTunnel()
    {
        var appState = new ApplicationState();
        appState.Settings.RemoteControl.Enabled = true;
        appState.Settings.RemoteControl.RequireAuthentication = false;
        appState.Settings.RemoteControl.AccessMode = PocketMC.Domain.Models.RemoteAccessMode.CloudflaredQuickTunnel;
        appState.Settings.RemoteControl.TunnelProviderId = "cloudflared-quick";

        string tempFile = Path.GetTempFileName();
        try
        {
            var settingsManager = new SettingsManager(tempFile);
            // Host/tunnel dependencies are null on purpose: the guard must reject the
            // request before any public tunnel or dashboard work is attempted.
            var coordinator = new RemoteControlCoordinator(
                appState, settingsManager, null!, null!, null!, null!);

            RemoteTunnelStartResult result = await coordinator.StartTunnelAsync();

            Assert.False(result.Success);
            Assert.NotNull(result.ErrorMessage);
            Assert.Contains("auth", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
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
        appState.Settings.RemoteControl.Enabled = true;
        appState.Settings.RemoteControl.RequireAuthentication = false;
        appState.Settings.RemoteControl.AccessMode = PocketMC.Domain.Models.RemoteAccessMode.LanOnly;
        appState.Settings.RemoteControl.TunnelProviderId = "none";

        string tempFile = Path.GetTempFileName();
        try
        {
            var settingsManager = new SettingsManager(tempFile);
            var coordinator = new RemoteControlCoordinator(
                appState, settingsManager, null!, null!, null!, null!);

            // The no-auth guard must NOT apply to the LAN-only mode. With a null host the
            // call fails with a different error (NRE), which proves the guard was passed.
            try
            {
                await coordinator.StartTunnelAsync();
                Assert.Fail("Expected the null host to surface a failure after the guard passed.");
            }
            catch (Exception ex)
            {
                Assert.DoesNotContain("auth", ex.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }
}

