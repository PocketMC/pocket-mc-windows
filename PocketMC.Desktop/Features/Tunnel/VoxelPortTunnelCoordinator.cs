using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Interfaces.Instances;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Networking;
using PocketMC.Application.Services.Shell;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure;
using PocketMC.Infrastructure.Tunnel.VoxelPort;

namespace PocketMC.Desktop.Features.Tunnel;

public interface IVoxelPortSharing
{
    /// <summary>Gives the instance a public address, or puts the one it already has back on its card.</summary>
    void Share(InstanceCardViewModel vm, IReadOnlyList<PortCheckRequest> requests, string region, bool primary);
}

/// <summary>
/// Runs one VoxelPort tunnel per running instance, downloading the program first if it is not there.
/// A tunnel ends when its server stops; the same instance gets the same address next time.
/// </summary>
public sealed class VoxelPortTunnelCoordinator : IVoxelPortSharing, IDisposable
{
    private sealed class Session
    {
        public required InstanceCardViewModel Vm { get; set; }
        public VoxelPortShare? Share { get; set; }
        public VoxelPortEvent? Online { get; set; }
        public string? LastError { get; set; }
        public bool Primary { get; init; }
        public string? Rank { get; set; }
        public bool RestartHintShown { get; set; }
    }

    private readonly ApplicationState _applicationState;
    private readonly VoxelPortRuntime _runtime;
    private readonly VoxelPortUpdateSchedule? _updates;
    private readonly CustomTunnelRunner? _custom;
    private readonly TunnelLog? _log;
    private readonly VoxelPortLaunchArguments _launch;
    private readonly InstanceRegistry _registry;
    private readonly IServerLifecycleService _lifecycle;
    private readonly JobObject _jobObject;
    private readonly IDialogService _dialogService;
    private readonly IAppDispatcher _dispatcher;
    private readonly ILogger<VoxelPortTunnelCoordinator> _logger;
    private readonly Dictionary<Guid, Session> _sessions = new();
    private readonly object _lock = new();

    public VoxelPortTunnelCoordinator(
        ApplicationState applicationState,
        VoxelPortRuntime runtime,
        VoxelPortLaunchArguments launch,
        InstanceRegistry registry,
        IServerLifecycleService lifecycle,
        JobObject jobObject,
        IDialogService dialogService,
        IAppDispatcher dispatcher,
        ILogger<VoxelPortTunnelCoordinator> logger,
        VoxelPortUpdateSchedule? updates = null,
        CustomTunnelRunner? custom = null,
        TunnelLog? log = null)
    {
        _updates = updates;
        _custom = custom;
        _log = log;
        if (custom != null && applicationState.IsConfigured)
        {
            // Tunnels left enabled start with the app.
            _ = custom.StartEnabledAsync();
        }
        _applicationState = applicationState;
        _runtime = runtime;
        _launch = launch;
        _registry = registry;
        _lifecycle = lifecycle;
        _jobObject = jobObject;
        _dialogService = dialogService;
        _dispatcher = dispatcher;
        _logger = logger;
        _lifecycle.OnInstanceStateChanged += OnInstanceStateChanged;
    }

    public void Share(InstanceCardViewModel vm, IReadOnlyList<PortCheckRequest> requests, string region, bool primary)
    {
        if (!_applicationState.IsConfigured)
        {
            return;
        }

        Session session;
        lock (_lock)
        {
            if (_sessions.TryGetValue(vm.Id, out Session? existing))
            {
                existing.Vm = vm;
                Show(existing);
                return;
            }

            if (primary && _custom?.Tunnels.Any(t => t.Enabled && t.UsePerks) == true)
            {
                primary = false;
                Message = "A custom tunnel is using your VoxelPort perks, so this server runs without them.";
            }

            session = new Session { Vm = vm, Primary = primary };
            _sessions[vm.Id] = session;
        }

        _ = StartAsync(session, requests, region);
        if (!primary && requests.Any(r => r.Engine == PortEngine.SimpleVoiceChat || r.BindingRole == PortBindingRole.SimpleVoiceChat))
        {
            _dispatcher.Invoke(() => vm.SetSimpleVoiceChatWarning("Voice chat through VoxelPort needs Supporter Plus: turn on \"Use my VoxelPort perks\" for this server."));
        }
    }

    private async Task StartAsync(Session session, IReadOnlyList<PortCheckRequest> requests, string region)
    {
        Guid id = session.Vm.Id;
        try
        {
            string root = _applicationState.GetRequiredAppRootPath();
            IReadOnlyList<string>? arguments = VoxelPortArguments.Build(VoxelPortRuntime.DataIn(root), id, requests, region, session.Primary);
            if (arguments == null)
            {
                Forget(id, session);
                return;
            }

            _dispatcher.Invoke(() => session.Vm.SetTunnelResolving(true));
            await _runtime.EnsureInstalledAsync(root);

            var startInfo = new ProcessStartInfo(VoxelPortRuntime.ExecutableIn(root));
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            var share = new VoxelPortShare(startInfo, e => OnEvent(session, e), () => OnExit(id, session));
            lock (_lock)
            {
                // The server may have stopped while the program was downloading.
                if (!_sessions.TryGetValue(id, out Session? current) || current != session)
                {
                    share.Dispose();
                    return;
                }

                session.Share = share;
                share.Start();
            }

            try
            {
                _jobObject.AddProcess(share.Handle);
            }
            catch (Exception ex)
            {
                // The program also stops when its input closes, so this only matters if PocketMC is killed.
                _logger.LogWarning(ex, "Failed to assign VoxelPort to the job object.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not start VoxelPort for {InstanceName}.", session.Vm.Name);
            if (Forget(id, session))
            {
                session.Share?.Dispose();
                Clear(session.Vm);
                Warn($"VoxelPort could not be started.\n\n{ex.Message}");
            }
        }
    }

    public IReadOnlyList<VoxelPortTunnelInfo> Tunnels
    {
        get
        {
            lock (_lock)
            {
                return _sessions.Values
                    .Where(s => s.Online?.Address != null)
                    .Select(s => new VoxelPortTunnelInfo(
                        s.Vm.Name,
                        s.Online!.Address!,
                        s.Online.BedrockHost != null ? $"{s.Online.BedrockHost}:{s.Online.BedrockPort}" : null,
                        s.Primary))
                    .ToArray();
            }
        }
    }

    public event Action? TunnelsChanged;

    private void NotifyTunnels() => _dispatcher.Invoke(() => TunnelsChanged?.Invoke());

    private void OnEvent(Session session, VoxelPortEvent e)
    {
        string? said = e.Event switch
        {
            "online" => $"Online at {e.Address}",
            "status" => e.State,
            "error" or "log" => e.Message,
            _ => null,
        };
        if (said != null)
        {
            _log?.Add(session.Vm.Name, said);
        }

        switch (e.Event)
        {
            case "sign_in":
                _logger.LogInformation("VoxelPort sign-in needed: {Url}", e.Url);
                Warn("Continue with Discord in the browser window VoxelPort just opened.\n\nYour server gets its public address once you have signed in.");
                break;
            case "online":
                session.Online = e;
                Show(session);
                CheckBedrock(session, e);
                NotifyTunnels();
                break;
            case "rank":
                session.Rank = e.Rank;
                NotifyTunnels();
                break;
            case "voice":
                if (e.VoiceAddress != null)
                {
                    ShowVoice(session, e.VoiceAddress);
                }

                break;
            case "name":
                Message = string.IsNullOrEmpty(e.Address) ? "Your custom address was removed." : $"Your address is {e.Address}";
                NotifyTunnels();
                break;
            case "error":
                session.LastError = e.Message;
                Message = e.Message;
                NotifyTunnels();
                _logger.LogWarning("VoxelPort: {Message}", e.Message);
                break;
            case "log":
                _logger.LogInformation("VoxelPort: {Message}", e.Message);
                break;
        }
    }

    /// <summary>The last thing VoxelPort had to say about an address or a refusal.</summary>
    public string? Message { get; private set; }

    /// <summary>The Supporter rank the relay reported for the server that uses the account's identity.</summary>
    public string? Rank
    {
        get
        {
            lock (_lock)
            {
                return _sessions.Values.FirstOrDefault(s => s.Primary)?.Rank;
            }
        }
    }

    /// <summary>Claims a custom address, or releases the current one when <paramref name="name"/> is null.</summary>
    public async Task<bool> ChangeAddressAsync(string? name)
    {
        VoxelPortShare? share;
        lock (_lock)
        {
            share = _sessions.Values.FirstOrDefault(s => s.Primary && s.Online != null)?.Share;
        }

        return share != null && await share.SendAsync(name == null ? "release" : $"claim {name}");
    }

    /// <summary>Geyser reads the public address when Java starts, so a first or changed address needs one restart.</summary>
    private void CheckBedrock(Session session, VoxelPortEvent online)
    {
        if (session.RestartHintShown || online.BedrockHost == null || online.BedrockPort is not int port ||
            _launch.AdvertisedFor(session.Vm.Id) == $"{online.BedrockHost}:{port}")
        {
            return;
        }

        session.RestartHintShown = true;
        Warn($"Restart '{session.Vm.Name}' once so Bedrock players can join.\n\nGeyser needs to start knowing its public address, {online.BedrockHost}:{port}.");
    }

    private void ShowVoice(Session session, string address)
    {
        InstanceCardViewModel vm = session.Vm;
        string? folder = _registry.GetPath(vm.Id);
        bool changed = folder != null && SimpleVoiceChatConfigService.TryPatchVoiceHost(folder, address);
        _dispatcher.Invoke(() =>
        {
            _applicationState.SetVoiceChatTunnelAddress(vm.Id, address);
            vm.VoiceChatTunnelAddress = address;
            vm.ClearSimpleVoiceChatWarning();
            if (changed)
            {
                vm.SetSimpleVoiceChatWarning("Restart required for Simple Voice Chat tunnel changes to apply.");
            }
        });
    }

    private void Show(Session session)
    {
        VoxelPortEvent? online = session.Online;
        if (online?.Address == null)
        {
            return;
        }

        InstanceCardViewModel vm = session.Vm;
        _dispatcher.Invoke(() =>
        {
            _applicationState.SetTunnelAddress(vm.Id, online.Address);
            vm.TunnelAddress = online.Address;
            if (vm.IsBedrockServer)
            {
                _applicationState.SetNumericTunnelAddress(vm.Id, online.Address);
                vm.NumericTunnelAddress = online.Address;
            }

            if (online.BedrockHost != null && online.BedrockPort is int port)
            {
                string bedrock = $"{online.BedrockHost}:{port}";
                _applicationState.SetBedrockTunnelAddress(vm.Id, bedrock);
                _applicationState.SetBedrockNumericTunnelAddress(vm.Id, bedrock);
                vm.BedrockTunnelAddress = bedrock;
                vm.BedrockNumericTunnelAddress = bedrock;
            }

            vm.SetTunnelResolving(false);
            vm.ClearPortIssue();
        });
    }

    private void Clear(InstanceCardViewModel vm) => _dispatcher.Invoke(() =>
    {
        _applicationState.SetTunnelAddress(vm.Id, string.Empty);
        _applicationState.SetNumericTunnelAddress(vm.Id, string.Empty);
        _applicationState.SetBedrockTunnelAddress(vm.Id, string.Empty);
        _applicationState.SetBedrockNumericTunnelAddress(vm.Id, string.Empty);
        _applicationState.SetVoiceChatTunnelAddress(vm.Id, string.Empty);
        vm.VoiceChatTunnelAddress = null;
        vm.TunnelAddress = null;
        vm.NumericTunnelAddress = null;
        vm.BedrockTunnelAddress = null;
        vm.BedrockNumericTunnelAddress = null;
        vm.SetTunnelResolving(false);
    });

    private bool Forget(Guid instanceId, Session session)
    {
        lock (_lock)
        {
            return _sessions.TryGetValue(instanceId, out Session? current) && current == session && _sessions.Remove(instanceId);
        }
    }

    /// <summary>The program ended by itself; a stop that was asked for has already removed the session.</summary>
    private void OnExit(Guid instanceId, Session session)
    {
        if (!Forget(instanceId, session))
        {
            return;
        }

        Clear(session.Vm);
        NotifyTunnels();
        session.Share?.Dispose();
        if (session.LastError != null)
        {
            Warn(session.LastError);
        }
    }

    private void OnInstanceStateChanged(Guid instanceId, ServerState state)
    {
        if (state is not (ServerState.Stopping or ServerState.Stopped or ServerState.Crashed))
        {
            return;
        }

        Session? session;
        lock (_lock)
        {
            if (!_sessions.Remove(instanceId, out session))
            {
                return;
            }
        }

        Clear(session.Vm);
        NotifyTunnels();
        if (session.Share is VoxelPortShare share)
        {
            _ = share.StopAsync().ContinueWith(_ => share.Dispose());
        }
    }

    private void Warn(string message) => _dispatcher.Invoke(() => _dialogService.ShowMessage("VoxelPort", message, DialogType.Information));

    public void Dispose()
    {
        _lifecycle.OnInstanceStateChanged -= OnInstanceStateChanged;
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
