using PocketMC.Infrastructure.Tests.TestSupport.Utilities;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public sealed class PlayitProcessReliabilityTests
{
    [Fact]
    public void AgentProcessReader_IsCancellableSoAStuckAgentCannotHoldReaderThreads()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Infrastructure", "Tunnel", "PlayitAgentProcessManager.cs"));

        // ReadLineAsync with no cancellation token keeps fire-and-forget reader threads
        // parked forever on a silent/stuck agent. The readers must be cancellable.
        Assert.Contains("ReadLineAsync(", source);
        Assert.Contains("CancellationToken", source);
        Assert.DoesNotContain("while ((line = await reader.ReadLineAsync()) != null)", source);
    }

    [Fact]
    public void AgentLogTail_IsReadWithABoundedTailInsteadOfMaterializingTheWholeFile()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Infrastructure", "Tunnel", "PlayitAgentService.cs"));

        // File.ReadLines(...).TakeLast(N) materializes the entire log on every call.
        Assert.DoesNotContain("ReadLines(logPath).TakeLast", source);
        Assert.Contains("LogTailReader", source);
    }
}
