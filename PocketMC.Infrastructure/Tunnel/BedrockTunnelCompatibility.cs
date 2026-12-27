using System;
using System.IO;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Networking;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Tunnel;

/// <summary>Reads the configured BDS transport without changing server settings.</summary>
public static class BedrockTunnelCompatibility
{
    public const string SetupGuide = "https://playit.gg/support/minecraft-bedrock-nethernet/";

    public static bool IsBds(PortCheckRequest request) =>
        request.Engine == PortEngine.BedrockDedicated ||
        (request.Engine == PortEngine.Unknown && request.BindingRole == PortBindingRole.BedrockServer);

    /// <summary>
    /// The legacy Minecraft Bedrock tunnel assumes RakNet. Do not infer RakNet from
    /// the UDP port alone: modern BDS defaults to NetherNet, and missing properties
    /// are not proof of which transport a given installed server supports.
    /// </summary>
    public static string? GetLegacyTunnelWarning(PortCheckRequest request) =>
        IsBds(request) ? GetLegacyTunnelWarning(request.InstancePath) : null;

    public static string? GetLegacyTunnelWarning(string? serverDirectory)
    {
        string? transport = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(serverDirectory))
                ServerPropertiesParser.Read(Path.Combine(serverDirectory, "server.properties"))
                    .TryGetValue("transport", out transport);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        transport = transport?.Trim();
        if (string.Equals(transport, "raknet", StringComparison.OrdinalIgnoreCase))
            return null;

        string reason = string.Equals(transport, "nethernet", StringComparison.OrdinalIgnoreCase)
            ? "This Bedrock Dedicated Server is configured for NetherNet."
            : "PocketMC could not confirm that this Bedrock Dedicated Server uses RakNet. New BDS versions default to NetherNet.";

        return reason + " The legacy Minecraft Bedrock Playit tunnel is not verified for this transport. " +
            "Use the Minecraft Bedrock (NetherNet) tunnel with WaterdogPE following Playit's guide: " +
            SetupGuide + "\nRakNet is deprecated; only select it if your installed BDS version supports it. PocketMC has not changed your server or tunnels.";
    }
}
