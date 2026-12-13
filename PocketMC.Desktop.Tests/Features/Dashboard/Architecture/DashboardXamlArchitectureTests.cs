using PocketMC.Desktop.Tests.TestSupport.Utilities;
namespace PocketMC.Desktop.Tests.Features.Dashboard.Architecture;

public sealed class DashboardXamlArchitectureTests
{
    [Fact]
    public void InstanceCardMetadata_UsesLabeledFieldsInsteadOfDenseInlineText()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Dashboard",
            "DashboardPage.xaml"));

        string metadataXaml = ExtractMetadataSection(xaml);

        Assert.Contains("MetadataItemLabel", metadataXaml);
        Assert.Contains("Text=\"{Binding LastPlayedLabelText}\"", metadataXaml);
        Assert.Contains("{Binding LastPlayedValueText}", metadataXaml);
        Assert.DoesNotContain("{Binding LastPlayedText}\" FontSize=\"11\"", metadataXaml);
    }

    [Fact]
    public void InstanceCardMetadata_DoesNotRepeatMetricFields()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Dashboard",
            "DashboardPage.xaml"));

        string metadataXaml = ExtractMetadataSection(xaml);

        Assert.DoesNotContain("Text=\"RAM\"", metadataXaml);
        Assert.DoesNotContain("Text=\"Slots\"", metadataXaml);
        Assert.DoesNotContain("{Binding MemoryValueText}", metadataXaml);
        Assert.DoesNotContain("{Binding PlayerLimitValueText}", metadataXaml);
    }

    [Fact]
    public void InstanceCard_HasNoHoverOrFocusAccentBorderTriggers()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Dashboard",
            "DashboardPage.xaml"));

        int cardStart = xaml.IndexOf("<ui:Card Padding=\"16,14\"", StringComparison.Ordinal);
        int cardStyleEnd = xaml.IndexOf("</ui:Card.Style>", cardStart, StringComparison.Ordinal);
        Assert.True(cardStart >= 0 && cardStyleEnd > cardStart);

        string cardStyleSection = xaml[cardStart..cardStyleEnd];
        Assert.DoesNotContain("IsMouseOver", cardStyleSection, StringComparison.Ordinal);
        Assert.DoesNotContain("IsKeyboardFocusWithin", cardStyleSection, StringComparison.Ordinal);
        Assert.DoesNotContain("IsFocused", cardStyleSection, StringComparison.Ordinal);
        Assert.DoesNotContain("AccentFillColorDefaultBrush", cardStyleSection, StringComparison.Ordinal);
        Assert.Contains("Binding=\"{Binding IsRunning}\"", cardStyleSection, StringComparison.Ordinal);
    }

    [Fact]
    public void AppXaml_CardControlStyle_HasNoHoverOrPressedTriggers()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "App.xaml"));

        int styleStart = xaml.IndexOf("TargetType=\"{x:Type ui:CardControl}\"", StringComparison.Ordinal);
        int styleEnd = xaml.IndexOf("</Style>", styleStart, StringComparison.Ordinal);
        Assert.True(styleStart >= 0 && styleEnd > styleStart);

        string cardControlStyle = xaml[styleStart..styleEnd];
        Assert.DoesNotContain("IsMouseOver", cardControlStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("IsPressed", cardControlStyle, StringComparison.Ordinal);
        Assert.DoesNotContain("CardBackgroundPointerOver", cardControlStyle, StringComparison.Ordinal);
    }

    [Fact]
    public void DashboardPage_WiresHideInstanceAndShowAllToggle()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Dashboard",
            "DashboardPage.xaml"));

        Assert.Contains("ShowAllInstances", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowAllFilterVisibility", xaml, StringComparison.Ordinal);
        Assert.Contains("HasOnlyHiddenInstances", xaml, StringComparison.Ordinal);
        Assert.Contains("ShowAllServersCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("ToggleHiddenCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("HideActionText", xaml, StringComparison.Ordinal);
    }

    private static string ExtractMetadataSection(string xaml)
    {
        int start = xaml.LastIndexOf("<!-- Metadata -->", StringComparison.Ordinal);
        int end = xaml.IndexOf("<!-- Metrics -->", start, StringComparison.Ordinal);

        Assert.True(start >= 0, "Metadata section marker was not found.");
        Assert.True(end > start, "Metrics section marker was not found after metadata.");

        return xaml[start..end];
    }
}
