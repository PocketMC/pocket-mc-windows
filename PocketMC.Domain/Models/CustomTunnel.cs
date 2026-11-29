using System;
using System.Collections.Generic;

namespace PocketMC.Domain.Models;

/// <summary>A VoxelPort tunnel the user made for a local port, not tied to a server.</summary>
public sealed class CustomTunnel
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = CustomTunnelTypes.MinecraftJava;
    public int LocalPort { get; set; } = 25565;
    public string Region { get; set; } = VoxelPortRegions.Auto;
    public bool Enabled { get; set; } = true;

    /// <summary>Uses the account's identity, so a custom address can be claimed. One tunnel or server at a time.</summary>
    public bool UsePerks { get; set; }
}

public static class CustomTunnelTypes
{
    public const string MinecraftJava = "minecraft-java";
    public const string MinecraftBedrock = "minecraft-bedrock";
    public const string Tcp = "tcp";
    public const string Udp = "udp";
    public const string Both = "both";

    /// <summary>The saved value and the name shown.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Options { get; } = new[]
    {
        new KeyValuePair<string, string>(MinecraftJava, "Minecraft Java"),
        new KeyValuePair<string, string>(MinecraftBedrock, "Minecraft Bedrock"),
        new KeyValuePair<string, string>(Tcp, "Custom TCP (Supporter)"),
        new KeyValuePair<string, string>(Udp, "Custom UDP (Supporter)"),
        new KeyValuePair<string, string>(Both, "Custom TCP and UDP (Supporter)"),
    };

    /// <summary>Any game, rather than Minecraft.</summary>
    public static bool IsCustom(string type) => type is Tcp or Udp or Both;
}
