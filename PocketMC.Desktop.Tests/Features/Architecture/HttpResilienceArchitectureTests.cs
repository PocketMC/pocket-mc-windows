using PocketMC.Desktop.Tests.TestSupport.Utilities;

namespace PocketMC.Desktop.Tests.Features.Architecture;

/// <summary>
/// Guard for the project's http-resilience rule: manual URL/mirror fallback loops
/// (DownloadMirrorHandler) must NOT share a circuit-breaker policy, or a BrokenCircuitException
/// from the first proxy short-circuits the fallback to the next proxy.
/// </summary>
public sealed class HttpResilienceArchitectureTests
{
    private static string Read(string project, params string[] segments)
        => File.ReadAllText(TestSourceFileResolver.Resolve(
            new[] { project }.Concat(segments).ToArray()));

    [Fact]
    public void MirrorAwareDownloadClients_UseRetryOnlyNotTheCircuitBreaker()
    {
        string composition = Read("PocketMC.Desktop", "Composition", "InstanceServiceCollectionExtensions.cs");

        // Every client that carries the manual mirror-fallback handler must be built with the
        // retry-only policy, never the circuit-breaker (AddStandardResilience).
        foreach (string line in composition.Split('\n'))
        {
            if (line.Contains("DownloadMirrorHandler()", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("AddStandardResilience", line);
            }
        }

        Assert.Contains("AddTransientResilience", composition);
    }

    [Fact]
    public void CircuitBreakerPolicy_IsStillDefinedForNonMirrorClients()
    {
        // The breaker isn't removed globally — OneDrive (no mirror handler) keeps it. So the
        // policy must still be wired in the helper, just not attached to the mirror loops.
        string helper = Read("PocketMC.Infrastructure", "Http", "HttpClientBuilderExtensions.cs");
        Assert.Contains("GetCircuitBreakerPolicy", helper);
        Assert.Contains("AddStandardResilience", helper);
        Assert.Contains("AddTransientResilience", helper);
    }
}
