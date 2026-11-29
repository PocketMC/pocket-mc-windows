using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMC.Infrastructure.Tunnel.VoxelPort;

/// <param name="Milliseconds">How long the status answer took from this computer; null when the relay is not up.</param>
public sealed record VoxelPortRelayStatus(string Name, bool Online, long? Milliseconds);

/// <summary>Whether each VoxelPort relay is up, as its public status address says.</summary>
public sealed class VoxelPortStatusService
{
    private static readonly (string Name, string Url)[] Relays =
    {
        ("VoxelPort India", "https://relay.voxelport.in/api/status"),
        ("VoxelPort Europe", "https://eu.voxelport.in/api/status"),
        ("VoxelPort Los Angeles", "https://la.voxelport.in/api/status"),
    };

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    private readonly Func<string, CancellationToken, Task<string>> _get;

    public VoxelPortStatusService(Func<string, CancellationToken, Task<string>> get) => _get = get;

    public async Task<IReadOnlyList<VoxelPortRelayStatus>> GetRelaysAsync(CancellationToken token = default) =>
        await Task.WhenAll(Relays.Select(r => AskAsync(r.Name, r.Url, token))).ConfigureAwait(false);

    private async Task<VoxelPortRelayStatus> AskAsync(string name, string url, CancellationToken token)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(Timeout);
            var clock = Stopwatch.StartNew();
            string body = await _get(url, limit.Token).ConfigureAwait(false);
            clock.Stop();
            using JsonDocument document = JsonDocument.Parse(body);
            bool online = document.RootElement.ValueKind == JsonValueKind.Object &&
                          document.RootElement.TryGetProperty("online", out JsonElement value) && value.ValueKind == JsonValueKind.True;
            return new VoxelPortRelayStatus(name, online, online ? clock.ElapsedMilliseconds : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException && !token.IsCancellationRequested)
        {
            return new VoxelPortRelayStatus(name, false, null);
        }
    }
}
