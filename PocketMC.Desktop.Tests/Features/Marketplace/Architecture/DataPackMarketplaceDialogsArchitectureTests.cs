using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Tests.TestSupport.Utilities;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Desktop.Tests.Features.Marketplace.Architecture;

public sealed class DataPackMarketplaceDialogsArchitectureTests
{
    [Fact]
    public void SettingsWorldVM_DataPackBrowserInstall_UsesDependencyAndAddonInstallDialogs()
    {
        string vmSource = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "SettingsWorldVM.cs"));

        Assert.Contains("ResolveDependenciesAsync", vmSource);
        Assert.Contains("DependencyConfirmationWindow", vmSource);
        Assert.Contains("AddonInstallDialogWindow", vmSource);
        Assert.Contains("InstallResolvedDependencyAsync", vmSource);
        Assert.Contains("InstallModOrPluginDependencyAsync", vmSource);
    }

    [Fact]
    public void MapBrowserPage_DataPackInstall_SupportsAsyncDependencyFlowWithoutPrematureBackNavigation()
    {
        string browserSource = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Marketplace",
            "MapBrowserPage.xaml.cs"));

        Assert.Contains("OnDataPackInstallRequested", browserSource);
        Assert.Contains("RefreshInstalledStates", browserSource);
    }

    [Fact]
    public void DependencyConfirmationWindow_UsesCompactCardsWithoutInlineTechnicalDetailsBloat()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Marketplace",
            "DependencyConfirmationWindow.xaml"));

        Assert.Contains("KeyboardNavigation.TabNavigation=\"Cycle\"", xaml);
        Assert.Contains("IsCancel=\"True\"", xaml);
        Assert.DoesNotContain("Technical Details", xaml);
        Assert.DoesNotContain("Game Version:", xaml);
        Assert.Contains("DependencySubtitleConverter", xaml);
        Assert.Contains("ComputedVerticalScrollBarVisibility", xaml);
    }

    [Fact]
    public void DependencyConfirmationViewModel_WarningsDoNotBlockInstall_WhileIncompatibleDoes()
    {
        var warningVm = new DependencyConfirmationViewModel(new[]
        {
            new ResolvedDependency
            {
                ProjectId = "dp",
                ProjectTitle = "Gateways Data Pack",
                Type = DependencyType.Required,
                IsRoot = true,
                IsSelected = true,
                DownloadUrl = "https://example.test/dp.zip",
                TargetLocation = "datapacks/"
            },
            new ResolvedDependency
            {
                ProjectId = "mod",
                ProjectTitle = "Gateways Mod",
                Type = DependencyType.Required,
                IsSelected = false,
                IsCheckboxEnabled = false,
                Warning = "Requires mod 'Gateways Mod' — not supported on Vanilla servers."
            }
        });

        Assert.True(warningVm.HasWarnings);
        Assert.True(warningVm.HasNotices);
        Assert.False(warningVm.HasErrors);
        Assert.False(warningVm.IsBlockingNotice);
        Assert.True(warningVm.CanInstall);

        var conflictVm = new DependencyConfirmationViewModel(new[]
        {
            new ResolvedDependency
            {
                ProjectId = "dp",
                ProjectTitle = "Gateways Data Pack",
                Type = DependencyType.Required,
                IsRoot = true,
                IsSelected = true,
                DownloadUrl = "https://example.test/dp.zip"
            },
            new ResolvedDependency
            {
                ProjectId = "bad",
                ProjectTitle = "Conflicting Pack",
                Type = DependencyType.Incompatible,
                Error = "Incompatible with Conflicting Pack."
            }
        });

        Assert.True(conflictVm.IsBlockingNotice);
        Assert.False(conflictVm.CanInstall);
    }
    [Fact]
    public void MapBrowserPage_InstallUsesProjectIdRatherThanDisplaySlug()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop", "Features", "Marketplace", "MapBrowserPage.xaml"));
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop", "Features", "Marketplace", "MapBrowserPage.xaml.cs"));

        Assert.Contains("Tag=\"{Binding ProjectId}\"", xaml);
        Assert.DoesNotContain("Tag=\"{Binding Slug}\"", xaml);
        Assert.Contains("_curseForge.GetLatestVersionAsync(selectedProjectId, mc", source);
        Assert.Contains("OnDataPackInstallRequested(providerName, selectedProjectId)", source);
        Assert.Contains("_modrinth.GetLatestVersionAsync(selectedProjectId, cand)", source);
    }
}
