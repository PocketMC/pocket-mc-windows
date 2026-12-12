using PocketMC.Desktop.Tests.TestSupport.Utilities;
namespace PocketMC.Desktop.Tests.Features.Settings.Architecture;

public sealed class ServerSettingsXamlArchitectureTests
{
    [Fact]
    public void DefaultServerPortTextBindings_AreOneWayBecausePropertyIsReadOnly()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        Assert.DoesNotContain("{Binding DefaultServerPortText}", xaml);
        Assert.Contains("{Binding DefaultServerPortText, Mode=OneWay}", xaml);
    }

    [Fact]
    public void VersionUpdates_TargetVersionUsesDropdownInsteadOfFreeformText()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        Assert.DoesNotContain("Text=\"{Binding VersionUpdates.TargetMinecraftVersion", xaml);
        Assert.Contains("ItemsSource=\"{Binding VersionUpdates.TargetVersions}\"", xaml);
        Assert.Contains("SelectedItem=\"{Binding VersionUpdates.SelectedTargetVersion", xaml);
    }

    [Fact]
    public void VersionUpdates_ActionsAndProgressRenderInBottomActionBar()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        int bottomActionBarIndex = xaml.IndexOf("<!-- Bottom Action Bar -->", StringComparison.Ordinal);
        int mainLayoutIndex = xaml.IndexOf("<!-- Main Layout Grid -->", StringComparison.Ordinal);
        int applyCommandIndex = xaml.IndexOf("Command=\"{Binding VersionUpdates.ApplyMinecraftUpdateCommand}\"", StringComparison.Ordinal);
        int progressIndex = xaml.IndexOf("Value=\"{Binding VersionUpdates.UpdateProgressValue}\"", StringComparison.Ordinal);

        // ApplyCommand is now inside the Version Updates card (after Main Layout)
        Assert.True(applyCommandIndex > mainLayoutIndex, "ApplyCommand should be in the Version Updates tab content");
        // Progress bar should be in the bottom action bar
        Assert.InRange(progressIndex, bottomActionBarIndex, mainLayoutIndex);
    }

    [Fact]
    public void DataPacksSection_UsesModPluginParityUpdateCheckUi_WithoutInlineUpdateButton()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        int start = xaml.IndexOf("<!-- SUB-PAGE 2: DATA PACKS (Java) -->", StringComparison.Ordinal);
        int end = xaml.IndexOf("<!-- Empty Data Packs State -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string section = xaml[start..end];

        Assert.DoesNotContain("Visibility=\"{Binding HasUpdate", section);
        Assert.Contains("World.AutoUpdateDataPacks", section);
        Assert.Contains("World.UpdateAllDataPacksCommand", section);
        Assert.Contains("World.IsUpdatingAllDataPacks", section);
        Assert.Contains("Check for Updates", section);
        Assert.Contains("CheckUpdateCommand", section);
    }

    [Fact]
    public void MarketplaceServices_RegisterWpfAddonAutoUpdateDialogForStartupAutoUpdater()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        PocketMC.Desktop.Composition.ServiceCollectionExtensions.AddCoreInfrastructure(services);
        PocketMC.Desktop.Features.Marketplace.MarketplaceServiceCollectionExtensions.AddMarketplace(services);

        Assert.Contains(services, d => d.ServiceType == typeof(PocketMC.Application.Interfaces.Mods.IAddonAutoUpdateDialog));
        Assert.Contains(services, d => d.ServiceType == typeof(PocketMC.Infrastructure.Mods.AddonAutoUpdateService));
    }

    [Fact]
    public void SidebarWorldNavigationItem_MentionsDataPacksForJavaServers()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));
        string vm = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsViewModel.cs"));

        Assert.Contains("Content=\"{Binding WorldNavLabel, Mode=OneWay}\"", xaml);
        Assert.Contains("Profile.IsJava ? L.T(\"World & Data Packs\") : L.T(\"World & Files\")", vm);
    }

    [Fact]
    public void JavaResourcePackCard_HasAddonStyleControlsAndRequireToggle()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        int start = xaml.IndexOf("<!-- Resource Pack (Java) -->", StringComparison.Ordinal);
        int end = xaml.IndexOf("<!-- Empty Resource Pack State -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string section = xaml[start..end];

        Assert.Contains("World.AutoUpdateResourcePack", section);
        Assert.Contains("World.ImportLocalResourcePackCommand", section);
        Assert.Contains("World.RequireResourcePack", section);
        Assert.Contains("World.ToggleResourcePackCommand", section);
        Assert.Contains("World.CheckResourcePackUpdateCommand", section);
        Assert.Contains("World.ClearResourcePackCommand", section);
        Assert.Contains("World.IsResourcePackDisabled", section);
        Assert.Contains("World.ResourcePackTitle", section);
        Assert.Contains("World.ResourcePackIcon", section);
    }
}
