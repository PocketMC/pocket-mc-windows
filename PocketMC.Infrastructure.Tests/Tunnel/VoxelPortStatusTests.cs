using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public class VoxelPortStatusTests
{
    [Fact]
    public async Task EachRelayIsReportedByItsOwnAnswer()
    {
        var status = new VoxelPortStatusService((url, _) => url.Contains("//eu.")
            ? throw new HttpRequestException("down")
            : Task.FromResult(url.Contains("//la.") ? """{"online":false}""" : """{"online":true,"players":4}"""));

        var relays = await status.GetRelaysAsync();

        Assert.Equal(new[] { "VoxelPort India", "VoxelPort Europe", "VoxelPort Los Angeles" }, relays.Select(r => r.Name));
        Assert.Equal(new[] { true, false, false }, relays.Select(r => r.Online));
        Assert.NotNull(relays[0].Milliseconds);
        Assert.Null(relays[1].Milliseconds);
    }

    [Fact]
    public async Task SomethingThatIsNotAStatusAnswerCountsAsDown()
    {
        var status = new VoxelPortStatusService((_, _) => Task.FromResult("<html>"));

        Assert.All(await status.GetRelaysAsync(), r => Assert.False(r.Online));
    }
}
