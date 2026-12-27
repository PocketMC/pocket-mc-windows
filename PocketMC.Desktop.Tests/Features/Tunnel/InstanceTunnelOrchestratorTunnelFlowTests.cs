using PocketMC.Desktop.Tests.TestSupport.Fixtures;
using System.Net;
using Moq;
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
    public void NetherNetCardDoesNotShowAnUnavailableNumericAddressOrSkeleton()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Bedrock Test", serverType: "Bedrock (BDS)", minecraftVersion: "1.26.71");
        metadata.BedrockNetherNetEnabled = true;
        var vm = CreateCard(workspace, metadata);
        vm.TunnelAddress = "bedrock.example.com:19132";
        vm.IsTunnelResolving = true;
        Assert.False(vm.ShowBedrockNumericSkeleton);
        vm.NumericTunnelAddress = "192.0.2.1:26019";
        Assert.False(vm.HasNumericTunnelAddress);
        metadata.BedrockNetherNetEnabled = false;
        vm.UpdateFromMetadata(metadata);
        Assert.True(vm.HasNumericTunnelAddress);
    }

    [Theory]
    [InlineData("transport=nethernet")]
    [InlineData("")]
    public async Task BedrockTransportSetup_IsInformationalAndLinksToOfficialGuide(string transport)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Bedrock Test", serverType: "Bedrock", minecraftVersion: "1.26.71");
        workspace.WriteServerProperties(metadata.Id, "server-port=19132\n" + transport);
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        var dialogs = new Mock<IDialogService>();
        dialogs.Setup(d => d.ShowDialogAsync(It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<DialogType>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>())).ReturnsAsync(DialogResult.Ok);
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ => JsonResponse("""{"status":"success","data":{"tunnels":[]}}"""));
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient, dialogs.Object);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        // Starting and Online events can each resolve after the previous dialog is dismissed.
        await orchestrator.EnsureTunnelFlowAsync(vm);

        dialogs.Verify(d => d.ShowDialogAsync(It.IsAny<string>(),
            It.Is<string>(message => !message.Contains("https://") && message.Contains("local network")),
            DialogType.Information, false, It.IsAny<string>(), null, null,
            It.Is<string>(label => !string.IsNullOrWhiteSpace(label)),
            PocketMC.Infrastructure.Tunnel.BedrockTunnelCompatibility.SetupGuide), Times.Once);
        dialogs.Verify(d => d.ShowMessage(It.IsAny<string>(), It.IsAny<string>(), DialogType.Warning), Times.Never);
        Assert.False(vm.HasTunnelAddress);
        Assert.False(vm.IsTunnelResolving);
        // Changed transport evidence should produce a fresh notice, not suppress it forever.
        string changedTransport = string.IsNullOrEmpty(transport) ? "transport=nethernet" : "";
        workspace.WriteServerProperties(metadata.Id, "server-port=19132\n" + changedTransport);
        await orchestrator.EnsureTunnelFlowAsync(vm);
        dialogs.Verify(d => d.ShowDialogAsync(It.IsAny<string>(), It.IsAny<string>(),
            DialogType.Information, false, It.IsAny<string>(), null, null, It.IsAny<string>(),
            PocketMC.Infrastructure.Tunnel.BedrockTunnelCompatibility.SetupGuide), Times.Exactly(2));
    }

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
    public async Task EnsureTunnelFlowAsync_WhenAutoCreateDisabledAndNoTunnelExists_NeverCallsCreateTunnel()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Manual Tunnel", serverType: "Paper");
        metadata.AutoCreatePlayitTunnel = false;
        workspace.InstanceManager.SaveMetadata(metadata, workspace.GetInstancePath(metadata.Id));
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
                return JsonResponse("""{"status":"success","data":{"id":"unexpected"}}""");
            }

            return JsonResponse("""{"status":"success","data":{"tunnels":[]}}""");
        });
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.False(createCalled);
        Assert.False(vm.HasTunnelAddress);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenAutoCreateDisabledAndCustomAddressSet_AppliesCustomAddressWithoutCreate()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Custom Domain", serverType: "Paper");
        metadata.AutoCreatePlayitTunnel = false;
        metadata.CustomTunnelAddress = "play.squidcustom.gg:25565";
        workspace.InstanceManager.SaveMetadata(metadata, workspace.GetInstancePath(metadata.Id));
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        bool anyApiCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
        {
            anyApiCalled = true;
            return JsonResponse("""{"status":"success","data":{"tunnels":[]}}""");
        });
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.False(anyApiCalled);
        Assert.Equal("play.squidcustom.gg:25565", vm.TunnelAddress);
        Assert.Equal("play.squidcustom.gg:25565", workspace.AppState.GetTunnelAddress(metadata.Id));
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenAutoCreateDisabledAndExistingPortTunnelExists_ResolvesExistingTunnelWithoutCreate()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Existing Port Tunnel", serverType: "Paper");
        metadata.AutoCreatePlayitTunnel = false;
        workspace.InstanceManager.SaveMetadata(metadata, workspace.GetInstancePath(metadata.Id));
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
                return JsonResponse("""{"status":"success","data":{"id":"unexpected"}}""");
            }

            return JsonResponse(TunnelListJson(
                port: 25565,
                connectAddresses: """[{ "type": "domain", "value": { "hostname": "existing.playit.gg", "port": 25565 } }]""",
                publicAllocations: "[]"));
        });
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.False(createCalled);
        Assert.Equal("existing.playit.gg:25565", vm.TunnelAddress);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureTunnelFlowAsync_WhenAutoCreateDisabledAndAgentStopped_DoesNotStartAgentOrCreateTunnel()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Agent Offline Manual", serverType: "Paper");
        metadata.AutoCreatePlayitTunnel = false;
        workspace.InstanceManager.SaveMetadata(metadata, workspace.GetInstancePath(metadata.Id));
        workspace.WriteServerProperties(metadata.Id, "server-port=25565");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        bool anyApiCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
        {
            anyApiCalled = true;
            return JsonResponse("""{"status":"success","data":{"tunnels":[]}}""");
        });

        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        PortProbeService probeService = workspace.CreatePortProbeService();
        PortLeaseRegistry leaseRegistry = workspace.CreatePortLeaseRegistry();
        var orchestrator = new InstanceTunnelOrchestrator(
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
            new PocketMC.Infrastructure.Networking.SimpleVoiceChatDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService()));
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        await orchestrator.EnsureTunnelFlowAsync(vm);

        Assert.False(harness.Service.IsRunning);
        Assert.False(anyApiCalled);
        Assert.False(vm.IsTunnelResolving);
    }

    [Fact]
    public async Task EnsureSimpleVoiceChatBeforeStartAsync_WhenAutoCreateDisabled_DoesNotCreateTunnelOrPrompt()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata metadata = workspace.CreateInstance("Voice Disabled", serverType: "Fabric");
        metadata.AutoCreatePlayitTunnel = false;
        workspace.InstanceManager.SaveMetadata(metadata, workspace.GetInstancePath(metadata.Id));
        workspace.WriteFile(metadata.Id, Path.Combine("mods", "voicechat-2.5.0.jar"), "jar");
        workspace.WritePlayitSecret();
        workspace.EnsurePlayitBinaryExists();
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
            }

            return JsonResponse("""{"status":"success","data":{"tunnels":[]}}""");
        });
        InstanceTunnelOrchestrator orchestrator = CreateOrchestrator(workspace, apiClient);
        InstanceCardViewModel vm = CreateCard(workspace, metadata);

        bool shouldStart = await orchestrator.EnsureSimpleVoiceChatBeforeStartAsync(vm);

        Assert.True(shouldStart);
        Assert.False(createCalled);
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
        PlayitApiClient apiClient, IDialogService? dialogService = null)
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
            dialogService ?? new SilentDialogService(),
            new ImmediateDispatcher(),
            NullLogger<InstanceTunnelOrchestrator>.Instance,
            new PocketMC.Infrastructure.Networking.SimpleVoiceChatDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService()));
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




