using System;
using System.Threading.Tasks;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel;

namespace PocketMC.Desktop.Features.Tunnel;

/// <summary>Whether starting a server should first warn that the Playit agent is not connected.</summary>
public static class PlayitStartWarning
{
    /// <summary>A server that uses another provider is never warned, and Playit is not asked about it.</summary>
    public static async Task<bool> IsNeededAsync(string tunnelProvider, Func<Task<AgentConnectionState>> agentState)
    {
        if (tunnelProvider == TunnelProviders.VoxelPort)
        {
            return false;
        }

        AgentConnectionState state = await agentState();
        return state is not (AgentConnectionState.Connected or AgentConnectionState.Connecting);
    }
}
