using PocketMC.Application.Services.Console;
using Xunit;

namespace PocketMC.Application.Tests.Services.Console;

public sealed class CommandAutocompleteServiceTests
{
    [Fact]
    public void GetCommandsForEngine_IsolatesJavaBedrockAndPocketMineCommands()
    {
        var vanilla = CommandAutocompleteService.GetCommandsForEngine("Vanilla").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paper = CommandAutocompleteService.GetCommandsForEngine("Paper").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bedrock = CommandAutocompleteService.GetCommandsForEngine("Bedrock (BDS)").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pocketmine = CommandAutocompleteService.GetCommandsForEngine("Pocketmine (PHP)").Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("whitelist", vanilla);
        Assert.Contains("save-all", vanilla);
        Assert.DoesNotContain("allowlist", vanilla);
        Assert.DoesNotContain("tps", vanilla);

        Assert.Contains("tps", paper);
        Assert.Contains("spark", paper);

        Assert.Contains("allowlist", bedrock);
        Assert.Contains("save", bedrock);
        Assert.Contains("tickingarea", bedrock);
        Assert.DoesNotContain("whitelist", bedrock);
        Assert.DoesNotContain("data", bedrock);
        Assert.DoesNotContain("save-all", bedrock);

        Assert.Contains("status", pocketmine);
        Assert.Contains("gc", pocketmine);
        Assert.DoesNotContain("allowlist", pocketmine);
    }

    [Theory]
    [InlineData("/ga", "/gamemode ")]
    [InlineData("ga", "gamemode ")]
    public void ApplySuggestion_PreservesOptionalLeadingSlashAndAppendsSpace(string input, string expectedText)
    {
        var result = CommandAutocompleteService.GetSuggestions(input, "Vanilla");
        var gamemode = result.Suggestions.First(s => s.DisplayText == "gamemode");

        var (newText, caret) = CommandAutocompleteService.ApplySuggestion(input, result, gamemode);

        Assert.Equal(expectedText, newText);
        Assert.Equal(expectedText.Length, caret);
    }

    [Fact]
    public void GetSuggestions_WhenOnlySlashTyped_ShowsEngineCommands()
    {
        var result = CommandAutocompleteService.GetSuggestions("/", "Bedrock");

        Assert.True(result.ShouldShowPopup);
        Assert.Contains(result.Suggestions, s => s.DisplayText == "allowlist");
        Assert.Contains(result.Suggestions, s => s.DisplayText == "save");
    }

    [Fact]
    public void GetSuggestions_TimeCommand_CompletesSubcommandsThenTimePresets()
    {
        var step1 = CommandAutocompleteService.GetSuggestions("time ", "Vanilla");
        Assert.Equal("time <set|add|query> ...", step1.UsageSyntax);
        Assert.Equal(new[] { "add", "query", "set" }, step1.Suggestions.Select(s => s.DisplayText).OrderBy(x => x).ToArray());

        var step2 = CommandAutocompleteService.GetSuggestions("time set ", "Vanilla");
        Assert.Equal("time set <time>", step2.UsageSyntax);
        Assert.Contains(step2.Suggestions, s => s.DisplayText == "day");
        Assert.Contains(step2.Suggestions, s => s.DisplayText == "midnight");
    }

    [Fact]
    public void GetSuggestions_BedrockSaveCommand_SuggestsHoldQueryResume()
    {
        var result = CommandAutocompleteService.GetSuggestions("save ", "Bedrock");

        Assert.Equal(new[] { "hold", "query", "resume" }, result.Suggestions.Select(s => s.DisplayText).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void GetSuggestions_GameruleBoolean_SuggestsTrueAndFalse()
    {
        var result = CommandAutocompleteService.GetSuggestions("gamerule keepInventory ", "Vanilla");

        Assert.Equal(new[] { "false", "true" }, result.Suggestions.Select(s => s.DisplayText).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void GetSuggestions_PlayerArgument_SuggestsAndQuotesBedrockNamesWithSpaces()
    {
        var result = CommandAutocompleteService.GetSuggestions(
            "kick \"Al",
            "Bedrock (BDS)",
            new[] { "Alex Player", "Steve" });

        var alex = Assert.Single(result.Suggestions);
        Assert.Equal("Alex Player", alex.DisplayText);
        Assert.Equal(CommandSuggestionKind.Player, alex.Kind);

        var (newText, _) = CommandAutocompleteService.ApplySuggestion("kick \"Al", result, alex);
        Assert.Equal("kick \"Alex Player\" ", newText);
    }
}
