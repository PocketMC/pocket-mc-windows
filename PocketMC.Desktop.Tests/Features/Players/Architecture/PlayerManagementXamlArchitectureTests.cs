using PocketMC.Desktop.Tests.TestSupport.Utilities;
namespace PocketMC.Desktop.Tests.Features.Players.Architecture;

public sealed class PlayerManagementXamlArchitectureTests
{
    [Fact]
    public void PlayerLists_StretchRowsToKeepColumnsAligned()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Players",
            "PlayerManagementPage.xaml"));

        Assert.Equal(3, CountOccurrences(xaml, "<ListView.ItemContainerStyle>"));
        Assert.Equal(3, CountOccurrences(xaml, "Property=\"HorizontalContentAlignment\" Value=\"Stretch\""));
        Assert.Equal(3, CountOccurrences(xaml, "<ContentPresenter HorizontalAlignment=\"{TemplateBinding HorizontalContentAlignment}\"/>"));
    }

    private static int CountOccurrences(string value, string expected)
    {
        int count = 0;
        int index = 0;
        while ((index = value.IndexOf(expected, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += expected.Length;
        }

        return count;
    }

    [Fact]
    public void ViewModel_GuardsJavaEntityDataQueryAndDoesNotLocalizeConsoleCommands()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Players",
            "PlayerManagementViewModel.cs"));

        Assert.Contains("if (IsServerOnline && UsesJavaNativePlayerData)", source);
        Assert.DoesNotContain("L.F(\"data get entity", source);
        Assert.DoesNotContain("L.F(\"gamemode", source);
        Assert.DoesNotContain("L.F(\"kick ", source);
    }
}
