using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PocketMC.Domain.Models;
using PocketMC.Domain.Storage;

namespace PocketMC.Infrastructure.Tunnel.VoxelPort;

public sealed record DnsRecord(string Type, string Name, string Value, string Note);

/// <summary>What a custom tunnel may be, and what it turns into.</summary>
public static class CustomTunnelRules
{
    public const int Limit = 4;

    private static readonly HashSet<int> Refused = new()
    {
        21, 22, 23, 25, 110, 135, 137, 138, 139, 143, 445, 1433, 1521, 3306, 3389, 5432, 5900, 5901, 5985, 5986, 6379, 9200, 11211, 27017,
    };

    private static readonly TimeSpan RegexLimit = TimeSpan.FromSeconds(1);

    public static bool IsSupporter(string? rank) => rank is "supporter" or "supporter_plus";

    /// <summary>Why this tunnel cannot be used, or null. The app is the only thing that can enforce this.</summary>
    public static string? Problem(CustomTunnel tunnel, IReadOnlyList<CustomTunnel> saved, string? rank, bool serverHasPerks)
    {
        List<CustomTunnel> others = saved.Where(t => t.Id != tunnel.Id).ToList();
        if (string.IsNullOrWhiteSpace(tunnel.Name) || tunnel.Name.Length > 32)
        {
            return "Give the tunnel a name of up to 32 characters.";
        }

        if (!CustomTunnelTypes.Options.Any(o => o.Key == tunnel.Type))
        {
            return "Choose a tunnel type.";
        }

        if (tunnel.LocalPort is < 1 or > 65535)
        {
            return "The local port is a number from 1 to 65535.";
        }

        if (others.Count >= Limit)
        {
            return $"You can have {Limit} custom tunnels. Delete one first.";
        }

        if (tunnel.UsePerks && (serverHasPerks || others.Any(t => t.UsePerks)))
        {
            return "Your VoxelPort perks are already used by another tunnel or server. Turn them off there first.";
        }

        if (!CustomTunnelTypes.IsCustom(tunnel.Type))
        {
            return null;
        }

        if (Refused.Contains(tunnel.LocalPort))
        {
            return $"Port {tunnel.LocalPort} is used for remote access, file sharing, mail or databases, so VoxelPort does not forward it.";
        }

        if (rank == null)
        {
            return "Your VoxelPort rank could not be checked. Sign in on the Tunnel page and try again.";
        }

        return IsSupporter(rank) ? null : "Tunnels for other games need a VoxelPort Supporter rank. Minecraft tunnels are free.";
    }

    public static IReadOnlyList<string> Arguments(string dataDirectory, CustomTunnel tunnel)
    {
        var arguments = new List<string>
        {
            "--data", dataDirectory,
            "tunnel", "--server", "t" + tunnel.Id.ToString("N"),
            "--port", tunnel.LocalPort.ToString(CultureInfo.InvariantCulture),
        };
        if (CustomTunnelTypes.IsCustom(tunnel.Type))
        {
            arguments.Add("--protocol");
            arguments.Add(tunnel.Type);
        }
        else if (tunnel.Type == CustomTunnelTypes.MinecraftBedrock)
        {
            arguments.Add("--bedrock-server");
        }

        if (VoxelPortRegions.IsFixed(tunnel.Region))
        {
            arguments.Add("--region");
            arguments.Add(tunnel.Region);
        }

        if (tunnel.UsePerks)
        {
            arguments.Add("--primary");
        }

        return arguments;
    }

    /// <summary>What to add at the user's own DNS provider so <paramref name="domain"/> leads to the tunnel.</summary>
    public static DnsRecord? OwnDomain(string type, string domain, string address)
    {
        domain = (domain ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (!Regex.IsMatch(domain, @"^([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,24}$", RegexOptions.None, RegexLimit))
        {
            return null;
        }

        int colon = (address ?? string.Empty).LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(address![(colon + 1)..], out int port))
        {
            return null;
        }

        string host = address[..colon];
        const string Changes = " The port can change if the tunnel is not used for a long time; update the record if it does.";
        return type == CustomTunnelTypes.MinecraftJava
            ? new DnsRecord("SRV", $"_minecraft._tcp.{domain}", $"0 5 {port} {host}", $"Players then join {domain} with no port." + Changes)
            : new DnsRecord("CNAME", domain, host, $"Players join {domain}:{port}." + Changes);
    }
}

/// <summary>The custom tunnels, kept in one file. A file that cannot be read counts as empty.</summary>
public sealed class CustomTunnelStore
{
    private readonly Func<string> _file;
    private readonly object _lock = new();

    public CustomTunnelStore(Func<string> file) => _file = file;

    public IReadOnlyList<CustomTunnel> Load()
    {
        lock (_lock)
        {
            try
            {
                return JsonSerializer.Deserialize<List<CustomTunnel>>(File.ReadAllText(_file())) ?? new List<CustomTunnel>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {
                return Array.Empty<CustomTunnel>();
            }
        }
    }

    public void Save(IEnumerable<CustomTunnel> tunnels)
    {
        lock (_lock)
        {
            string file = _file();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            FileUtils.AtomicWriteAllText(file, JsonSerializer.Serialize(tunnels.ToList()));
        }
    }
}

/// <summary>The last lines every VoxelPort tunnel said, in memory only, without player addresses or sign-in links.</summary>
public sealed class TunnelLog
{
    private static readonly Regex Links = new(@"https?://\S+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Addresses = new(
        @"(\[?(?:[0-9a-fA-F]{1,4}:){2,7}:?[0-9a-fA-F]{0,4}(?:::?[0-9a-fA-F]{1,4})*\]?|\b(?:\d{1,3}\.){3}\d{1,3}\b)(?::\d{1,5})?",
        RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Clock = new(@"^\d{1,2}:\d{2}:\d{2}$", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private readonly int _limit;
    private readonly Queue<(string Source, string Line)> _lines = new();
    private readonly object _lock = new();

    public TunnelLog(int limit = 1000) => _limit = limit;

    public event Action? Changed;

    public void Add(string source, string message)
    {
        string clean = Links.Replace(message ?? string.Empty, "[link]");
        clean = Addresses.Replace(clean, m => Clock.IsMatch(m.Value) ? m.Value : "[address]");
        string line = $"{DateTime.Now:HH:mm:ss}  [{source}]  {clean}";
        lock (_lock)
        {
            _lines.Enqueue((source, line));
            while (_lines.Count > _limit)
            {
                _lines.Dequeue();
            }
        }

        Changed?.Invoke();
    }

    public IReadOnlyList<string> Lines(string? source = null)
    {
        lock (_lock)
        {
            return _lines.Where(l => source == null || l.Source == source).Select(l => l.Line).ToArray();
        }
    }

    public IReadOnlyList<string> Sources()
    {
        lock (_lock)
        {
            return _lines.Select(l => l.Source).Distinct().ToArray();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lines.Clear();
        }

        Changed?.Invoke();
    }
}

public sealed record CustomTunnelStatus(string State, string? Address);

/// <summary>Runs the enabled custom tunnels, one agent process each.</summary>
public sealed class CustomTunnelRunner : IDisposable
{
    private sealed class Session
    {
        public VoxelPortShare? Share { get; set; }
        public CustomTunnelStatus Status { get; set; } = new("Connecting", null);
        public string? Error { get; set; }
    }

    private readonly CustomTunnelStore _store;
    private readonly Func<IReadOnlyList<string>, ProcessStartInfo> _startInfo;
    private readonly Func<CustomTunnel, Task> _ensureAgent;
    private readonly Func<Task<string?>> _rank;
    private readonly Func<bool> _serverHasPerks;
    private readonly Func<string> _dataDirectory;
    private readonly TunnelLog _log;
    private readonly Action<VoxelPortShare>? _started;
    private readonly Dictionary<Guid, Session> _sessions = new();
    private readonly Dictionary<Guid, string> _stopped = new();
    private readonly object _lock = new();

    public CustomTunnelRunner(
        CustomTunnelStore store,
        Func<IReadOnlyList<string>, ProcessStartInfo> startInfo,
        Func<CustomTunnel, Task> ensureAgent,
        Func<Task<string?>> rank,
        Func<bool> serverHasPerks,
        Func<string> dataDirectory,
        TunnelLog log,
        Action<VoxelPortShare>? started = null)
    {
        _store = store;
        _startInfo = startInfo;
        _ensureAgent = ensureAgent;
        _rank = rank;
        _serverHasPerks = serverHasPerks;
        _dataDirectory = dataDirectory;
        _log = log;
        _started = started;
    }

    public event Action? Changed;

    /// <summary>The rank the relay reported to the tunnel that uses the account.</summary>
    public string? PerksRank { get; private set; }

    public IReadOnlyList<CustomTunnel> Tunnels => _store.Load();

    public CustomTunnelStatus StatusOf(Guid id)
    {
        lock (_lock)
        {
            return _sessions.TryGetValue(id, out Session? session)
                ? session.Status
                : new CustomTunnelStatus(_stopped.TryGetValue(id, out string? why) ? why : "Off", null);
        }
    }

    /// <summary>Saves a new tunnel and starts it if enabled. Returns why not, or null.</summary>
    public async Task<string?> CreateAsync(CustomTunnel tunnel)
    {
        List<CustomTunnel> saved = _store.Load().ToList();
        string? rank = CustomTunnelTypes.IsCustom(tunnel.Type) ? await _rank().ConfigureAwait(false) : null;
        string? problem = CustomTunnelRules.Problem(tunnel, saved, rank, _serverHasPerks());
        if (problem != null)
        {
            return problem;
        }

        saved.Add(tunnel);
        _store.Save(saved);
        if (tunnel.Enabled)
        {
            await StartAsync(tunnel).ConfigureAwait(false);
        }

        Changed?.Invoke();
        return null;
    }

    public async Task SetEnabledAsync(Guid id, bool enabled)
    {
        List<CustomTunnel> saved = _store.Load().ToList();
        if (saved.FirstOrDefault(t => t.Id == id) is not CustomTunnel tunnel)
        {
            return;
        }

        tunnel.Enabled = enabled;
        _store.Save(saved);
        await StopAsync(id).ConfigureAwait(false);
        if (enabled)
        {
            await StartAsync(tunnel).ConfigureAwait(false);
        }

        Changed?.Invoke();
    }

    public async Task DeleteAsync(Guid id)
    {
        await StopAsync(id).ConfigureAwait(false);
        _store.Save(_store.Load().Where(t => t.Id != id).ToList());
        Changed?.Invoke();
    }

    public async Task StartEnabledAsync()
    {
        foreach (CustomTunnel tunnel in _store.Load().Where(t => t.Enabled).ToList())
        {
            await StartAsync(tunnel).ConfigureAwait(false);
        }

        Changed?.Invoke();
    }

    /// <summary>Sends a command such as <c>claim name</c> to the running tunnel that uses the perks.</summary>
    public async Task<bool> SendToPerksTunnelAsync(string command)
    {
        Guid? id = _store.Load().FirstOrDefault(t => t.UsePerks)?.Id;
        VoxelPortShare? share = null;
        lock (_lock)
        {
            if (id != null && _sessions.TryGetValue(id.Value, out Session? session) && session.Status.Address != null)
            {
                share = session.Share;
            }
        }

        return share != null && await share.SendAsync(command).ConfigureAwait(false);
    }

    private async Task StartAsync(CustomTunnel tunnel)
    {
        var session = new Session();
        lock (_lock)
        {
            if (_sessions.ContainsKey(tunnel.Id))
            {
                return;
            }

            _sessions[tunnel.Id] = session;
            _stopped.Remove(tunnel.Id);
        }

        try
        {
            string? rank = CustomTunnelTypes.IsCustom(tunnel.Type) ? await _rank().ConfigureAwait(false) : null;
            string? problem = CustomTunnelRules.Problem(tunnel, _store.Load(), rank, _serverHasPerks());
            if (problem != null)
            {
                Fail(tunnel, session, problem);
                return;
            }

            await _ensureAgent(tunnel).ConfigureAwait(false);
            var share = new VoxelPortShare(
                _startInfo(CustomTunnelRules.Arguments(_dataDirectory(), tunnel)),
                e => OnEvent(tunnel, session, e),
                () => OnExit(tunnel, session));
            lock (_lock)
            {
                if (!_sessions.TryGetValue(tunnel.Id, out Session? current) || current != session)
                {
                    share.Dispose();
                    return;
                }

                session.Share = share;
                share.Start();
            }

            _log.Add(tunnel.Name, $"Starting for local port {tunnel.LocalPort}.");
            _started?.Invoke(share);
        }
        catch (Exception ex)
        {
            Fail(tunnel, session, ex.Message);
        }
    }

    private void Fail(CustomTunnel tunnel, Session session, string why)
    {
        lock (_lock)
        {
            if (!_sessions.TryGetValue(tunnel.Id, out Session? current) || current != session)
            {
                return;
            }

            _sessions.Remove(tunnel.Id);
            _stopped[tunnel.Id] = why;
        }

        session.Share?.Dispose();
        _log.Add(tunnel.Name, why);
        Changed?.Invoke();
    }

    private void OnEvent(CustomTunnel tunnel, Session session, VoxelPortEvent e)
    {
        switch (e.Event)
        {
            case "online":
                session.Status = new CustomTunnelStatus("Online", e.Address);
                _log.Add(tunnel.Name, $"Online at {e.Address}");
                break;
            case "error":
                session.Error = e.Message;
                _log.Add(tunnel.Name, e.Message ?? "error");
                break;
            case "log":
                _log.Add(tunnel.Name, e.Message ?? string.Empty);
                break;
            case "rank":
                PerksRank = tunnel.UsePerks ? e.Rank : PerksRank;
                break;
            case "name":
                _log.Add(tunnel.Name, string.IsNullOrEmpty(e.Address) ? "Custom address removed." : $"Custom address: {e.Address}");
                break;
            case "status":
                _log.Add(tunnel.Name, e.State ?? string.Empty);
                break;
            case "sign_in":
                Fail(tunnel, session, "Sign in with Discord on the Tunnel page, then enable the tunnel again.");
                return;
            default:
                return;
        }

        Changed?.Invoke();
    }

    private void OnExit(CustomTunnel tunnel, Session session) => Fail(tunnel, session, session.Error ?? "The tunnel stopped.");

    private async Task StopAsync(Guid id)
    {
        Session? session;
        lock (_lock)
        {
            _stopped.Remove(id);
            if (!_sessions.Remove(id, out session))
            {
                return;
            }
        }

        if (session.Share is VoxelPortShare share)
        {
            await share.StopAsync().ConfigureAwait(false);
            share.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (Session session in _sessions.Values)
            {
                session.Share?.Dispose();
            }

            _sessions.Clear();
        }
    }
}
