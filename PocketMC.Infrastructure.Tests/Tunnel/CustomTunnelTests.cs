using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public sealed class CustomTunnelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vp-custom-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static CustomTunnel Tunnel(string type = CustomTunnelTypes.Tcp, int port = 7777, string name = "Valheim", bool enabled = true, bool perks = false) =>
        new() { Id = Guid.NewGuid(), Name = name, Type = type, LocalPort = port, Enabled = enabled, UsePerks = perks };

    private static string? Problem(CustomTunnel t, string? rank = "supporter", IEnumerable<CustomTunnel>? others = null, bool serverHasPerks = false) =>
        CustomTunnelRules.Problem(t, (others ?? Array.Empty<CustomTunnel>()).ToList(), rank, serverHasPerks);

    [Theory]
    [InlineData("tcp")]
    [InlineData("udp")]
    [InlineData("both")]
    public void CustomTypesNeedASupporterRank(string type)
    {
        Assert.Null(Problem(Tunnel(type), "supporter"));
        Assert.Null(Problem(Tunnel(type), "supporter_plus"));
        Assert.Contains("Supporter", Problem(Tunnel(type), "free"));
        Assert.Contains("rank", Problem(Tunnel(type), null));
    }

    [Theory]
    [InlineData(CustomTunnelTypes.MinecraftJava)]
    [InlineData(CustomTunnelTypes.MinecraftBedrock)]
    public void MinecraftIsFreeForEveryone(string type)
    {
        Assert.Null(Problem(Tunnel(type, 25565), "free"));
        Assert.Null(Problem(Tunnel(type, 25565), null));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(138)]
    [InlineData(445)]
    [InlineData(3389)]
    [InlineData(5901)]
    [InlineData(27017)]
    public void RemoteAccessFileSharingAndDatabasePortsAreRefused(int port) =>
        Assert.Contains($"{port}", Problem(Tunnel(port: port)));

    [Fact]
    public void NamesPortsTypesAndTheLimitAreChecked()
    {
        Assert.NotNull(Problem(Tunnel(name: " ")));
        Assert.NotNull(Problem(Tunnel(name: new string('x', 33))));
        Assert.NotNull(Problem(Tunnel(port: 0)));
        Assert.NotNull(Problem(Tunnel(port: 70000)));
        Assert.NotNull(Problem(Tunnel("sctp")));
        var four = Enumerable.Range(0, 4).Select(_ => Tunnel()).ToList();
        Assert.Contains("4", Problem(Tunnel(), others: four));
        Assert.Null(Problem(four[0], others: four));
    }

    [Fact]
    public void OnlyOneTunnelOrServerUsesThePerks()
    {
        Assert.Null(Problem(Tunnel(perks: true)));
        Assert.NotNull(Problem(Tunnel(perks: true), others: new[] { Tunnel(perks: true) }));
        Assert.NotNull(Problem(Tunnel(perks: true), serverHasPerks: true));
    }

    [Fact]
    public void TheCommandLineFollowsTheType()
    {
        CustomTunnel custom = Tunnel(CustomTunnelTypes.Both, 2456);
        custom.Region = "eu";
        custom.UsePerks = true;

        Assert.Equal(
            new[] { "--data", "d", "tunnel", "--server", "t" + custom.Id.ToString("N"), "--port", "2456", "--protocol", "both", "--region", "eu", "--primary" },
            CustomTunnelRules.Arguments("d", custom));
        Assert.DoesNotContain("--protocol", CustomTunnelRules.Arguments("d", Tunnel(CustomTunnelTypes.MinecraftJava, 25565)));
        Assert.Contains("--bedrock-server", CustomTunnelRules.Arguments("d", Tunnel(CustomTunnelTypes.MinecraftBedrock, 19132)));
    }

    [Fact]
    public void TheListIsSavedAndADamagedFileReadsAsEmpty()
    {
        string file = Path.Combine(_folder, "tunnel", "custom-tunnels.json");
        var store = new CustomTunnelStore(() => file);
        Assert.Empty(store.Load());
        CustomTunnel saved = Tunnel();

        store.Save(new[] { saved });

        CustomTunnel back = Assert.Single(new CustomTunnelStore(() => file).Load());
        Assert.Equal((saved.Id, "Valheim", "tcp", 7777, true), (back.Id, back.Name, back.Type, back.LocalPort, back.Enabled));
        File.WriteAllText(file, "{");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void OwnDomainRecordsDependOnTheGame()
    {
        DnsRecord java = CustomTunnelRules.OwnDomain(CustomTunnelTypes.MinecraftJava, "play.example.com", "play.voxelport.in:26001")!;
        Assert.Equal(("SRV", "_minecraft._tcp.play.example.com", "0 5 26001 play.voxelport.in"), (java.Type, java.Name, java.Value));
        DnsRecord other = CustomTunnelRules.OwnDomain(CustomTunnelTypes.Tcp, "game.example.com", "play-eu.voxelport.in:26002")!;
        Assert.Equal(("CNAME", "game.example.com", "play-eu.voxelport.in"), (other.Type, other.Name, other.Value));
        Assert.Contains("26002", other.Note);
        Assert.Null(CustomTunnelRules.OwnDomain(CustomTunnelTypes.Tcp, "not a domain", "play.voxelport.in:1"));
        Assert.Null(CustomTunnelRules.OwnDomain(CustomTunnelTypes.Tcp, "a.example.com", "name.voxelport.in"));
    }

    [Fact]
    public void LogsHideAddressesAndSignInLinksAndStayShort()
    {
        var log = new TunnelLog(3);
        log.Add("Valheim", "Player 203.0.113.9:51514 connected");
        log.Add("Valheim", "from 2001:db8::1 and [2001:db8:0:1::2]:25565");
        log.Add("SMP", "open https://accounts.voxelport.in/app?port=1&challenge=abc now at 17:05:09");

        string[] lines = log.Lines().ToArray();
        Assert.DoesNotContain(lines, l => l.Contains("203.0.113.9") || l.Contains("db8") || l.Contains("challenge"));
        Assert.Contains("[address]", lines[0]);
        Assert.Contains("17:05:09", lines[2]);
        Assert.Single(log.Lines("SMP"));

        log.Add("SMP", "one more");
        Assert.Equal(3, log.Lines().Count);
        log.Clear();
        Assert.Empty(log.Lines());
    }

    private static Func<IReadOnlyList<string>, ProcessStartInfo> Fake(string folder, string script) => arguments =>
    {
        string path = Path.Combine(folder, $"fake-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, script);
        var info = new ProcessStartInfo("powershell.exe");
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path }.Concat(arguments))
        {
            info.ArgumentList.Add(a);
        }
        return info;
    };

    private const string Online = """
        Write-Output '{"event":"online","address":"play.voxelport.in:26001","bedrock":null}'
        [Console]::In.ReadLine() | Out-Null
        """;

    private (CustomTunnelRunner Runner, CustomTunnelStore Store, TunnelLog Log) Runner(Func<string?> rank, string script = Online)
    {
        var store = new CustomTunnelStore(() => Path.Combine(_folder, "list.json"));
        var log = new TunnelLog(100);
        var runner = new CustomTunnelRunner(store, Fake(_folder, script), _ => Task.CompletedTask, () => Task.FromResult(rank()), () => false, () => _folder, log);
        return (runner, store, log);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (int i = 0; i < 600 && !condition(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(condition(), "timed out");
    }

    [Fact]
    public async Task AnEnabledTunnelRuns_AndDisablingOrDeletingStopsIt()
    {
        var (runner, store, log) = Runner(() => "supporter");
        using (runner)
        {
            CustomTunnel t = Tunnel();
            Assert.Null(await runner.CreateAsync(t));
            await WaitFor(() => runner.StatusOf(t.Id).Address == "play.voxelport.in:26001");
            Assert.NotEmpty(log.Lines("Valheim"));

            await runner.SetEnabledAsync(t.Id, false);
            Assert.Equal("Off", runner.StatusOf(t.Id).State);
            Assert.False(Assert.Single(store.Load()).Enabled);

            await runner.SetEnabledAsync(t.Id, true);
            await WaitFor(() => runner.StatusOf(t.Id).Address != null);
            await runner.DeleteAsync(t.Id);
            Assert.Empty(store.Load());
            Assert.Null(runner.StatusOf(t.Id).Address);
        }
    }

    [Fact]
    public async Task ARankThatIsGoneStopsCustomTunnelsFromStarting_ButNotMinecraft()
    {
        string? rank = "supporter";
        var (runner, store, _) = Runner(() => rank);
        using (runner)
        {
            CustomTunnel game = Tunnel(enabled: false), java = Tunnel(CustomTunnelTypes.MinecraftJava, 25565, "SMP", enabled: false);
            Assert.Null(await runner.CreateAsync(game));
            Assert.Null(await runner.CreateAsync(java));

            rank = null;
            await runner.SetEnabledAsync(game.Id, true);
            await runner.SetEnabledAsync(java.Id, true);

            await WaitFor(() => runner.StatusOf(java.Id).Address != null);
            Assert.Null(runner.StatusOf(game.Id).Address);
            Assert.Contains("rank", runner.StatusOf(game.Id).State);
        }
    }

    [Fact]
    public async Task ARefusedTunnelIsNotSaved_AndAProgramsErrorIsShown()
    {
        var (runner, store, _) = Runner(() => "free", """Write-Output '{"event":"error","message":"relay is full"}'""");
        using (runner)
        {
            Assert.NotNull(await runner.CreateAsync(Tunnel()));
            Assert.Empty(store.Load());

            CustomTunnel java = Tunnel(CustomTunnelTypes.MinecraftJava, 25565, "SMP");
            Assert.Null(await runner.CreateAsync(java));
            await WaitFor(() => runner.StatusOf(java.Id).State == "relay is full");
        }
    }
}
