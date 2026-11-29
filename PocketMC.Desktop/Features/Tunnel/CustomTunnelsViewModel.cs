using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;

namespace PocketMC.Desktop.Features.Tunnel;

public sealed record CustomTunnelItem(Guid Id, string Name, string Type, string Summary, string Status, string? Address, bool Enabled)
{
    public bool HasAddress => !string.IsNullOrEmpty(Address);
    public string ToggleText => Enabled ? "Disable" : "Enable";
}

/// <summary>The custom tunnel list and the Create Tunnel form.</summary>
public sealed class CustomTunnelsViewModel : ViewModelBase
{
    private readonly CustomTunnelRunner _runner;
    private readonly Action<Action> _onUi;
    private bool _attached;

    public CustomTunnelsViewModel(CustomTunnelRunner runner, Action<Action>? onUi = null)
    {
        _runner = runner;
        _onUi = onUi ?? (action => action());
        Reload();
    }

    public IReadOnlyList<KeyValuePair<string, string>> Types => CustomTunnelTypes.Options;
    public IReadOnlyList<KeyValuePair<string, string>> Regions => VoxelPortRegions.Options;

    private IReadOnlyList<CustomTunnelItem> _items = Array.Empty<CustomTunnelItem>();
    public IReadOnlyList<CustomTunnelItem> Items
    {
        get => _items;
        private set
        {
            if (SetProperty(ref _items, value))
            {
                OnPropertyChanged(nameof(HasItems));
            }
        }
    }

    public bool HasItems => Items.Count > 0;

    private string _newName = string.Empty;
    public string NewName { get => _newName; set => SetProperty(ref _newName, value); }

    private string _newType = CustomTunnelTypes.MinecraftJava;
    public string NewType
    {
        get => _newType;
        set
        {
            if (SetProperty(ref _newType, value) && value != null)
            {
                // The usual port of what was picked, unless the user typed their own.
                if (NewPort is "25565" or "19132")
                {
                    NewPort = value == CustomTunnelTypes.MinecraftBedrock ? "19132" : "25565";
                }
            }
        }
    }

    private string _newPort = "25565";
    public string NewPort { get => _newPort; set => SetProperty(ref _newPort, value); }

    private string _newRegion = VoxelPortRegions.Auto;
    public string NewRegion { get => _newRegion; set => SetProperty(ref _newRegion, value); }

    private bool _newEnabled = true;
    public bool NewEnabled { get => _newEnabled; set => SetProperty(ref _newEnabled, value); }

    private bool _newUsePerks;
    public bool NewUsePerks { get => _newUsePerks; set => SetProperty(ref _newUsePerks, value); }

    private string _formError = string.Empty;
    public string FormError { get => _formError; private set => SetProperty(ref _formError, value); }

    public void Attach()
    {
        if (!_attached)
        {
            _runner.Changed += OnChanged;
            _attached = true;
        }

        Reload();
    }

    public void Detach()
    {
        _runner.Changed -= OnChanged;
        _attached = false;
    }

    private void OnChanged() => _onUi(Reload);

    private void Reload() => Items = _runner.Tunnels.Select(t =>
    {
        CustomTunnelStatus status = _runner.StatusOf(t.Id);
        string type = CustomTunnelTypes.Options.FirstOrDefault(o => o.Key == t.Type).Value?.Replace(" (Supporter)", string.Empty) ?? t.Type;
        string region = VoxelPortRegions.Options.FirstOrDefault(o => o.Key == t.Region).Value ?? t.Region;
        return new CustomTunnelItem(t.Id, t.Name, t.Type, $"{type} · port {t.LocalPort} · {region}", status.State, status.Address, t.Enabled);
    }).ToArray();

    /// <summary>True when the tunnel was made; otherwise <see cref="FormError"/> says why.</summary>
    public async Task<bool> CreateAsync()
    {
        if (!int.TryParse(NewPort, out int port))
        {
            FormError = "The local port is a number from 1 to 65535.";
            return false;
        }

        var tunnel = new CustomTunnel
        {
            Id = Guid.NewGuid(),
            Name = NewName.Trim(),
            Type = NewType,
            LocalPort = port,
            Region = NewRegion,
            Enabled = NewEnabled,
            UsePerks = NewUsePerks,
        };
        try
        {
            string? problem = await _runner.CreateAsync(tunnel);
            FormError = problem ?? string.Empty;
            if (problem != null)
            {
                return false;
            }
        }
        catch (Exception ex)
        {
            FormError = ex.Message;
            return false;
        }

        NewName = string.Empty;
        NewUsePerks = false;
        Reload();
        return true;
    }

    public async Task ToggleAsync(Guid id)
    {
        CustomTunnelItem? item = Items.FirstOrDefault(i => i.Id == id);
        if (item != null)
        {
            await _runner.SetEnabledAsync(id, !item.Enabled);
            Reload();
        }
    }

    public async Task DeleteAsync(Guid id)
    {
        await _runner.DeleteAsync(id);
        Reload();
    }

    /// <summary>What to show for a domain of the user's own.</summary>
    public static string DnsText(CustomTunnelItem item, string domain)
    {
        DnsRecord? record = CustomTunnelRules.OwnDomain(item.Type, domain, item.Address ?? string.Empty);
        return record == null
            ? "Enter a domain you own, such as play.example.com."
            : $"Add this record where you manage your domain:\n\nType: {record.Type}\nName: {record.Name}\nValue: {record.Value}\n\n{record.Note}";
    }
}

public sealed class TunnelLogViewModel : ViewModelBase
{
    public const string All = "All tunnels";

    private readonly TunnelLog _log;
    private readonly Action<Action> _onUi;

    public TunnelLogViewModel(TunnelLog log, Action<Action>? onUi = null)
    {
        _log = log;
        _onUi = onUi ?? (action => action());
        Refresh();
    }

    private IReadOnlyList<string> _sources = new[] { All };
    public IReadOnlyList<string> Sources { get => _sources; private set => SetProperty(ref _sources, value); }

    private string _selectedSource = All;
    public string SelectedSource
    {
        get => _selectedSource;
        set
        {
            if (value != null && SetProperty(ref _selectedSource, value))
            {
                Refresh();
            }
        }
    }

    private string _text = string.Empty;
    public string Text { get => _text; private set => SetProperty(ref _text, value); }

    public void Attach()
    {
        _log.Changed -= OnChanged;
        _log.Changed += OnChanged;
        Refresh();
    }

    public void Detach() => _log.Changed -= OnChanged;

    public void Clear() => _log.Clear();

    private void OnChanged() => _onUi(Refresh);

    private void Refresh()
    {
        string[] sources = new[] { All }.Concat(_log.Sources()).ToArray();
        if (!sources.SequenceEqual(Sources))
        {
            Sources = sources;
        }

        Text = string.Join(Environment.NewLine, _log.Lines(SelectedSource == All ? null : SelectedSource));
    }
}
