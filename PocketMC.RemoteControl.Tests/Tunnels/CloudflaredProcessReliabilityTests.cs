using System.Text.RegularExpressions;
using PocketMC.RemoteControl.Tests.TestSupport.Utilities;

namespace PocketMC.RemoteControl.Tests.Tunnels;

public sealed class CloudflaredProcessReliabilityTests
{
    [Fact]
    public void Dispose_StopsTheProcessWithABoundedTimeout_NotAnUnboundedWait()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.RemoteControl", "Tunnels", "CloudflaredQuickTunnelProvider.cs"));

        // Dispose is the last method; isolate it. A stuck cloudflared must not be able to
        // hang app shutdown — the wait must be bounded and the Job Object reaps the process.
        int start = source.IndexOf("public void Dispose()", StringComparison.Ordinal);
        Assert.True(start >= 0, "Dispose() not found");
        string disposeBody = source[start..];

        // A bounded cancellation must be used for the stop; the unbounded token must be gone.
        Assert.Contains("CancellationTokenSource", disposeBody);
        Assert.DoesNotContain("StopAsync(CancellationToken.None)", disposeBody);
        Assert.DoesNotContain("CancellationToken.None).GetAwaiter", disposeBody);
    }
}
