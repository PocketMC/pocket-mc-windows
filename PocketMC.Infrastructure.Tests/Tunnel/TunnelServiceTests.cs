using PocketMC.Infrastructure.Tunnel;
using PocketMC.Infrastructure.Tests.TestSupport.Fixtures;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Domain.Models;
using System.Net;
using System.Text.Json;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public sealed class TunnelServiceTests
{
    [Theory]
    [InlineData("transport=nethernet")]
    [InlineData("# transport=raknet\nserver-port=19132")]
    [InlineData("transport=unrecognized")]
    public async Task ResolveTunnelAsync_WhenBdsTransportIsNotConfirmedRakNet_DoesNotContactPlayit(string properties)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        string propertiesFile = Path.Combine(workspace.RootPath, "server.properties");
        File.WriteAllText(propertiesFile, properties.Replace("\n", Environment.NewLine));
        string original = File.ReadAllText(propertiesFile);
        int calls = 0;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);
        var request = new PortCheckRequest(19132, PortProtocol.Udp,
            instancePath: workspace.RootPath, bindingRole: PortBindingRole.BedrockServer,
            engine: PortEngine.BedrockDedicated);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(request);
        Assert.Equal(0, calls);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.Contains("Bedrock Online Play (Beta)", result.ErrorMessage);
        Assert.Equal(original, File.ReadAllText(propertiesFile));
        TunnelResolutionResult polling = await service.PollForNewTunnelResultAsync(request, CancellationToken.None);
        Assert.Equal(PortFailureCode.IncompatibleBedrockTransport, polling.FailureCode);
        Assert.Equal(0, calls);
    }
    [Theory]
    [InlineData("transport=raknet", PortEngine.BedrockDedicated, PortBindingRole.BedrockServer)]
    [InlineData("transport=nethernet", PortEngine.PocketMine, PortBindingRole.PocketMineServer)]
    [InlineData("transport=nethernet", PortEngine.Geyser, PortBindingRole.GeyserBedrock)]
    public async Task ResolveTunnelAsync_WhenRakNetOrOtherEngine_UsesExistingPlayitFlow(
        string properties, PortEngine engine, PortBindingRole role)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), properties);
        int calls = 0;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);
        var request = new PortCheckRequest(19132, PortProtocol.Udp,
            instancePath: workspace.RootPath, bindingRole: role, engine: engine);
        TunnelResolutionResult result = await service.ResolveTunnelAsync(request);
        Assert.True(calls > 0);
        Assert.Equal(PortFailureCode.PlayitTokenInvalid, result.FailureCode);
    }

    [Fact]
    public void FindTunnelForRequest_WhenBds_IgnoresNetherNetTunnelType()
    {
        var request = new PortCheckRequest(19132, PortProtocol.Udp,
            bindingRole: PortBindingRole.BedrockServer, engine: PortEngine.BedrockDedicated);
        TunnelData[] tunnels =
        [
            new() { Port = 19132, Protocol = PortProtocol.Udp, TunnelType = "nethernet-with-signaling", PublicAddress = "nethernet.example.com" },
            new() { Port = 19132, Protocol = PortProtocol.Udp, TunnelType = "minecraft-bedrock", PublicAddress = "raknet.example.com" }
        ];
        Assert.Equal("raknet.example.com", PlayitApiClient.FindTunnelForRequest(tunnels, request)?.PublicAddress);
    }
    [Fact]
    public void PrepareNetherNetConfiguration_BacksUpAndPreservesAuthenticationAndOtherSettings()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        string file = Path.Combine(workspace.RootPath, "server.properties");
        string original = "# settings\nserver-port=19132\nserver-udp-ports=19133\ntransport=raknet\nonline-mode=true\nallow-list=true\nlevel-name=world\n";
        File.WriteAllText(file, original);
        string backup = BedrockTunnelCompatibility.PrepareNetherNetConfiguration(workspace.RootPath, 19132);
        Assert.Equal(original, File.ReadAllText(backup));
        Assert.Null(BedrockTunnelCompatibility.GetNetherNetWarning(workspace.RootPath, 19132));
        Assert.Contains("online-mode=true", File.ReadAllText(file));
        Assert.Contains("allow-list=true", File.ReadAllText(file));
        Assert.Contains("level-name=world", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("server-port=19132\ntransport=raknet\nonline-mode=true")]
    [InlineData("server-port=19132\nserver-udp-ports=19132\ntransport=unknown\nonline-mode=true")]
    [InlineData("server-port=19133\nserver-udp-ports=19133\ntransport=nethernet\nonline-mode=true")]
    [InlineData("server-port=19132\nserver-udp-ports=19132\ntransport=nethernet\nonline-mode=false")]
    public void PrepareNetherNetConfiguration_RejectsUnprovenOrMismatchedConfig(string original)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        string file = Path.Combine(workspace.RootPath, "server.properties");
        File.WriteAllText(file, original);
        Assert.Throws<InvalidOperationException>(() => BedrockTunnelCompatibility.PrepareNetherNetConfiguration(workspace.RootPath, 19132));
        Assert.Equal(original, File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(workspace.RootPath, "*.bak"));
    }

    [Theory]
    [InlineData("1.26.60.0")]
    [InlineData("1.26.70.0")]
    [InlineData("1.26.71.1")]
    public void PrepareNetherNetConfiguration_AcceptsVerifiedModernBinaryWithoutOptionalKeys(string installedVersion)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        string file = Path.Combine(workspace.RootPath, "server.properties");
        const string original = "# existing BDS configuration\nserver-port=19132\nonline-mode=true\nallow-list=true\nlevel-name=world\n";
        File.WriteAllText(file, original);
        string backup = BedrockTunnelCompatibility.PrepareNetherNetConfiguration(workspace.RootPath, 19132, Version.Parse(installedVersion));
        Assert.Equal(original, File.ReadAllText(backup));
        Assert.Null(BedrockTunnelCompatibility.GetNetherNetWarning(workspace.RootPath, 19132));
        Assert.Contains("transport=nethernet", File.ReadAllText(file));
        Assert.Contains("server-udp-ports=19132", File.ReadAllText(file));
        Assert.Contains("online-mode=true", File.ReadAllText(file));
        Assert.Contains("allow-list=true", File.ReadAllText(file));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1.26.59.0")]
    [InlineData("1.21.100.0")]
    [InlineData("0.0.0.0")]
    public void PrepareNetherNetConfiguration_StillRejectsUnknownOrOlderBinaryWithoutOptionalKeys(string? installedVersion)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        string file = Path.Combine(workspace.RootPath, "server.properties");
        const string original = "server-port=19132\nonline-mode=true\n";
        File.WriteAllText(file, original);
        Version? version = installedVersion is null ? null : Version.Parse(installedVersion);
        Assert.Throws<InvalidOperationException>(() => BedrockTunnelCompatibility.PrepareNetherNetConfiguration(workspace.RootPath, 19132, version));
        Assert.Equal(original, File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(workspace.RootPath, "*.bak"));
    }

    [Fact]
    public void PrepareNetherNetConfiguration_ModernBinaryDoesNotPermitOfflineAuthentication()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        string file = Path.Combine(workspace.RootPath, "server.properties");
        const string original = "server-port=19132\nonline-mode=false\n";
        File.WriteAllText(file, original);
        Assert.Throws<InvalidOperationException>(() => BedrockTunnelCompatibility.PrepareNetherNetConfiguration(workspace.RootPath, 19132, new Version(1,26,71,1)));
        Assert.Equal(original, File.ReadAllText(file));
        Assert.Empty(Directory.GetFiles(workspace.RootPath, "*.bak"));
    }

    [Fact]
    public void FindTunnelForRequest_NetherNetOnlyAcceptsCurrentEnabledLoopbackAgent()
    {
        var request = new PortCheckRequest(19132, PortProtocol.TcpAndUdp,
            engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true);
        TunnelData Candidate(string id, string type, string agent, bool enabled, string ip) => new()
        {
            Id = id, Port = 19132, Protocol = PortProtocol.TcpAndUdp,
            TunnelType = type, AgentId = agent, IsEnabled = enabled, HasAgentOrigin = true,
            LocalIp = ip, PublicAddress = "nethernet.example.com"
        };
        var candidates = new[] {
            Candidate("legacy", "minecraft-bedrock", "ours", true, "127.0.0.1"),
            Candidate("geyser", "nethernet", "ours", true, "127.0.0.1"),
            Candidate("foreign", "nethernet-with-signaling", "other", true, "127.0.0.1"),
            Candidate("disabled", "nethernet-with-signaling", "ours", false, "127.0.0.1"),
            Candidate("nonlocal", "nethernet-with-signaling", "ours", true, "192.0.2.10"),
            Candidate("right", "nethernet-with-signaling", "ours", true, "127.0.0.1")
        };
        Assert.Equal("right", PlayitApiClient.FindTunnelForRequest(candidates, request, "ours")?.Id);
        Assert.Null(PlayitApiClient.FindTunnelForRequest(candidates, request));
        Assert.Null(PlayitApiClient.FindTunnelForRequest(candidates.Take(5), request, "ours"));
    }

    [Fact]
    public void FindTunnelForRequest_DoesNotBorrowAnotherInstancesNetherNetTunnel()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var request = new PortCheckRequest(19132, PortProtocol.TcpAndUdp, instanceId: owner,
            engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true);
        TunnelData Candidate(Guid id, int port) => new()
        {
            Id = id.ToString(), Name = $"pocketmc-{id:N}-nethernet", Port = port,
            TunnelType = "nethernet-with-signaling", AgentId = "ours", IsEnabled = true,
            HasAgentOrigin = true, LocalIp = "127.0.0.1", PublicAddress = "bedrock.example.com:19132"
        };
        Assert.Null(PlayitApiClient.FindTunnelForRequest(new[] { Candidate(other, 19132), Candidate(owner, 19133) }, request, "ours"));
        Assert.Equal(owner.ToString(), PlayitApiClient.FindTunnelForRequest(new[] { Candidate(other, 19132), Candidate(owner, 19132) }, request, "ours")?.Id);
        Assert.Null(PlayitApiClient.FindTunnelForRequest(new[] { Candidate(owner, 19132), Candidate(owner, 19133) }, request, "ours"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolveTunnelAsync_SecondServerGetsOwnTunnelWithoutChangingFirst(bool allowCreate)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), "server-port=19132\nserver-udp-ports=19132\ntransport=nethernet\nonline-mode=true\n");
        workspace.AppState.Settings.PlayitPartnerConnection = new PlayitPartnerConnection { AgentSecretKey = "dummy-test-key", AgentId = "our-agent" };
        Guid firstOwner = Guid.NewGuid(), secondOwner = Guid.NewGuid();
        string firstId = Guid.NewGuid().ToString(), secondId = Guid.NewGuid().ToString();
        int createCalls = 0;
        var client = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/tunnels/create")
            {
                createCalls++;
                Assert.True(allowCreate);
                using var payload = JsonDocument.Parse(req.Content!.ReadAsStream());
                Assert.Equal($"pocketmc-{secondOwner:N}-nethernet", payload.RootElement.GetProperty("name").GetString());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { status = "success", data = new { id = secondId } })) };
            }
            Assert.Equal("/v1/tunnels/list", req.RequestUri.AbsolutePath);
            object MakeTunnel(Guid owner, string id, string host) => new
            {
                id, name = $"pocketmc-{owner:N}-nethernet", tunnel_type = "nethernet-with-signaling", user_enabled = true,
                connect_addresses = new[] { new { type = "domain", value = host } },
                origin = new { type = "agent", details = new { agent_id = "our-agent", config_data = new { fields = new[] {
                    new { name = "local_ip", value = "127.0.0.1" }, new { name = "local_port", value = "19132" }
                } } } }
            };
            var tunnels = new List<object> { MakeTunnel(firstOwner, firstId, "first.example.com") };
            if (createCalls > 0) tunnels.Add(MakeTunnel(secondOwner, secondId, "second.example.com"));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { status = "success", data = new { tunnels } })) };
        });
        var harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        var service = workspace.CreateTunnelService(client, harness.Service);
        var request = new PortCheckRequest(19132, PortProtocol.TcpAndUdp, instanceId: secondOwner,
            instancePath: workspace.RootPath, engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true);
        var result = await service.ResolveTunnelAsync(request, allowCreate);
        if (allowCreate)
        {
            Assert.Equal(TunnelResolutionResult.TunnelStatus.AutoCreated, result.Status);
            Assert.Equal(secondId, result.TunnelId);
            Assert.Equal("second.example.com:19132", result.PublicAddress);
            Assert.Equal(1, createCalls);
        }
        else
        {
            Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
            Assert.Null(result.PublicAddress);
            Assert.Equal(0, createCalls);
        }
    }

    [Fact]
    public async Task ResolveTunnelAsync_RebindsOnlyOwnedNetherNetAfterLocalPortChanges()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), "server-port=19133\nserver-udp-ports=19133\ntransport=nethernet\nonline-mode=true\n");
        workspace.AppState.Settings.PlayitPartnerConnection = new PlayitPartnerConnection { AgentSecretKey = "dummy-test-key", AgentId = "our-agent" };
        Guid owner = Guid.NewGuid();
        string ownedId = Guid.NewGuid().ToString();
        string ownedName = $"pocketmc-{owner:N}-nethernet";
        int port = 19132, updates = 0;
        var client = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/tunnels/config")
            {
                updates++;
                using var payload = JsonDocument.Parse(req.Content!.ReadAsStream());
                Assert.Equal(ownedId, payload.RootElement.GetProperty("tunnel_id").GetString());
                Assert.Equal(JsonValueKind.Null, payload.RootElement.GetProperty("new_agent_id").ValueKind);
                var fields = payload.RootElement.GetProperty("new_config").GetProperty("fields").EnumerateArray()
                    .ToDictionary(x => x.GetProperty("name").GetString()!, x => x.GetProperty("value").GetString());
                Assert.Equal("19133", fields["local_port"]);
                Assert.Equal("127.0.0.1", fields["local_ip"]);
                Assert.Equal("true", fields["route_udp_to_outgoing_ip4"]);
                port = 19133;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"success"}""") };
            }
            Assert.Equal("/v1/tunnels/list", req.RequestUri.AbsolutePath);
            var body = JsonSerializer.Serialize(new { status = "success", data = new { tunnels = new[] {
                new { id = ownedId, name = ownedName, tunnel_type = "nethernet-with-signaling", user_enabled = true,
                    connect_addresses = new[] { new { type = "domain", value = "owned.example.com:26019" } },
                    origin = new { type = "agent", details = new { agent_id = "our-agent", config_data = new { fields = new[] {
                        new { name = "local_ip", value = "127.0.0.1" }, new { name = "local_port", value = port.ToString() },
                        new { name = "route_udp_to_outgoing_ip4", value = "true" }
                    } } } } }
            } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        });
        var harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        var service = workspace.CreateTunnelService(client, harness.Service);
        var request = new PortCheckRequest(19133, PortProtocol.TcpAndUdp, instanceId: owner,
            instancePath: workspace.RootPath, engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true);
        var result = await service.ResolveTunnelAsync(request);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Found, result.Status);
        Assert.Equal(ownedId, result.TunnelId);
        Assert.Equal("owned.example.com:19132", result.PublicAddress);
        Assert.Equal(1, updates);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Found, (await service.ResolveTunnelAsync(request)).Status);
        Assert.Equal(1, updates);
    }

    [Fact]
    public async Task ResolveTunnelAsync_NetherNetUsesVerifiedApiPayloadAndExactCreatedId()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), "server-port=19132\nserver-udp-ports=19132\ntransport=nethernet\nonline-mode=true\n");
        workspace.AppState.Settings.PlayitPartnerConnection = new PlayitPartnerConnection { AgentSecretKey = "dummy-test-key", AgentId = "our-agent" };
        bool created = false;
        int createCalls = 0;
        PlayitApiClient client = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/tunnels/create")
            {
                createCalls++;
                using var payload = JsonDocument.Parse(req.Content!.ReadAsStream());
                Assert.Equal("nethernet-with-signaling", payload.RootElement.GetProperty("protocol").GetProperty("details").GetString());
                Assert.Equal("global", payload.RootElement.GetProperty("endpoint").GetProperty("details").GetProperty("region").GetString());
                Assert.True(payload.RootElement.GetProperty("enabled").GetBoolean());
                var origin = payload.RootElement.GetProperty("origin").GetProperty("data");
                Assert.Equal("our-agent", origin.GetProperty("agent_id").GetString());
                var fields = origin.GetProperty("config").GetProperty("fields").EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!, x => x.GetProperty("value").GetString());
                Assert.Equal("19132", fields["local_port"]);
                Assert.Equal("127.0.0.1", fields["local_ip"]);
                created = true;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"success","data":{"id":"created"}}""") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(created
                ? """{"status":"success","data":{"tunnels":[{"id":"created","tunnel_type":"nethernet-with-signaling","user_enabled":true,"connect_addresses":[{"type":"domain","value":{"address":"bedrock.example.com:19132"}}],"origin":{"type":"agent","details":{"agent_id":"our-agent","config_data":{"fields":[{"name":"local_ip","value":"127.0.0.1"},{"name":"local_port","value":"19132"}]}}}}]}}"""
                : """{"status":"success","data":{"tunnels":[]}}""") };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(client, harness.Service);
        var request = new PortCheckRequest(19132, PortProtocol.TcpAndUdp, instancePath: workspace.RootPath,
            engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true);
        var result = await service.ResolveTunnelAsync(request);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.AutoCreated, result.Status);
        Assert.Equal("created", result.TunnelId);
        Assert.Equal(1, createCalls);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Found, (await service.ResolveTunnelAsync(request)).Status);
        Assert.Equal(1, createCalls);
    }

    [Theory]
    [InlineData("server-port=19132\nserver-udp-ports=19133\ntransport=nethernet\nonline-mode=true")]
    [InlineData("server-port=19132\nserver-udp-ports=19132\ntransport=nethernet\nonline-mode=false")]
    public async Task ResolveTunnelAsync_InvalidNetherNetConfigurationDoesNotSubmit(string settings)
    {
        using var workspace = new PortReliabilityTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), settings);
        int calls = 0;
        PlayitApiClient client = workspace.CreatePlayitApiClient(_ => {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        var harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        var result = await workspace.CreateTunnelService(client, harness.Service).ResolveTunnelAsync(
            new PortCheckRequest(19132, PortProtocol.TcpAndUdp, instancePath: workspace.RootPath,
                engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true));
        Assert.Equal(PortFailureCode.IncompatibleBedrockTransport, result.FailureCode);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ResolveTunnelAsync_NetherNetDisabledTunnelNeverCreatesDuplicateOrEnables()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), "server-port=19132\nserver-udp-ports=19132\ntransport=nethernet\nonline-mode=true\n");
        workspace.AppState.Settings.PlayitPartnerConnection = new PlayitPartnerConnection { AgentSecretKey = "dummy-key", AgentId = "our-agent" };
        int mutations = 0;
        PlayitApiClient client = workspace.CreatePlayitApiClient(req => {
            if (req.RequestUri!.AbsolutePath != "/v1/tunnels/list") mutations++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"status":"success","data":{"tunnels":[{"id":"disabled","tunnel_type":"nethernet-with-signaling","user_enabled":false,"origin":{"type":"agent","details":{"agent_id":"our-agent","config_data":{"fields":[{"name":"local_ip","value":"127.0.0.1"},{"name":"local_port","value":"19132"}]}}}}]}}""") };
        });
        var harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        var result = await workspace.CreateTunnelService(client, harness.Service).ResolveTunnelAsync(
            new PortCheckRequest(19132, PortProtocol.TcpAndUdp, instancePath: workspace.RootPath,
                engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true));
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.Equal(0, mutations);
    }

    [Fact]
    public async Task ResolveTunnelAsync_NetherNetDoesNotRetryAnAmbiguousCreation()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.RootPath, "server.properties"), "server-port=19132\nserver-udp-ports=19132\ntransport=nethernet\nonline-mode=true");
        workspace.AppState.Settings.PlayitPartnerConnection = new PlayitPartnerConnection { AgentSecretKey = "dummy-test-key", AgentId = "our-agent" };
        int createCalls = 0;
        PlayitApiClient client = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/tunnels/create")
            {
                createCalls++;
                return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"success","data":{"tunnels":[]}}""") };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(client, harness.Service);
        var request = new PortCheckRequest(19132, PortProtocol.TcpAndUdp, instancePath: workspace.RootPath,
            engine: PortEngine.BedrockDedicated, useBedrockNetherNet: true);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, (await service.ResolveTunnelAsync(request)).Status);
        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, (await service.ResolveTunnelAsync(request)).Status);
        Assert.Equal(1, createCalls);
    }

    [Fact]
    public async Task ResolveTunnelAsync_WhenAgentIsOffline_ReturnsPlayitAgentOffline()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient();
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(new PortCheckRequest(
            25565,
            PortProtocol.Tcp,
            PortIpMode.IPv4,
            displayName: "Java server"));
        PortCheckResult? portResult = result.ToPortCheckResult(new PortCheckRequest(25565));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.AgentOffline, result.Status);
        Assert.Equal(PortFailureCode.PlayitAgentOffline, result.FailureCode);
        Assert.NotNull(portResult);
        Assert.Equal(PortFailureCode.PlayitAgentOffline, portResult.FailureCode);
    }

    [Fact]
    public async Task ResolveTunnelAsync_WhenTokenIsInvalid_ReturnsStructuredPlayitFailure()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
            new HttpResponseMessage(HttpStatusCode.Unauthorized));
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(new PortCheckRequest(
            25565,
            PortProtocol.Tcp,
            PortIpMode.IPv4,
            displayName: "Java server"));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.True(result.IsTokenInvalid);
        Assert.Equal(PortFailureCode.PlayitTokenInvalid, result.FailureCode);
    }

    [Fact]
    public async Task ResolveTunnelAsync_WhenNoSecretIsAvailable_ReturnsClaimRequired()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient();
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(new PortCheckRequest(
            19132,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            displayName: "Bedrock server"));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.True(result.RequiresClaim);
        Assert.Equal(PortFailureCode.PlayitClaimRequired, result.FailureCode);
    }

    [Fact]
    public async Task ResolveTunnelAsync_WhenTunnelLimitIsReached_ReturnsTunnelLimitFailure()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """
                        {
                          "status": "fail",
                          "data": "RequiresPlayitPremium"
                        }
                        """)
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "status": "success",
                      "data": {
                        "tunnels": [
                          {
                            "id": "1",
                            "name": "a",
                            "tunnel_type": "minecraft-java",
                            "connect_addresses": [{ "type": "domain", "value": { "address": "a.example.com:1" } }],
                            "public_allocations": [{ "type": "PortAllocation", "details": { "ip": "10.0.0.1", "port": 1 } }],
                            "origin": { "type": "agent", "details": { "config_data": { "fields": [{ "name": "local_port", "value": "25565" }] } } }
                          },
                          {
                            "id": "2",
                            "name": "b",
                            "tunnel_type": "minecraft-bedrock",
                            "connect_addresses": [{ "type": "domain", "value": { "address": "b.example.com:2" } }],
                            "public_allocations": [{ "type": "PortAllocation", "details": { "ip": "10.0.0.2", "port": 2 } }],
                            "origin": { "type": "agent", "details": { "config_data": { "fields": [{ "name": "local_port", "value": "19132" }] } } }
                          },
                          {
                            "id": "3",
                            "name": "c",
                            "tunnel_type": "tcp",
                            "connect_addresses": [{ "type": "domain", "value": { "address": "c.example.com:3" } }],
                            "public_allocations": [{ "type": "PortAllocation", "details": { "ip": "10.0.0.3", "port": 3 } }],
                            "origin": { "type": "agent", "details": { "config_data": { "fields": [{ "name": "local_port", "value": "25566" }] } } }
                          },
                          {
                            "id": "4",
                            "name": "d",
                            "tunnel_type": "udp",
                            "connect_addresses": [{ "type": "domain", "value": { "address": "d.example.com:4" } }],
                            "public_allocations": [{ "type": "PortAllocation", "details": { "ip": "10.0.0.4", "port": 4 } }],
                            "origin": { "type": "agent", "details": { "config_data": { "fields": [{ "name": "local_port", "value": "19133" }] } } }
                          }
                        ]
                      }
                    }
                    """)
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(new PortCheckRequest(
            25570,
            PortProtocol.Tcp,
            PortIpMode.IPv4,
            displayName: "Java server"));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.LimitReached, result.Status);
        Assert.Equal(PortFailureCode.TunnelLimitReached, result.FailureCode);
        Assert.Equal(4, result.ExistingTunnels.Count);
    }

    [Fact]
    public async Task PollForNewTunnelResultAsync_WhenItTimesOut_ReturnsPublicReachabilityFailure()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient();
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.PollForNewTunnelResultAsync(
            new PortCheckRequest(19140, PortProtocol.Udp, PortIpMode.IPv4, displayName: "Geyser Bedrock"),
            CancellationToken.None,
            timeout: TimeSpan.Zero);

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.Equal(PortFailureCode.PublicReachabilityFailure, result.FailureCode);
    }

    [Fact]
    public async Task ResolveTunnelAsync_ForSimpleVoiceChat_CreatesNativePlayitPayload()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        string? createPayload = null;
        int listCalls = 0;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                using var reader = new StreamReader(req.Content!.ReadAsStream());
                createPayload = reader.ReadToEnd();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"status":"success","data":{"id":"voice"}}""")
                };
            }

            listCalls++;
            if (listCalls == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"status":"success","data":{"tunnels":[]}}""")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "status": "success",
                      "data": {
                        "tunnels": [
                          {
                            "id": "voice",
                            "name": "voice",
                            "tunnel_type": "mc-simple-voice-chat",
                            "connect_addresses": [{ "type": "domain", "value": { "address": "voice.example.com:30000" } }],
                            "public_allocations": [{ "type": "PortAllocation", "details": { "ip": "10.0.0.5", "port": 30000 } }],
                            "origin": { "type": "agent", "details": { "config_data": { "fields": [{ "name": "local_port", "value": "24454" }] } } }
                          }
                        ]
                      }
                    }
                    """)
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.AutoCreated, result.Status);
        Assert.NotNull(createPayload);
        using JsonDocument doc = JsonDocument.Parse(createPayload!);
        JsonElement root = doc.RootElement;
        JsonElement protocol = root.GetProperty("protocol");
        Assert.Equal("tunnel-type", protocol.GetProperty("type").GetString());
        Assert.Equal("mc-simple-voice-chat", protocol.GetProperty("details").GetString());
        Assert.DoesNotContain("raw-ports", createPayload);
        Assert.DoesNotContain("minecraft-bedrock", createPayload);
    }

    [Fact]
    public async Task ResolveTunnelAsync_ForSimpleVoiceChat_DoesNotCreateMinecraftBedrockOrRawUdpTunnel()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        string? createPayload = null;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                using var reader = new StreamReader(req.Content!.ReadAsStream());
                createPayload = reader.ReadToEnd();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"status":"fail","data":"RequiresPlayitPremium"}""")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"success","data":{"tunnels":[]}}""")
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        await service.ResolveTunnelAsync(new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat));

        Assert.NotNull(createPayload);
        Assert.DoesNotContain("minecraft-bedrock", createPayload);
        Assert.DoesNotContain("raw-ports", createPayload);
        Assert.Contains("mc-simple-voice-chat", createPayload);
    }

    [Fact]
    public async Task ResolveTunnelAsync_ForSimpleVoiceChat_ReusesExistingNativeTunnel()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "status": "success",
                      "data": {
                        "tunnels": [
                          {
                            "id": "voice",
                            "name": "voice",
                            "tunnel_type": "mc-simple-voice-chat",
                            "user_enabled": true,
                            "connect_addresses": [{ "type": "domain", "value": { "address": "voice.example.com:30000" } }],
                            "public_allocations": [{ "type": "PortAllocation", "details": { "ip": "10.0.0.5", "port": 30000 } }],
                            "origin": { "type": "agent", "details": { "agent_id": "test-agent", "config_data": { "fields": [{ "name": "local_port", "value": "24454" }] } } }
                          }
                        ]
                      }
                    }
                    """)
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Found, result.Status);
        Assert.Equal("voice.example.com:30000", result.PublicAddress);
        Assert.False(createCalled);
    }

    [Fact]
    public void FindTunnelForRequest_DoesNotMistakeJavaOrBedrockTunnelForSimpleVoiceChat()
    {
        var request = new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat);
        var tunnels = new List<TunnelData>
        {
            new() { Id = "java", Port = 24454, PublicAddress = "java.example.com", Protocol = PortProtocol.Tcp, TunnelType = "minecraft-java", IsEnabled = true },
            new() { Id = "bedrock", Port = 24454, PublicAddress = "bedrock.example.com", Protocol = PortProtocol.Udp, TunnelType = "minecraft-bedrock", IsEnabled = true }
        };

        TunnelData? match = PlayitApiClient.FindTunnelForRequest(tunnels, request);

        Assert.Null(match);
    }

    [Fact]
    public void FindTunnelForRequest_SimpleVoiceChatWrongPortIsNotReused()
    {
        var request = new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat);
        var tunnels = new List<TunnelData>
        {
            new() { Id = "voice", Port = 24455, PublicAddress = "voice.example.com", Protocol = PortProtocol.Udp, TunnelType = "mc-simple-voice-chat", IsEnabled = true }
        };

        TunnelData? match = PlayitApiClient.FindTunnelForRequest(tunnels, request);

        Assert.Null(match);
    }

    [Fact]
    public void FindTunnelForRequest_SimpleVoiceChatDisabledTunnelIsNotReused()
    {
        var request = new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat);
        var tunnels = new List<TunnelData>
        {
            new() { Id = "voice", Port = 24454, PublicAddress = "voice.example.com", Protocol = PortProtocol.Udp, TunnelType = "mc-simple-voice-chat", IsEnabled = false }
        };

        TunnelData? match = PlayitApiClient.FindTunnelForRequest(tunnels, request);

        Assert.Null(match);
    }

    [Fact]
    public void FindTunnelForRequest_SimpleVoiceChatPendingAllocationIsNotReused()
    {
        var request = new PortCheckRequest(
            24454,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat);
        var tunnels = new List<TunnelData>
        {
            new() { Id = "voice", Port = 24454, PublicAddress = "", Protocol = PortProtocol.Udp, TunnelType = "mc-simple-voice-chat", IsEnabled = true }
        };

        TunnelData? match = PlayitApiClient.FindTunnelForRequest(tunnels, request);

        Assert.Null(match);
    }

    [Fact]
    public async Task ResolveTunnelAsync_ForSimpleVoiceChat_DisabledExistingTunnelIsReportedNotDuplicated()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(VoiceTunnelJson("voice", 24454, enabled: false, publicAddress: "voice.example.com:30000"))
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(SimpleVoiceChatRequest(24454));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.Contains("disabled", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(createCalled);
    }

    [Fact]
    public async Task ResolveTunnelAsync_ForSimpleVoiceChat_PendingAllocationIsPolledNotDuplicated()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        int listCalls = 0;
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
            }

            listCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(listCalls < 3
                    ? VoiceTunnelJson("voice", 24454, enabled: true, publicAddress: "")
                    : VoiceTunnelJson("voice", 24454, enabled: true, publicAddress: "voice.example.com:30000"))
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(SimpleVoiceChatRequest(24454));

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Found, result.Status);
        Assert.Equal("voice.example.com:30000", result.PublicAddress);
        Assert.True(listCalls >= 3);
        Assert.False(createCalled);
    }

    [Fact]
    public async Task ResolveTunnelAsync_ForSimpleVoiceChat_WrongPortIsReportedClearlyBeforeCreation()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        bool createCalled = false;
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(req =>
        {
            if (req.RequestUri?.AbsolutePath.Contains("tunnels/create") == true)
            {
                createCalled = true;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(VoiceTunnelJson("voice", 24455, enabled: true, publicAddress: "voice.example.com:30000"))
            };
        });
        PlayitAgentHarness harness = workspace.CreatePlayitAgentHarness();
        harness.StateMachine.TransitionTo(PlayitAgentState.Connected);
        TunnelService service = workspace.CreateTunnelService(apiClient, harness.Service);

        TunnelResolutionResult result = await service.ResolveTunnelAsync(SimpleVoiceChatRequest(24454), allowAutoCreate: false);

        Assert.Equal(TunnelResolutionResult.TunnelStatus.Error, result.Status);
        Assert.Contains("24455", result.ErrorMessage);
        Assert.Contains("24454", result.ErrorMessage);
        Assert.False(createCalled);
    }

    [Fact]
    public async Task GetTunnelsAsync_UnknownTunnelTypesDoNotCrashDeserialization()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        workspace.WritePlayitSecret();
        PlayitApiClient apiClient = workspace.CreatePlayitApiClient(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "status": "success",
                      "data": {
                        "tunnels": [
                          {
                            "id": "unknown",
                            "name": "unknown",
                            "tunnel_type": "brand-new-future-type",
                            "user_enabled": true,
                            "connect_addresses": [],
                            "public_allocations": [],
                            "origin": { "type": "agent", "details": { "config_data": { "fields": [{ "name": "local_port", "value": "12345" }] } } }
                          }
                        ]
                      }
                    }
                    """)
            });

        TunnelListResult result = await apiClient.GetTunnelsAsync();

        Assert.True(result.Success);
        TunnelData tunnel = Assert.Single(result.Tunnels);
        Assert.Equal("brand-new-future-type", tunnel.TunnelType);
    }

    [Fact]
    public void FindTunnelForRequest_UsesProtocolAwareMatching()
    {
        var request = new PortCheckRequest(19132, PortProtocol.Udp, PortIpMode.IPv4, displayName: "Bedrock server");
        var tunnels = new List<TunnelData>
        {
            new() { Id = "java", Port = 19132, PublicAddress = "java.example.com", Protocol = PortProtocol.Tcp },
            new() { Id = "bedrock", Port = 19132, PublicAddress = "bedrock.example.com", Protocol = PortProtocol.Udp }
        };

        TunnelData? match = PlayitApiClient.FindTunnelForRequest(tunnels, request);

        Assert.NotNull(match);
        Assert.Equal("bedrock", match.Id);
    }

    private static PortCheckRequest SimpleVoiceChatRequest(int port)
    {
        return new PortCheckRequest(
            port,
            PortProtocol.Udp,
            PortIpMode.IPv4,
            bindingRole: PortBindingRole.SimpleVoiceChat,
            engine: PortEngine.SimpleVoiceChat);
    }

    private static string VoiceTunnelJson(string id, int port, bool enabled, string publicAddress)
    {
        string addresses = string.IsNullOrWhiteSpace(publicAddress)
            ? "[]"
            : $$"""[{ "type": "domain", "value": { "address": "{{publicAddress}}" } }]""";

        string allocations = string.IsNullOrWhiteSpace(publicAddress)
            ? "[]"
            : """[{ "type": "PortAllocation", "details": { "ip": "10.0.0.5", "port": 30000 } }]""";

        return $$"""
        {
          "status": "success",
          "data": {
            "tunnels": [
              {
                "id": "{{id}}",
                "name": "{{id}}",
                "tunnel_type": "mc-simple-voice-chat",
                "user_enabled": {{enabled.ToString().ToLowerInvariant()}},
                "connect_addresses": {{addresses}},
                "public_allocations": {{allocations}},
                "origin": { "type": "agent", "details": { "agent_id": "test-agent", "config_data": { "fields": [{ "name": "local_port", "value": "{{port}}" }] } } }
              }
            ]
          }
        }
        """;
    }
}

