using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel;

namespace PocketMC.Desktop.Tests.Features.Tunnel;

public sealed class PlayitStartWarningTests
{
    [Fact]
    public async Task AVoxelPortServer_IsNeverWarnedAboutPlayit_AndPlayitIsNotAsked()
    {
        int asked = 0;

        bool needed = await PlayitStartWarning.IsNeededAsync(TunnelProviders.VoxelPort, () =>
        {
            asked++;
            return Task.FromResult(default(AgentConnectionState));
        });

        Assert.False(needed);
        Assert.Equal(0, asked);
    }

    [Theory]
    [InlineData(AgentConnectionState.Connected, false)]
    [InlineData(AgentConnectionState.Connecting, false)]
    public async Task APlayitServer_IsNotWarnedWhileTheAgentIsThere(AgentConnectionState state, bool expected) =>
        Assert.Equal(expected, await PlayitStartWarning.IsNeededAsync(TunnelProviders.Playit, () => Task.FromResult(state)));

    [Fact]
    public async Task APlayitServer_IsWarnedOtherwise()
    {
        foreach (AgentConnectionState state in Enum.GetValues<AgentConnectionState>())
        {
            if (state is not (AgentConnectionState.Connected or AgentConnectionState.Connecting))
            {
                Assert.True(await PlayitStartWarning.IsNeededAsync(TunnelProviders.Playit, () => Task.FromResult(state)), state.ToString());
            }
        }
    }

    [Fact]
    public void EveryPlaceThatShowsTheWarning_AsksThisRuleFirst()
    {
        string desktop = Path.GetDirectoryName(TestSupport.Utilities.TestSourceFileResolver.Resolve("PocketMC.Desktop/PocketMC.Desktop.csproj"))!;
        foreach (string file in Directory.GetFiles(Path.Combine(desktop, "Features"), "*.cs", SearchOption.AllDirectories))
        {
            string source = File.ReadAllText(file);
            int shown = System.Text.RegularExpressions.Regex.Matches(source, @"new [\w.]*PreStartAgentWarningWindow\(").Count;
            int asked = System.Text.RegularExpressions.Regex.Matches(source, @"PlayitStartWarning\.IsNeededAsync\(").Count;
            Assert.True(asked >= shown, $"{Path.GetFileName(file)} shows the Playit warning {shown} times but checks {asked} times");
        }
    }
}
