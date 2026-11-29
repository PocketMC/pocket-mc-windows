using PocketMC.Desktop.Features.Tunnel;

namespace PocketMC.Desktop.Tests.Features.Tunnel;

public sealed class VoxelPortUpdateScheduleTests
{
    [Fact]
    public async Task ItChecksOnlyWhileSwitchedOnAndInstalled_AndSurvivesAFailure()
    {
        bool on = false, installed = true, fail = false;
        int checks = 0;
        var schedule = new VoxelPortUpdateSchedule(() => on, () => installed, _ =>
        {
            checks++;
            return fail ? throw new HttpRequestException("offline") : Task.FromResult(false);
        });

        await schedule.CheckNowAsync();
        on = true;
        installed = false;
        await schedule.CheckNowAsync();
        Assert.Equal(0, checks);

        installed = true;
        fail = true;
        await schedule.CheckNowAsync();
        fail = false;
        await schedule.CheckNowAsync();

        Assert.Equal(2, checks);
    }
}
