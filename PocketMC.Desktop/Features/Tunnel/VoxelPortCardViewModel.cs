using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Application.Services.Shell;
using PocketMC.Desktop.Core.Mvvm;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Infrastructure.Tunnel.VoxelPort;

namespace PocketMC.Desktop.Features.Tunnel;

public sealed record VoxelPortTunnelInfo(string ServerName, string Address, string? BedrockAddress, bool Primary = false);

/// <summary>What the VoxelPort card needs from the rest of the app.</summary>
public interface IVoxelPortControl
{
    bool IsInstalled { get; }
    Task InstallAsync(IProgress<DownloadProgress>? progress, CancellationToken token);
    Task<VoxelPortAccountStatus> AccountAsync(VoxelPortAccountCommand command, Action<string>? onSignInUrl, CancellationToken token);
    IReadOnlyList<VoxelPortTunnelInfo> Tunnels { get; }
    event Action? TunnelsChanged;
    bool UseForNewServers { get; set; }
    string NewServerRegion { get; set; }
    bool AutoUpdate { get; set; }
    string? InstalledVersion { get; }
    string? Rank { get; }
    string? Message { get; }
    Task<bool> ChangeAddressAsync(string? name);
}

public sealed class VoxelPortControl : IVoxelPortControl
{
    private readonly ApplicationState _applicationState;
    private readonly SettingsManager _settingsManager;
    private readonly VoxelPortRuntime _runtime;
    private readonly VoxelPortAccount _account;
    private readonly VoxelPortTunnelCoordinator _coordinator;
    private readonly CustomTunnelRunner _custom;

    public VoxelPortControl(
        ApplicationState applicationState,
        SettingsManager settingsManager,
        VoxelPortRuntime runtime,
        VoxelPortAccount account,
        VoxelPortTunnelCoordinator coordinator,
        CustomTunnelRunner custom)
    {
        _custom = custom;
        _applicationState = applicationState;
        _settingsManager = settingsManager;
        _runtime = runtime;
        _account = account;
        _coordinator = coordinator;
    }

    public bool IsInstalled => _applicationState.IsConfigured && _runtime.IsInstalled(_applicationState.GetRequiredAppRootPath());

    public Task InstallAsync(IProgress<DownloadProgress>? progress, CancellationToken token) =>
        _runtime.EnsureInstalledAsync(_applicationState.GetRequiredAppRootPath(), progress, token);

    public Task<VoxelPortAccountStatus> AccountAsync(VoxelPortAccountCommand command, Action<string>? onSignInUrl, CancellationToken token) =>
        _account.RunAsync(VoxelPortRuntime.DataIn(_applicationState.GetRequiredAppRootPath()), command, onSignInUrl, token);

    public IReadOnlyList<VoxelPortTunnelInfo> Tunnels => _coordinator.Tunnels
        .Concat(_custom.Tunnels
            .Select(t => (Tunnel: t, _custom.StatusOf(t.Id).Address))
            .Where(x => x.Address != null)
            .Select(x => new VoxelPortTunnelInfo(x.Tunnel.Name, x.Address!, null, x.Tunnel.UsePerks)))
        .ToArray();

    public string? Rank => _coordinator.Rank ?? _custom.PerksRank;

    public string? Message => _coordinator.Message;

    public async Task<bool> ChangeAddressAsync(string? name) =>
        await _coordinator.ChangeAddressAsync(name) || await _custom.SendToPerksTunnelAsync(name == null ? "release" : $"claim {name}");

    public event Action? TunnelsChanged
    {
        add
        {
            _coordinator.TunnelsChanged += value;
            _custom.Changed += value;
        }
        remove
        {
            _coordinator.TunnelsChanged -= value;
            _custom.Changed -= value;
        }
    }

    public string NewServerRegion
    {
        get => _applicationState.Settings.NewServerVoxelPortRegion;
        set
        {
            AppSettings settings = _settingsManager.Load();
            settings.NewServerVoxelPortRegion = value;
            _settingsManager.Save(settings);
            _applicationState.Settings.NewServerVoxelPortRegion = value;
        }
    }

    public bool AutoUpdate
    {
        get => _applicationState.Settings.VoxelPortAutoUpdate;
        set
        {
            AppSettings settings = _settingsManager.Load();
            settings.VoxelPortAutoUpdate = value;
            _settingsManager.Save(settings);
            _applicationState.Settings.VoxelPortAutoUpdate = value;
        }
    }

    public string? InstalledVersion => _applicationState.IsConfigured ? _runtime.InstalledVersion(_applicationState.GetRequiredAppRootPath()) : null;

    public bool UseForNewServers
    {
        get => _applicationState.Settings.NewServerTunnelProvider == TunnelProviders.VoxelPort;
        set
        {
            string provider = value ? TunnelProviders.VoxelPort : TunnelProviders.Playit;
            AppSettings settings = _settingsManager.Load();
            settings.NewServerTunnelProvider = provider;
            _settingsManager.Save(settings);
            _applicationState.Settings.NewServerTunnelProvider = provider;
        }
    }
}

/// <summary>The VoxelPort card on the Tunnel page: download, Discord sign-in, and the tunnels that are running.</summary>
public sealed class VoxelPortCardViewModel : ViewModelBase
{
    private readonly IVoxelPortControl _control;
    private CancellationTokenSource? _cancel;
    private bool _attached;

    public VoxelPortCardViewModel(IVoxelPortControl control) => _control = control;

    private string _statusText = "Checking...";
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    private string _detailText = string.Empty;
    public string DetailText { get => _detailText; private set => SetProperty(ref _detailText, value); }

    private string _actionText = "Sign in with Discord";
    public string ActionText { get => _actionText; private set => SetProperty(ref _actionText, value); }

    private bool _showAction;
    public bool ShowAction { get => _showAction; private set => SetProperty(ref _showAction, value); }

    private bool _showSignOut;
    public bool ShowSignOut { get => _showSignOut; private set => SetProperty(ref _showSignOut, value); }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
            }
        }
    }

    public bool IsIdle => !IsBusy;

    private string? _signInUrl;
    public string? SignInUrl
    {
        get => _signInUrl;
        private set
        {
            if (SetProperty(ref _signInUrl, value))
            {
                OnPropertyChanged(nameof(HasSignInUrl));
            }
        }
    }

    public bool HasSignInUrl => !string.IsNullOrEmpty(SignInUrl);

    private IReadOnlyList<VoxelPortTunnelInfo> _tunnels = Array.Empty<VoxelPortTunnelInfo>();
    public IReadOnlyList<VoxelPortTunnelInfo> Tunnels
    {
        get => _tunnels;
        private set
        {
            if (SetProperty(ref _tunnels, value))
            {
                OnPropertyChanged(nameof(HasTunnels));
            }
        }
    }

    public bool HasTunnels => Tunnels.Count > 0;

    public bool UseForNewServers
    {
        get => _control.UseForNewServers;
        set
        {
            try
            {
                _control.UseForNewServers = value;
            }
            catch (Exception ex)
            {
                DetailText = ex.Message;
            }

            OnPropertyChanged(nameof(UseForNewServers));
        }
    }

    public IReadOnlyList<KeyValuePair<string, string>> Regions => VoxelPortRegions.Options;

    public string NewServerRegion
    {
        get => _control.NewServerRegion;
        set
        {
            try
            {
                _control.NewServerRegion = value;
            }
            catch (Exception ex)
            {
                DetailText = ex.Message;
            }

            OnPropertyChanged(nameof(NewServerRegion));
        }
    }

    private string? _voxelPortId;
    /// <summary>What a supporter role is given to on the VoxelPort Discord server.</summary>
    public string? VoxelPortId
    {
        get => _voxelPortId;
        private set
        {
            if (SetProperty(ref _voxelPortId, value))
            {
                OnPropertyChanged(nameof(HasVoxelPortId));
            }
        }
    }

    public bool HasVoxelPortId => !string.IsNullOrEmpty(VoxelPortId);

    public bool AutoUpdate
    {
        get => _control.AutoUpdate;
        set
        {
            try
            {
                _control.AutoUpdate = value;
            }
            catch (Exception ex)
            {
                DetailText = ex.Message;
            }

            OnPropertyChanged(nameof(AutoUpdate));
        }
    }

    public string VersionText => _control.InstalledVersion is string version ? $"Agent {version}" : string.Empty;

    public void Attach()
    {
        _screen = System.Threading.SynchronizationContext.Current;
        if (!_attached)
        {
            _control.TunnelsChanged += OnTunnelsChanged;
            _attached = true;
        }

        ShowTunnels();
        OnPropertyChanged(nameof(UseForNewServers));
        OnPropertyChanged(nameof(NewServerRegion));
    }

    public void Detach()
    {
        _control.TunnelsChanged -= OnTunnelsChanged;
        _attached = false;
    }

    private System.Threading.SynchronizationContext? _screen;

    private void OnTunnelsChanged()
    {
        if (_screen != null && _screen != System.Threading.SynchronizationContext.Current)
        {
            _screen.Post(_ => ShowTunnels(), null);
            return;
        }

        ShowTunnels();
    }

    private void ShowTunnels()
    {
        Tunnels = _control.Tunnels;
        OnPropertyChanged(nameof(PerksText));
        OnPropertyChanged(nameof(CanChangeAddress));
        if (_control.Message != null)
        {
            AddressMessage = _control.Message;
        }
    }

    /// <summary>What the account's rank gives, as the relay reports it for the server that uses the account.</summary>
    public string PerksText => _control.Rank switch
    {
        "supporter_plus" => "Supporter Plus: custom address and voice chat.",
        "supporter" => "Supporter: custom address.",
        "free" => "Free: supporter perks are given on our Discord server.",
        _ => "Supporter perks show here while a server that uses them is running.",
    };

    /// <summary>An address can only be changed through the running server that uses the account.</summary>
    public bool CanChangeAddress => Tunnels.Any(t => t.Primary);

    private string _addressName = string.Empty;
    public string AddressName { get => _addressName; set => SetProperty(ref _addressName, value); }

    private string _addressMessage = string.Empty;
    public string AddressMessage { get => _addressMessage; private set => SetProperty(ref _addressMessage, value); }

    public async Task ClaimAddressAsync()
    {
        string name = AddressName.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9]([a-z0-9-]{0,30}[a-z0-9])?$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            AddressMessage = "Use letters, digits and -, for example my-smp.";
            return;
        }

        AddressMessage = await _control.ChangeAddressAsync(name) ? "Asking for your address..." : "Start the server that uses your perks first.";
    }

    public async Task ReleaseAddressAsync() =>
        AddressMessage = await _control.ChangeAddressAsync(null) ? "Removing your address..." : "Start the server that uses your perks first.";

    public Task RefreshAsync() => Do(async token =>
    {
        if (!_control.IsInstalled)
        {
            ShowNotInstalled();
            return;
        }

        Show(await _control.AccountAsync(VoxelPortAccountCommand.Status, null, token));
    });

    /// <summary>The card's main button: download first, then sign in.</summary>
    public Task RunActionAsync() => Do(async token =>
    {
        if (!_control.IsInstalled)
        {
            StatusText = "Downloading...";
            var progress = new Progress<DownloadProgress>(p => DetailText = $"{p.Percentage:0}% downloaded");
            await _control.InstallAsync(progress, token);
            Show(await _control.AccountAsync(VoxelPortAccountCommand.Status, null, token));
            return;
        }

        StatusText = "Waiting for Discord";
        DetailText = "Continue with Discord in your browser.";
        Show(await _control.AccountAsync(VoxelPortAccountCommand.SignIn, url => SignInUrl = url, token));
    });

    public Task SignOutAsync() => Do(async token => Show(await _control.AccountAsync(VoxelPortAccountCommand.SignOut, null, token)));

    public void Cancel() => _cancel?.Cancel();

    private async Task Do(Func<CancellationToken, Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        try
        {
            await work(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Not signed in";
            DetailText = "Cancelled.";
            ShowAction = true;
        }
        catch (Exception ex)
        {
            StatusText = "Could not check";
            DetailText = ex.Message;
            ShowAction = true;
        }
        finally
        {
            _cancel = null;
            SignInUrl = null;
            IsBusy = false;
        }
    }

    private void ShowNotInstalled()
    {
        StatusText = "Not installed";
        DetailText = "VoxelPort is a small program, about 4 MB. VoxelPort publishes signed updates for it.";
        ActionText = "Download VoxelPort";
        ShowAction = true;
        ShowSignOut = false;
    }

    private void Show(VoxelPortAccountStatus status)
    {
        VoxelPortId = status.Id;
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(AutoUpdate));
        string who = status.Name == null ? "your Discord account" : $"Discord: {status.Name}";
        StatusText = status.Allowed ? "Connected" : status.SignedIn ? "Join our Discord" : "Not signed in";
        DetailText = status.Allowed
            ? $"Signed in with {who}. Servers set to VoxelPort get a public address when they start."
            : status.SignedIn
                ? "You are signed in. Join the VoxelPort Discord server, then press Refresh."
                : "Sign in with Discord once to give your servers a public address.";
        ActionText = "Sign in with Discord";
        ShowAction = !status.Allowed;
        ShowSignOut = status.SignedIn;
    }
}
