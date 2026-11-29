using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PocketMC.Application.Services.Networking;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public class VoxelPortShareTests
{
    private static readonly Guid Id = Guid.Parse("1b4e28ba-2fa1-11d2-883f-0016d3cca427");

    [Fact]
    public void Parse_ReadsTheOnlineLineWithItsBedrockAddress()
    {
        VoxelPortEvent? e = VoxelPortEvent.Parse("""{"event":"online","address":"play.voxelport.in:26001","bedrock":{"host":"play.voxelport.in","port":26002}}""");

        Assert.NotNull(e);
        Assert.Equal("online", e!.Event);
        Assert.Equal("play.voxelport.in:26001", e.Address);
        Assert.Equal("play.voxelport.in", e.BedrockHost);
        Assert.Equal(26002, e.BedrockPort);
    }

    [Theory]
    [InlineData("""{"event":"online","address":"a:1","bedrock":null}""")]
    [InlineData("""{"event":"sign_in","url":"https://accounts.voxelport.in/x"}""")]
    [InlineData("""{"event":"status","state":"connecting"}""")]
    public void Parse_AcceptsEveryKindOfLine(string line) => Assert.NotNull(VoxelPortEvent.Parse(line));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"state":"x"}""")]
    [InlineData("""{"event":5}""")]
    public void Parse_IgnoresAnythingElse(string line) => Assert.Null(VoxelPortEvent.Parse(line));

    private static PortCheckRequest Request(int port, PortProtocol protocol, PortBindingRole role, PortEngine engine, PortIpMode ip = PortIpMode.IPv4) =>
        new(port, protocol, ip, instanceId: Id, bindingRole: role, engine: engine);

    [Fact]
    public void Arguments_ForAJavaServerWithGeyser()
    {
        var args = VoxelPortArguments.Build(@"C:\data", Id, new[]
        {
            Request(25565, PortProtocol.Tcp, PortBindingRole.JavaServer, PortEngine.Java),
            Request(19132, PortProtocol.Udp, PortBindingRole.GeyserBedrock, PortEngine.Geyser),
            Request(24454, PortProtocol.Udp, PortBindingRole.SimpleVoiceChat, PortEngine.SimpleVoiceChat),
        });

        Assert.Equal(new[] { "--data", @"C:\data", "tunnel", "--server", Id.ToString("N"), "--port", "25565", "--bedrock-port", "19132" }, args);
    }

    [Fact]
    public void Arguments_ForABedrockServerShareOnePort()
    {
        var args = VoxelPortArguments.Build("d", Id, new[]
        {
            Request(19132, PortProtocol.Udp, PortBindingRole.BedrockServer, PortEngine.BedrockDedicated),
            Request(19133, PortProtocol.Udp, PortBindingRole.BedrockServer, PortEngine.BedrockDedicated, PortIpMode.IPv6),
        });

        Assert.Equal(new[] { "--data", "d", "tunnel", "--server", Id.ToString("N"), "--port", "19132", "--bedrock-server" }, args);
    }

    [Theory]
    [InlineData("eu", true)]
    [InlineData("la", true)]
    [InlineData("in", true)]
    [InlineData("auto", false)]
    [InlineData("", false)]
    [InlineData("mars", false)]
    public void Arguments_PassAKnownRegionAndOtherwiseLeaveItAutomatic(string region, bool passed)
    {
        var args = VoxelPortArguments.Build("d", Id, new[] { Request(25565, PortProtocol.Tcp, PortBindingRole.JavaServer, PortEngine.Java) }, region)!;

        Assert.Equal(passed, args.Contains("--region"));
        if (passed)
        {
            Assert.Equal(region, args[^1]);
        }
    }

    [Fact]
    public void Arguments_NothingToShareGivesNothing() => Assert.Null(VoxelPortArguments.Build("d", Id, Array.Empty<PortCheckRequest>()));

    private static ProcessStartInfo FakeTunnel(string folder, string script)
    {
        string path = Path.Combine(folder, "fake.ps1");
        File.WriteAllText(path, script);
        var info = new ProcessStartInfo("powershell.exe");
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path })
        {
            info.ArgumentList.Add(a);
        }
        return info;
    }

    [Fact]
    public async Task Share_ReportsLinesAndStopsWhenAsked()
    {
        using var folder = new TempFolder();
        var events = new ConcurrentQueue<VoxelPortEvent>();
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var share = new VoxelPortShare(
            FakeTunnel(folder.Path, """
                Write-Output '{"event":"online","address":"a:1","bedrock":null}'
                Write-Output 'noise'
                if ([Console]::In.ReadLine() -eq 'stop') { Write-Output '{"event":"status","state":"stopped"}' }
                """),
            events.Enqueue,
            () => exited.TrySetResult());

        share.Start();
        await WaitFor(() => events.Any(e => e.Event == "online"));
        await share.StopAsync();
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(new[] { "online", "status" }, events.Select(e => e.Event));
        Assert.False(share.IsRunning);
    }

    [Fact]
    public async Task Share_KillsAProgramThatIgnoresStop()
    {
        using var folder = new TempFolder();
        using var share = new VoxelPortShare(FakeTunnel(folder.Path, "Start-Sleep -Seconds 120"), _ => { }, () => { });

        share.Start();
        Assert.True(share.IsRunning);
        await share.StopAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(share.IsRunning);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(condition(), "timed out");
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vp-share-").FullName;
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }
}
