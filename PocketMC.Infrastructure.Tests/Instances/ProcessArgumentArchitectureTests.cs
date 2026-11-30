using PocketMC.Infrastructure.Tests.TestSupport.Utilities;

namespace PocketMC.Infrastructure.Tests.Instances;

public sealed class ProcessArgumentArchitectureTests
{
    private static string Read(string project, params string[] segments)
        => File.ReadAllText(TestSourceFileResolver.Resolve(
            new[] { project }.Concat(segments).ToArray()));

    [Fact]
    public void PlayitAndForgeProcessLaunches_UseArgumentListNotAQuotedArgumentsString()
    {
        // L2: building a single Arguments string by hand (with embedded quotes) breaks on
        // paths containing spaces/quotes. Both the playit agent and the Forge installer
        // must pass arguments as separate ArgumentList entries.
        string playitSource = Read("PocketMC.Infrastructure", "Tunnel", "PlayitAgentProcessManager.cs");
        string forgeSource = Read("PocketMC.Infrastructure", "Instances", "ForgeInstaller.cs");

        Assert.Contains("ArgumentList", playitSource, StringComparison.Ordinal);
        Assert.Contains("ArgumentList", forgeSource, StringComparison.Ordinal);

        Assert.DoesNotContain("Arguments = arguments", playitSource, StringComparison.Ordinal);
        Assert.DoesNotContain("Arguments = $\"-Djava.awt", forgeSource, StringComparison.Ordinal);
    }
}
