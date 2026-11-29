using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Tunnel.VoxelPort;

/// <summary>
/// Geyser only works through the relay if Java starts with settings that tell it where to listen and which public
/// address to give Bedrock players. The VoxelPort program knows both, so it is asked just before the server starts.
/// </summary>
public sealed class VoxelPortLaunchArguments
{
    private const string Advertise = "-DgeyserAdvertiseAddresses=";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly Func<IReadOnlyList<string>, ProcessStartInfo> _startInfo;
    private readonly Func<string, bool> _hasGeyser;
    private readonly Func<string, CancellationToken, Task> _ensureInstalled;
    private readonly ILogger<VoxelPortLaunchArguments>? _logger;
    private readonly ConcurrentDictionary<Guid, string> _advertised = new();

    public VoxelPortLaunchArguments(
        Func<IReadOnlyList<string>, ProcessStartInfo> startInfo,
        Func<string, bool> hasGeyser,
        Func<string, CancellationToken, Task> ensureInstalled,
        ILogger<VoxelPortLaunchArguments>? logger = null)
    {
        _startInfo = startInfo;
        _hasGeyser = hasGeyser;
        _ensureInstalled = ensureInstalled;
        _logger = logger;
    }

    /// <summary>The public Bedrock address the server was last started with, or null if none was known.</summary>
    public string? AdvertisedFor(Guid instanceId) => _advertised.TryGetValue(instanceId, out string? address) ? address : null;

    /// <summary>Adds Geyser's settings for a VoxelPort server that has Geyser. Never stops the server from starting.</summary>
    public async Task ApplyAsync(ProcessStartInfo java, InstanceMetadata meta, string serverDirectory, string appRootPath, CancellationToken token = default)
    {
        _advertised.TryRemove(meta.Id, out _);
        if (meta.TunnelProvider != TunnelProviders.VoxelPort || !_hasGeyser(serverDirectory))
        {
            return;
        }

        try
        {
            await _ensureInstalled(appRootPath, token).ConfigureAwait(false);
            IReadOnlyList<string> args = await AskAsync(meta, appRootPath, token).ConfigureAwait(false);
            for (int i = 0; i < args.Count; i++)
            {
                java.ArgumentList.Insert(i, args[i]);
            }

            if (args.FirstOrDefault(a => a.StartsWith(Advertise, StringComparison.Ordinal)) is string advertise)
            {
                _advertised[meta.Id] = advertise[Advertise.Length..];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Could not set Geyser up for VoxelPort. Bedrock players will not be able to join this time.");
        }
    }

    private async Task<IReadOnlyList<string>> AskAsync(InstanceMetadata meta, string appRootPath, CancellationToken token)
    {
        var arguments = new List<string>
        {
            "--data", VoxelPortRuntime.DataIn(appRootPath),
            "launch-args", "--server", meta.Id.ToString("N"),
            "--port", (meta.ServerPort ?? 25565).ToString(CultureInfo.InvariantCulture),
            "--bedrock-port", (meta.GeyserBedrockPort ?? 19132).ToString(CultureInfo.InvariantCulture),
        };
        if (meta.VoxelPortPrimary)
        {
            arguments.Add("--primary");
        }

        IReadOnlyList<string> result = Array.Empty<string>();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var run = new VoxelPortShare(
            _startInfo(arguments),
            e =>
            {
                if (e.Event == "launch_args" && e.Args != null)
                {
                    result = e.Args;
                }
            },
            () => ended.TrySetResult());
        run.Start();
        await ended.Task.WaitAsync(Timeout, token).ConfigureAwait(false);
        return result;
    }
}
