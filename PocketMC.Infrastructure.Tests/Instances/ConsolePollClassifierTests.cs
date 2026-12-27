using PocketMC.Application.Services.Players;
using PocketMC.Infrastructure.Instances;

namespace PocketMC.Infrastructure.Tests.Instances;

public class ConsolePollClassifierTests
{
    [Fact]
    public void PollResponseAndOnlyItsContinuationsAreMarked()
    {
        var filter = new ConsolePollClassifier(new PlayerListParser());
        filter.RecordCommand("list", true);
        Assert.False(filter.Classify("[12:00:00] [Server thread/INFO]: A player joined the game", "Vanilla"));
        Assert.True(filter.Classify("There are 1 players online:", "Vanilla"));
        Assert.True(filter.Classify("- Alice", "Vanilla"));
        Assert.False(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverlappingManualAndAutoRequestsFailOpen(bool pollFirst)
    {
        var filter = new ConsolePollClassifier(new PlayerListParser());
        filter.RecordCommand("list", pollFirst);
        filter.RecordCommand("/list", !pollFirst);
        Assert.False(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
        Assert.False(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
        filter.RecordCommand("list", true);
        Assert.True(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
    }

    [Fact]
    public void UnrelatedLinesAndManualResponsesAreNeverMarked()
    {
        var filter = new ConsolePollClassifier(new PlayerListParser());
        filter.RecordCommand("list", false);
        Assert.False(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
        filter.RecordCommand("list", true);
        Assert.False(filter.Classify("The plugin is checking players online", "Vanilla"));
        Assert.True(filter.Classify("There are 1 players online:", "Vanilla"));
        Assert.False(filter.Classify("The server is saving the world", "Vanilla"));
        Assert.False(filter.Classify("- Alice", "Vanilla"));
    }
    [Fact]
    public void ChatAndBedrockDiagnosticsAreNotRecognizedAsPollOutput()
    {
        var filter = new ConsolePollClassifier(new PlayerListParser());
        filter.RecordCommand("list", true);
        Assert.False(filter.Classify("[12:00:00] [Server thread/INFO]: <Alice> There are 0 of a max of 20 players online:", "Vanilla"));
        Assert.True(filter.Classify("There are 1/20 players online:", "Bedrock (BDS)"));
        Assert.False(filter.Classify("Server is saving the world", "Bedrock (BDS)"));
    }

    [Theory]
    [InlineData("minecraft:list")]
    [InlineData("list uuids")]
    public void ManualListVariantsAlsoPreventPollSuppression(string manualCommand)
    {
        var filter = new ConsolePollClassifier(new PlayerListParser());
        filter.RecordCommand(manualCommand, false);
        filter.RecordCommand("list", true);
        Assert.False(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
        Assert.False(filter.Classify("There are 0 of a max of 20 players online:", "Vanilla"));
    }
    [Fact]
    public void ProcessPipelinePreservesRawOutputAndPlayerParsingWhenPollIsClassified()
    {
        using var process = new ServerProcess(Guid.NewGuid(), null!, null!, new PlayerListParser(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ServerProcess>.Instance);
        var classifier = (ConsolePollClassifier)typeof(ServerProcess)
            .GetField("_consolePollClassifier", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(process)!;
        var append = typeof(ServerProcess).GetMethod("AppendOutput", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var raw = new List<string>();
        process.OnOutputLine += raw.Add;
        classifier.RecordCommand("list", true);
        const string response = "There are 1 of a max of 20 players online: Alice";
        // Synthetic app output cannot steal the outstanding stdout response's provenance.
        process.EmitConsoleOutput(response);
        append.Invoke(process, new object[] { response, false, true });
        classifier.RecordCommand("list", false);
        append.Invoke(process, new object[] { response, false, true });
        var replay = new List<ServerProcess.ConsoleOutputLine>();
        Assert.Equal(3, process.SubscribeConsoleOutput(replay.Add, 10));
        process.UnsubscribeConsoleOutput(replay.Add);
        Assert.Equal(new[] { false, true, false }, replay.Select(line => line.IsPeriodicPoll));
        Assert.Equal(new[] { response, response, response }, raw);
        Assert.Equal(new[] { response, response, response }, process.OutputBuffer);
        Assert.Equal(new[] { "Alice" }, process.OnlinePlayerNames);
        Assert.Equal(1, process.PlayerCount);
    }
}
