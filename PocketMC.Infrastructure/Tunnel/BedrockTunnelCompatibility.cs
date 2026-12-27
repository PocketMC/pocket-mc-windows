using System;
using System.IO;
using System.Globalization;
using System.Diagnostics;
using PocketMC.Domain.Security;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Networking;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Tunnel;

/// <summary>Reads the configured BDS transport without changing server settings.</summary>
public static class BedrockTunnelCompatibility
{
    public const string SetupGuide = "https://playit.gg/support/minecraft-bedrock-nethernet/";
    public const string NetherNetTunnelType = "nethernet-with-signaling";

    public static string? GetTunnelWarning(PortCheckRequest request) =>
        !IsBds(request) ? null : request.UseBedrockNetherNet
            ? GetNetherNetWarning(request.InstancePath, request.Port)
            : GetLegacyTunnelWarning(request.InstancePath);

    public static string? GetNetherNetWarning(string? directory, int port)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(directory) || port is < 1 or > 65535)
                return "Bedrock NetherNet configuration is unavailable.";
            var file = Path.Combine(directory, "server.properties");
            PathSafety.RequireNoLinks(file);
            var properties = ServerPropertiesParser.Read(file);
            if (!properties.TryGetValue("online-mode", out var onlineMode) ||
                !string.Equals(onlineMode.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                return "Bedrock Online Play (Beta) requires online-mode=true. Authentication was not changed.";
            if (properties.TryGetValue("transport", out var transport) &&
                string.Equals(transport.Trim(), "nethernet", StringComparison.OrdinalIgnoreCase) &&
                properties.TryGetValue("server-port", out var tcp) && int.TryParse(tcp, out int tcpPort) &&
                properties.TryGetValue("server-udp-ports", out var udp) && int.TryParse(udp, out int udpPort) &&
                tcpPort == port && udpPort == port)
                return null;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "Bedrock Online Play (Beta) requires NetherNet with matching TCP and UDP ports. Stop the server and enable it again in Settings.";
    }

    /// <summary>Called only after confirmation for a stopped server. Never edits worlds or authentication.</summary>
    public static string PrepareNetherNetConfiguration(string directory, int port) =>
        PrepareNetherNetConfiguration(directory, port, ReadInstalledBdsVersion(directory));

    // The official server guide supports NetherNet on BDS 26.60+, whose Windows
    // file version uses the 1.26.60.x form. 26.70+ defaults UDP to server-port.
    // https://help.minecraft.net/hc/en-us/articles/49914677714957
    // https://www.minecraft.net/en-us/article/minecraft--bedrock-edition-26-70-changelog
    internal static bool SupportsNetherNetVersion(Version? version) =>
        version is not null && version.Major == 1 && version >= new Version(1, 26, 60);

    private static Version? ReadInstalledBdsVersion(string directory)
    {
        try
        {
            string executable = Path.Combine(directory, "bedrock_server.exe");
            PathSafety.RequireNoLinks(executable);
            if (!File.Exists(executable)) return null;
            var info = FileVersionInfo.GetVersionInfo(executable);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static string PrepareNetherNetConfiguration(string directory, int port, Version? installedVersion)
    {
        if (port is < 1024 or > 65535) throw new InvalidOperationException("Use a valid non-privileged Bedrock server port.");
        string file = Path.Combine(directory, "server.properties");
        PathSafety.RequireNoLinks(directory);
        PathSafety.RequireNoLinks(file);
        if (!File.Exists(file)) throw new InvalidOperationException("Start the server locally once to generate server.properties, then stop it.");
        var properties = ServerPropertiesParser.Read(file);
        if (!properties.TryGetValue("online-mode", out var onlineMode) ||
            !string.Equals(onlineMode.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Online play requires online-mode=true. PocketMC will not change authentication automatically.");
        properties.TryGetValue("transport", out var transport);
        bool netherNet = string.Equals(transport?.Trim(), "nethernet", StringComparison.OrdinalIgnoreCase);
        if (!properties.ContainsKey("server-udp-ports") && !netherNet && !SupportsNetherNetVersion(installedVersion))
            throw new InvalidOperationException(installedVersion is null
                ? "PocketMC could not verify NetherNet support from the installed Bedrock executable or configuration. Verify that BDS 26.60 or newer is installed."
                : "This Bedrock executable does not confirm NetherNet support. Update to BDS 26.60 or newer first.");
        if (!string.IsNullOrWhiteSpace(transport) && !netherNet && !string.Equals(transport.Trim(), "raknet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This server has an unrecognized transport. No settings were changed.");
        if (!properties.TryGetValue("server-port", out var savedPort) || !int.TryParse(savedPort, out int currentPort) || currentPort != port)
            throw new InvalidOperationException("Save the server port before enabling Bedrock online play.");
        string backup = file + ".before-nethernet-" + Guid.NewGuid().ToString("N") + ".bak";
        File.Copy(file, backup, overwrite: false);
        properties["server-port"] = port.ToString(CultureInfo.InvariantCulture);
        properties["server-udp-ports"] = port.ToString(CultureInfo.InvariantCulture);
        properties["transport"] = "nethernet";
        ServerPropertiesParser.Write(file, properties);
        return backup;
    }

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
            "Stop the server and choose Enable Bedrock Online Play (Beta) in Server Settings, or follow Playit's setup guide. " +
            "RakNet is deprecated; only select it if your installed BDS version supports it. PocketMC has not changed your server or tunnels.";
    }
}
