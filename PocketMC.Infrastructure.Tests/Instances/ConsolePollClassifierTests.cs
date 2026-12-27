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
    public void BedrockPollTrailingBlankIsHiddenButManualAndUnrelatedBlanksRemain()
    {
        var filter = new ConsolePollClassifier(new PlayerListParser());
        const string bds = "Bedrock (BDS)";
        filter.RecordCommand("list", true);
        Assert.True(filter.Classify("There are 0/20 players online:", bds));
        Assert.True(filter.Classify("", bds));
        Assert.False(filter.Classify("", bds));
        filter.RecordCommand("list", false);
        Assert.False(filter.Classify("There are 0/20 players online:", bds));
        Assert.False(filter.Classify("", bds));
        filter.RecordCommand("list", true);
        Assert.True(filter.Classify("There are 1/20 players online:", bds));
        Assert.True(filter.Classify("Alice", bds));
        Assert.True(filter.Classify("", bds));
        filter.RecordCommand("list", true);
        Assert.True(filter.Classify("There are 0/20 players online:", bds));
        Assert.False(filter.Classify("Server started", bds));
        Assert.False(filter.Classify("", bds));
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
    [Fact]
    public void ConfiguredHistoryAboveDiagnosticBufferReplaysWithoutDuplicatesOrLoss()
    {
        var state = new PocketMC.Application.Services.Shell.ApplicationState();
        state.Settings.ConsoleBufferSize = 6000;
        var manager = new ServerProcessManager(null!, null!, null!, null!, new PlayerListParser(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ServerProcessManager>.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, state);
        Guid id = Guid.NewGuid();
        try
        {
            manager.SetRunningForTest(id);
            var process = manager.GetProcess(id)!;
            for (int i = 0; i < 6001; i++) process.EmitConsoleOutput($"line {i:D4}");
            var visible = new List<ServerProcess.ConsoleOutputLine>();
            Assert.Equal(6000, process.SubscribeConsoleOutput(visible.Add, 6000));
            Assert.Equal("line 0001", visible[0].Text);
            process.EmitConsoleOutput("live line");
            Assert.Equal(6001, visible.Count);
            Assert.Equal("live line", visible[^1].Text);
            Assert.Equal(visible.Count, visible.Select(line => line.Text).Distinct().Count());
            Assert.Equal(5000, process.OutputBuffer.Count());
            process.UnsubscribeConsoleOutput(visible.Add);
            process.EmitConsoleOutput("detached");
            Assert.Equal(6001, visible.Count);
        }
        finally { manager.ReleaseInstance(id); }
    }
    [Theory]
    [InlineData(0, 5000)]
    [InlineData(-1, 5000)]
    [InlineData(6000, 6000)]
    [InlineData(int.MaxValue, 100000)]
    public void ConsoleHistoryCapacityIsBounded(int requested, int expected)
        => Assert.Equal(expected, ServerProcess.NormalizeConsoleHistoryCapacity(requested));
}
