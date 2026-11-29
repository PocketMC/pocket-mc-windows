using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PocketMC.Application.Services.Networking;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public class VoxelPortPerksTests
{
    private static readonly Guid Id = Guid.Parse("1b4e28ba-2fa1-11d2-883f-0016d3cca427");

    private static PortCheckRequest[] Requests() => new[]
    {
        new PortCheckRequest(25565, PortProtocol.Tcp, PortIpMode.IPv4, instanceId: Id, bindingRole: PortBindingRole.JavaServer, engine: PortEngine.Java),
        new PortCheckRequest(24454, PortProtocol.Udp, PortIpMode.IPv4, instanceId: Id, bindingRole: PortBindingRole.SimpleVoiceChat, engine: PortEngine.SimpleVoiceChat),
    };

    [Fact]
    public void TheAccountsPerksAndItsVoiceChatAreOnlyAskedForOnTheChosenServer()
    {
        var plain = VoxelPortArguments.Build("d", Id, Requests())!;
        var primary = VoxelPortArguments.Build("d", Id, Requests(), primary: true)!;

        Assert.DoesNotContain("--primary", plain);
        Assert.DoesNotContain("--voice-port", plain);
        Assert.Contains("--primary", primary);
        Assert.Equal("24454", primary[primary.ToList().IndexOf("--voice-port") + 1]);
    }

    [Fact]
    public void PerkLinesAreRead()
    {
        Assert.Equal("supporter_plus", VoxelPortEvent.Parse("""{"event":"rank","rank":"supporter_plus"}""")!.Rank);
        VoxelPortEvent voice = VoxelPortEvent.Parse("""{"event":"voice","voice":{"host":"play.voxelport.in","port":26003}}""")!;
        Assert.Equal("play.voxelport.in:26003", voice.VoiceAddress);
        Assert.Null(VoxelPortEvent.Parse("""{"event":"voice","voice":null}""")!.VoiceAddress);
        VoxelPortEvent name = VoxelPortEvent.Parse("""{"event":"name","name":"traz","address":"traz.voxelport.in"}""")!;
        Assert.Equal(("traz", "traz.voxelport.in"), (name.Name, name.Address));
        Assert.Equal(new[] { "-Da=1", "-Db=2" }, VoxelPortEvent.Parse("""{"event":"launch_args","args":["-Da=1","-Db=2"]}""")!.Args);
    }

    private static Func<IReadOnlyList<string>, ProcessStartInfo> Fake(string folder, string script) => arguments =>
    {
        string path = Path.Combine(folder, "fake.ps1");
        File.WriteAllText(path, script);
        var info = new ProcessStartInfo("powershell.exe");
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path }.Concat(arguments))
        {
            info.ArgumentList.Add(a);
        }
        return info;
    };

    [Fact]
    public async Task GeyserSettingsAreAddedForAVoxelPortServerWithGeyser()
    {
        string folder = Directory.CreateTempSubdirectory("vp-geyser-").FullName;
        try
        {
            var launch = new VoxelPortLaunchArguments(
                Fake(folder, """Write-Output ('{"event":"launch_args","args":["-DgeyserUdpPort=' + $args[$args.IndexOf("--bedrock-port") + 1] + '","-DgeyserAdvertiseAddresses=play.voxelport.in:26002"]}')"""),
                _ => true,
                (_, _) => Task.CompletedTask);
            var meta = new InstanceMetadata { Id = Id, TunnelProvider = TunnelProviders.VoxelPort, GeyserBedrockPort = 19140 };
            var psi = new ProcessStartInfo("java");
            psi.ArgumentList.Add("-jar");
            psi.ArgumentList.Add("server.jar");

            await launch.ApplyAsync(psi, meta, folder, folder);

            Assert.Equal(new[] { "-DgeyserUdpPort=19140", "-DgeyserAdvertiseAddresses=play.voxelport.in:26002", "-jar", "server.jar" }, psi.ArgumentList);
            Assert.Equal("play.voxelport.in:26002", launch.AdvertisedFor(Id));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("playit", true)]
    [InlineData("voxelport", false)]
    public async Task OtherServersAreStartedExactlyAsBefore(string provider, bool geyser)
    {
        int ran = 0;
        var launch = new VoxelPortLaunchArguments(
            _ => { ran++; return new ProcessStartInfo("cmd.exe"); },
            _ => geyser,
            (_, _) => Task.CompletedTask);
        var psi = new ProcessStartInfo("java");
        psi.ArgumentList.Add("-jar");

        await launch.ApplyAsync(psi, new InstanceMetadata { Id = Id, TunnelProvider = provider }, "d", "root");

        Assert.Equal(new[] { "-jar" }, psi.ArgumentList);
        Assert.Equal(0, ran);
    }

    [Fact]
    public async Task AFailureNeverStopsTheServerFromStarting()
    {
        var launch = new VoxelPortLaunchArguments(
            _ => new ProcessStartInfo("does-not-exist.exe"),
            _ => true,
            (_, _) => throw new IOException("offline"));
        var psi = new ProcessStartInfo("java");

        await launch.ApplyAsync(psi, new InstanceMetadata { Id = Id, TunnelProvider = TunnelProviders.VoxelPort }, "d", "root");

        Assert.Empty(psi.ArgumentList);
    }
}
