using PocketMC.Desktop.Tests.TestSupport.Utilities;
namespace PocketMC.Desktop.Tests.Features.Console.Architecture;

public sealed class ServerConsolePageArchitectureTests
{
    [Fact]
    public void Constructor_AllowsNullableProcessAndUsesInstancePath()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Console",
            "ServerConsolePage.xaml.cs"));
        string normalizedSource = source.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("ServerProcess? serverProcess", source);
        Assert.Contains("string instancePath", source);
        Assert.Contains("InstanceMetadata metadata,\n            string instancePath", normalizedSource);
        Assert.Contains("if (_serverProcess != null)", source);
        Assert.Contains("_serverProcess.SubscribeConsoleOutput", source);
        Assert.Contains("IsReadOnlySessionLog", source);
    }

    [Fact]
    public void OptimizeResources_OnlyDispatchesJavaGcCommandsForJavaEngines()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Console",
            "ServerConsolePage.xaml.cs"));

        Assert.Contains("if (_metadata.Compatibility.IsJavaEngine)", source);
    }

    [Fact]
    public void ConsoleInput_WiresCommandSuggestionPopupAndCompletionHandlers()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Console",
            "ServerConsolePage.xaml"));
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Console",
            "ServerConsolePage.xaml.cs"));

        Assert.Contains("x:Name=\"CommandSuggestionsPopup\"", xaml);
        Assert.Contains("x:Name=\"SuggestionsList\"", xaml);
        Assert.Contains("Margin=\"6,5,6,5\"", xaml);
        Assert.Contains("Background=\"{DynamicResource ApplicationBackgroundBrush}\"", xaml);
        Assert.Contains("ComputedVerticalScrollBarVisibility", xaml);
        Assert.DoesNotContain("Tab to complete", xaml);
        Assert.Contains("TextChanged=\"TxtCommand_TextChanged\"", xaml);
        Assert.Contains("PreviewKeyDown=\"TxtCommand_PreviewKeyDown\"", xaml);
        Assert.Contains("CommandAutocompleteService.GetSuggestions", source);
        Assert.Contains("CommandAutocompleteService.ApplySuggestion", source);
    }
}
