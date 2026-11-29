using PocketMC.Desktop.Tests.TestSupport.Fixtures;
using System.Net;
using PocketMC.Desktop.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Dashboard;
using PocketMC.Domain.Models;
using PocketMC.Desktop.Features.Networking;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Desktop.Features.Tunnel;

namespace PocketMC.Desktop.Tests.Features.Tunnel;

public sealed class InstanceTunnelOrchestratorTunnelFlowTests
{
    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenResolutionFails_KeepsPreviousTunnelAddress()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Java Existing", serverType: "Paper");
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        workspace.AppState.SetTunnelAddress(metadata.Id, "old.playit.gg:25565");
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError));
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.Equal("old.playit.gg:25565", vm.TunnelAddress);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenExistingTunnelHasNoPublicAddress_ShowsPendingError()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Java Pending", serverType: "Paper");
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ => JsonResponse(TunnelListJson(
            port: 25565,
            connectAddresses: "[]",
            publicAllocations: "[]")));
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.False(vm.HasTunnelAddress);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenCreatedTunnelHasNoPublicAddress_ShowsPendingError()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Java Created Pending", serverType: "Paper");
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        bool created = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                created = true;
                return JsonResponse("""{"status":"success","data":{"id":"created"}}""");
            }

            return JsonResponse(created
                ? TunnelListJson(25565, "[]", "[]")
                : """{"status":"success","data":{"tunnels":[]}}""");
        });
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.True(created);
        Assert.False(vm.HasTunnelAddress);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenDisabledTunnelHasNoPublicAddress_KeepsPreviousTunnelAddress()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Java Disabled", serverType: "Paper");
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        workspace.AppState.SetTunnelAddress(metadata.Id, "old.playit.gg:25565");
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ => JsonResponse(TunnelListJson(
            port: 25565,
            connectAddresses: "[]",
            publicAllocations: "[]",
            enabled: false)));
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.Equal("old.playit.gg:25565", vm.TunnelAddress);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_ForAVoxelPortInstance_SharesItAndLeavesPlayitAlone()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Java VoxelPort", serverType: "Paper");
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        metadata.TunnelProvider = TunnelProviders.VoxelPort;
        metadata.VoxelPortRegion = "eu";
        workspace.InstanceManager.SaveMetadata(metadata, workspace.Registry.GetPath(metadata.Id)!);
        int playitCalls = 0;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
        {
            playitCalls++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        var sharing = new RecordingSharing();
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient, sharing);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        // No Playit binary or secret exists: VoxelPort must not depend on either.
        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.Equal(metadata.Id, Assert.Single(sharing.Shared).Id);
        Assert.Contains(sharing.Ports, p => p == 25565);
        Assert.Equal("eu", sharing.Region);
        Assert.Equal(0, playitCalls);
        Assert.True(await orchestrator.EnsureSimpleVoiceChatBeforeStartAsync(vm, isBeforeLaunch: true));
    }

    private sealed class RecordingSharing : IVoxelPortSharing
    {
        public List<InstanceCardViewModel> Shared { get; } = new();
        public List<int> Ports { get; } = new();

        public string? Region { get; private set; }

        public void Share(InstanceCardViewModel vm, IReadOnlyList<PocketMC.Application.Services.Networking.PortCheckRequest> requests, string region, bool primary)
        {
            Region = region;
            Shared.Add(vm);
            Ports.AddRange(requests.Select(r => r.Port));
        }
    }

    private static InstanceCardViewModel CreateCard(PortReliabilityTestWorkspace workspace, InstanceMetadata metadata)
    {
        var processManager = workspace.CreateServerProcessManager();
        var lifecycleService = workspace.CreateServerLifecycleService(
            processManager,
            workspace.CreatePortPreflightService(processManager),
            workspace.CreatePortProbeService(),
            workspace.CreatePortLeaseRegistry(),
            workspace.CreatePortRecoveryService());
        return new InstanceCardViewModel(metadata, processManager, lifecycleService, workspace.AppState, workspace.Registry, new PocketMC.Infrastructure.Instances.GeyserDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService()), new PocketMC.Infrastructure.Networking.SimpleVoiceChatDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService()));
    }

    private static InstanceTunnelOrchestrator CreateOrchestrator(
        PortReliabilityTestWorkspace workspace,
        PlayitApiClient apiClient,
        IVoxelPortSharing? voxelPort = null)
    {
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        PortProbeService probeService = workspace.CreatePortProbeService();
        PortLeaseRegistry leaseRegistry = workspace.CreatePortLeaseRegistry();
        return new InstanceTunnelOrchestrator(
            workspace.CreateTunnelService(apiClient, harness.Service),
            harness.Service,
            workspace.AppState,
            workspace.CreatePortPreflightService(),
            new PortFailureMessageService(),
            workspace.CreatePortRecoveryService(probeService, leaseRegistry),
            workspace.Registry,
            workspace.InstanceManager,
            new SilentDialogService(),
            new ImmediateDispatcher(),
            NullLogger<InstanceTunnelOrchestrator>.Instance,
            new PocketMC.Infrastructure.Networking.SimpleVoiceChatDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService()),
            voxelPort);
    }

    private static HttpResponseMessage JsonResponse(string body)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static string TunnelListJson(
        int port,
        string connectAddresses,
        string publicAllocations,
        bool enabled = true,
        string tunnelType = "minecraft-java")
    {
        return $$"""
        {
          "status": "success",
          "data": {
            "tunnels": [
              {
                "id": "tunnel",
                "name": "server",
                "tunnel_type": "{{tunnelType}}",
                "user_enabled": {{enabled.ToString().ToLowerInvariant()}},
                "connect_addresses": {{connectAddresses}},
                "public_allocations": {{publicAllocations}},
                "origin": { "type": "agent", "data": { "config": { "fields": [{ "name": "local_port", "value": "{{port}}" }] } } }
              }
            ]
          }
        }
        """;
    }

    private sealed class ImmediateDispatcher : IAppDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Func<Task> action) => action();
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class SilentDialogService : IDialogService
    {
        public Task<DialogResult> ShowDialogAsync(
            string title,
            string message,
            DialogType type = DialogType.Information,
            bool showCancel = false,
            string? primaryButtonText = null,
            string? secondaryButtonText = null,
            string? cancelButtonText = null,
            string? linkText = null,
            string? linkUrl = null)
        {
            return Task.FromResult(DialogResult.No);
        }

        public void ShowMessage(string title, string message, DialogType type = DialogType.Information)
        {
        }

        public Task<string?> OpenFolderDialogAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> OpenFileDialogAsync(string title, string filter = "All Files (*.*)|*.*") => Task.FromResult<string?>(null);
        public Task<(string? Username, string? Password)> PromptCredentialsAsync(string title, string message, bool askUsername, bool askPassword) => Task.FromResult<(string? Username, string? Password)>((null, null));
        public Task<string[]> OpenFilesDialogAsync(string title, string filter = "All Files (*.*)|*.*") => Task.FromResult(Array.Empty<string>());
        public Task ShowProgressDialogAsync(string title, string message, Func<IProgress<double>, Task> action) => action(new Progress<double>());
        public Task ShowProgressDialogAsync(string title, string message, Func<IProgress<ProgressDialogUpdate>, Task> action) => action(new Progress<ProgressDialogUpdate>());
    }
}




