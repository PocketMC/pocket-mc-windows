using System.Text.Json;
using PocketMC.Desktop.Tests.TestSupport.Utilities;
using PocketMC.Domain.Models;

namespace PocketMC.Desktop.Tests.Features.Settings;

public sealed class CustomTunnelSettingsTests
{
    [Fact]
    public void InstanceMetadata_LegacyJsonWithoutTunnelFields_DefaultsAutoCreatePlayitTunnelToTrue()
    {
        const string legacyJson = """
        {
          "Id": "11111111-1111-1111-1111-111111111111",
          "Name": "Legacy Server",
          "ServerType": "Vanilla",
          "MinecraftVersion": "1.20.4"
        }
        """;

        InstanceMetadata? metadata = JsonSerializer.Deserialize<InstanceMetadata>(legacyJson);

        Assert.NotNull(metadata);
        Assert.True(metadata.AutoCreatePlayitTunnel);
        Assert.Null(metadata.CustomTunnelAddress);
    }

    [Fact]
    public void InstanceMetadata_CustomTunnelConfiguration_RoundTripsCleanly()
    {
        var original = new InstanceMetadata
        {
            Id = Guid.NewGuid(),
            Name = "Custom Tunneled Server",
            AutoCreatePlayitTunnel = false,
            CustomTunnelAddress = "play.custom.example:25565"
        };

        string json = JsonSerializer.Serialize(original);
        InstanceMetadata? roundTripped = JsonSerializer.Deserialize<InstanceMetadata>(json);

        Assert.NotNull(roundTripped);
        Assert.False(roundTripped.AutoCreatePlayitTunnel);
        Assert.Equal("play.custom.example:25565", roundTripped.CustomTunnelAddress);
    }

    [Fact]
    public void PreStartAgentWarning_IsGatedOnlyOnAutoCreatePlayitTunnel()
    {
        string dashboardActions = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Dashboard",
            "DashboardActionsViewModel.cs"));
        string consolePage = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Console",
            "ServerConsolePage.xaml.cs"));

        Assert.Contains("if (vm.Metadata.AutoCreatePlayitTunnel)", dashboardActions, StringComparison.Ordinal);
        Assert.Contains("if (_metadata.AutoCreatePlayitTunnel)", consolePage, StringComparison.Ordinal);
    }

    [Fact]
    public void NewInstanceAndSettingsUi_ExposeOnlyToggleAndCustomAddress()
    {
        string newInstanceXaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "InstanceCreation",
            "NewInstancePage.xaml"));
        string serverSettingsXaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        Assert.Contains("ChkAutoCreatePlayitTunnel", newInstanceXaml, StringComparison.Ordinal);
        Assert.Contains("TxtCustomTunnelAddress", newInstanceXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("CmbCustomPlayitTunnel", newInstanceXaml, StringComparison.Ordinal);

        Assert.Contains("General.AutoCreatePlayitTunnel", serverSettingsXaml, StringComparison.Ordinal);
        Assert.Contains("General.CustomTunnelAddress", serverSettingsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("AvailablePlayitTunnels", serverSettingsXaml, StringComparison.Ordinal);
    }
}
