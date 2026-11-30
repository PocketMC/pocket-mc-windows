using PocketMC.Infrastructure.Tests.TestSupport.Utilities;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public sealed class PlayitProcessReliabilityTests
{
    [Fact]
    public void RotateAgentLogIfLarge_TruncatesOversizedLogsKeepingTheTail()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try
        {
            string logPath = Path.Combine(tempDirectory, "playit-agent.log");
            long cap = PlayitAgentProcessManager.MaxAgentLogBytes;

            // Fill the log past the cap with a recognizable tail.
            using (var writer = new StreamWriter(logPath, false, System.Text.Encoding.UTF8))
            {
                for (int i = 0; i < cap / 2 + 16; i++)
                {
                    writer.WriteLine($"line-{i}");
                }
                writer.WriteLine("final-line");
            }
            Assert.True(new FileInfo(logPath).Length > cap);

            PlayitAgentProcessManager.RotateAgentLogIfLarge(logPath);

            long newSize = new FileInfo(logPath).Length;
            Assert.True(newSize <= cap, $"Rotated log still exceeds cap ({newSize} > {cap}).");
            // The most recent content must survive the rotation.
            string tail = PocketMC.Domain.Storage.LogTailReader.ReadTailLines(logPath, 10)[^1];
            Assert.Equal("final-line", tail);
        }
        finally
        {
            if (Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, true);
        }
    }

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
