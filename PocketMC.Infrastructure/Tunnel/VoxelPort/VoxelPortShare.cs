using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using PocketMC.Application.Services.Networking;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Tunnel.VoxelPort;

/// <summary>One line reported by <c>voxelport-tui tunnel</c>.</summary>
public sealed record VoxelPortEvent(
    string Event,
    string? State = null,
    string? Url = null,
    string? Address = null,
    string? BedrockHost = null,
    int? BedrockPort = null,
    string? Message = null,
    bool SignedIn = false,
    bool Allowed = false,
    string? Name = null,
    string? Rank = null,
    string? VoiceAddress = null,
    IReadOnlyList<string>? Args = null,
    string? Id = null,
    int? Protocol = null,
    string? Version = null)
{
    /// <summary>Returns null for anything that is not an event line.</summary>
    public static VoxelPortEvent? Parse(string line)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "event") is not string name)
            {
                return null;
            }

            string? bedrockHost = null;
            int? bedrockPort = null;
            if (root.TryGetProperty("bedrock", out JsonElement bedrock) && bedrock.ValueKind == JsonValueKind.Object)
            {
                bedrockHost = Text(bedrock, "host");
                if (bedrock.TryGetProperty("port", out JsonElement port) && port.ValueKind == JsonValueKind.Number && port.TryGetInt32(out int number))
                {
                    bedrockPort = number;
                }
            }

            return new VoxelPortEvent(name, Text(root, "state"), Text(root, "url"), Text(root, "address"), bedrockHost, bedrockPort, Text(root, "message"),
                Flag(root, "signed_in"), Flag(root, "allowed"), Text(root, "name"),
                Text(root, "rank"), VoiceOf(root), ArgsOf(root), Text(root, "id"),
                root.TryGetProperty("protocol", out JsonElement protocol) && protocol.TryGetInt32(out int spoken) ? spoken : null,
                Text(root, "version"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? VoiceOf(JsonElement root) =>
        root.TryGetProperty("voice", out JsonElement voice) && voice.ValueKind == JsonValueKind.Object &&
        Text(voice, "host") is string host && voice.TryGetProperty("port", out JsonElement port) && port.TryGetInt32(out int number)
            ? $"{host}:{number}"
            : null;

    private static IReadOnlyList<string>? ArgsOf(JsonElement root) =>
        root.TryGetProperty("args", out JsonElement args) && args.ValueKind == JsonValueKind.Array
            ? args.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!).ToArray()
            : null;

    private static bool Flag(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Turns the ports an instance listens on into the command line that shares them.</summary>
public static class VoxelPortArguments
{
    /// <summary>Returns null when there is nothing VoxelPort can share. Simple Voice Chat is not shared yet.</summary>
    public static IReadOnlyList<string>? Build(string dataDirectory, Guid instanceId, IReadOnlyList<PortCheckRequest> requests, string region = VoxelPortRegions.Auto, bool primary = false)
    {
        var shared = requests
            .Where(r => r.IpMode != PortIpMode.IPv6 && r.BindingRole != PortBindingRole.SimpleVoiceChat && r.Engine != PortEngine.SimpleVoiceChat)
            .ToList();
        static bool IsGeyser(PortCheckRequest r) => r.BindingRole == PortBindingRole.GeyserBedrock || r.Engine == PortEngine.Geyser;
        static bool IsBedrockServer(PortCheckRequest r) =>
            r.BindingRole is PortBindingRole.BedrockServer or PortBindingRole.PocketMineServer ||
            r.Engine is PortEngine.BedrockDedicated or PortEngine.PocketMine;

        PortCheckRequest? geyser = shared.FirstOrDefault(IsGeyser);
        PortCheckRequest? bedrockServer = shared.FirstOrDefault(r => !IsGeyser(r) && IsBedrockServer(r));
        PortCheckRequest? java = shared.FirstOrDefault(r => !IsGeyser(r) && !IsBedrockServer(r) && r.Protocol != PortProtocol.Udp);
        PortCheckRequest? main = bedrockServer ?? java;
        if (main == null)
        {
            return null;
        }

        var arguments = new List<string>
        {
            "--data", dataDirectory,
            "tunnel", "--server", instanceId.ToString("N"),
            "--port", main.Port.ToString(CultureInfo.InvariantCulture),
        };
        if (bedrockServer != null)
        {
            arguments.Add("--bedrock-server");
        }
        else if (geyser != null)
        {
            arguments.Add("--bedrock-port");
            arguments.Add(geyser.Port.ToString(CultureInfo.InvariantCulture));
        }

        if (VoxelPortRegions.IsFixed(region))
        {
            arguments.Add("--region");
            arguments.Add(region);
        }

        if (primary)
        {
            arguments.Add("--primary");
            // The relay only gives voice chat to Supporter Plus, and that goes with the account's identity.
            PortCheckRequest? voice = requests.FirstOrDefault(r => r.IpMode != PortIpMode.IPv6 &&
                (r.BindingRole == PortBindingRole.SimpleVoiceChat || r.Engine == PortEngine.SimpleVoiceChat));
            if (voice != null)
            {
                arguments.Add("--voice-port");
                arguments.Add(voice.Port.ToString(CultureInfo.InvariantCulture));
            }
        }

        return arguments;
    }
}

/// <summary>
/// One running <c>voxelport-tui tunnel</c> process. It stops when told to on standard input, or when that closes,
/// so it does not outlive PocketMC.
/// </summary>
public sealed class VoxelPortShare : IDisposable
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly Process _process;
    private readonly Action<VoxelPortEvent> _onEvent;
    private readonly Action _onExit;
    private volatile bool _running;

    public VoxelPortShare(ProcessStartInfo startInfo, Action<VoxelPortEvent> onEvent, Action onExit)
    {
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        _process = new Process { StartInfo = startInfo };
        _onEvent = onEvent;
        _onExit = onExit;
    }

    public bool IsRunning => _running;

    /// <summary>For adding the process to a job object, after <see cref="Start"/>.</summary>
    public IntPtr Handle => _process.Handle;

    public void Start()
    {
        _process.Start();
        _running = true;
        _ = ReadAsync();
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                if (VoxelPortEvent.Parse(line) is VoxelPortEvent parsed)
                {
                    _onEvent(parsed);
                }
            }

            await _process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            // The process was disposed or its pipe broke: either way it is over.
        }
        finally
        {
            _running = false;
            _onExit();
        }
    }

    /// <summary>Sends a command such as <c>claim name</c>. False when the program is not running.</summary>
    public async Task<bool> SendAsync(string line)
    {
        if (!_running)
        {
            return false;
        }

        try
        {
            await _process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return false;
        }
    }

    public async Task StopAsync()
    {
        if (!_running)
        {
            return;
        }

        try
        {
            await _process.StandardInput.WriteLineAsync("stop").ConfigureAwait(false);
            _process.StandardInput.Close();
            using var timeout = new System.Threading.CancellationTokenSource(StopTimeout);
            await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            Kill();
        }

        _running = false;
    }

    private void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(2000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
    }

    public void Dispose()
    {
        if (_running)
        {
            Kill();
            _running = false;
        }

        _process.Dispose();
    }
}
