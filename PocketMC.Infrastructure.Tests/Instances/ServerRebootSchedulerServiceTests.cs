using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Interfaces.Instances;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Shell;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Instances;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Instances;

using PocketMC.Infrastructure.Tests.TestSupport.Fixtures;

public class ServerRebootSchedulerServiceTests : IDisposable
{
    private readonly PortReliabilityTestWorkspace _workspace = new();
    private readonly Mock<IServerLifecycleService> _lifecycleServiceMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();

    public void Dispose() => _workspace.Dispose();

    private ServerRebootSchedulerService CreateService()
    {
        return new ServerRebootSchedulerService(
            _workspace.AppState,
            _workspace.Registry,
            _workspace.InstanceManager,
            _lifecycleServiceMock.Object,
            _notificationServiceMock.Object,
            NullLogger<ServerRebootSchedulerService>.Instance);
    }

    [Theory]
    [InlineData("04:00", 4, 0)]
    [InlineData("4:00", 4, 0)]
    [InlineData("16:30", 16, 30)]
    [InlineData("04:30:00", 4, 30)]
    [InlineData("4:15 PM", 16, 15)]
    [InlineData("4:15 AM", 4, 15)]
    public void TryParseTimeOfDay_ValidFormats_ParsesCorrectly(string input, int expectedHour, int expectedMinute)
    {
        bool success = ServerRebootSchedulerService.TryParseTimeOfDay(input, out TimeSpan timeOfDay);
        Assert.True(success);
        Assert.Equal(expectedHour, timeOfDay.Hours);
        Assert.Equal(expectedMinute, timeOfDay.Minutes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid")]
    [InlineData("25:00")]
    [InlineData("4:65")]
    public void TryParseTimeOfDay_InvalidFormats_ReturnsFalse(string? input)
    {
        bool success = ServerRebootSchedulerService.TryParseTimeOfDay(input, out _);
        Assert.False(success);
    }

    [Fact]
    public void IsDue_WhenDisabled_ReturnsFalse()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = false
        };

        bool isDue = service.IsDue(meta, DateTime.UtcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_WhenServerNotRunning_ReturnsFalse()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true
        };

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(false);

        bool isDue = service.IsDue(meta, DateTime.UtcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_WhenServerNotOnline_ReturnsFalse()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Starting);

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);

        bool isDue = service.IsDue(meta, DateTime.UtcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_WhenWaitingToRestart_ReturnsFalse()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true
        };

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(true);

        bool isDue = service.IsDue(meta, DateTime.UtcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_WhenUptimeLessThanThreshold_ReturnsFalse()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Interval",
            ScheduledRebootIntervalHours = 1
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime now = DateTime.UtcNow;
        DateTime sessionStart = now.AddSeconds(-30); // only 30 seconds uptime

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStart);

        bool isDue = service.IsDue(meta, now);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_IntervalMode_DueWhenIntervalElapsed()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Interval",
            ScheduledRebootIntervalHours = 12
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime now = DateTime.UtcNow;
        DateTime sessionStart = now.AddHours(-13); // 13 hours uptime

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStart);

        bool isDue = service.IsDue(meta, now);
        Assert.True(isDue);
    }

    [Fact]
    public void IsDue_IntervalMode_NotDueBeforeIntervalElapsed()
    {
        var service = CreateService();
        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Interval",
            ScheduledRebootIntervalHours = 12
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime now = DateTime.UtcNow;
        DateTime sessionStart = now.AddHours(-6); // only 6 hours uptime

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStart);

        bool isDue = service.IsDue(meta, now);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_DailyMode_AtTargetTime_ReturnsTrue()
    {
        var service = CreateService();
        DateTime localNow = DateTime.Today.AddHours(4).AddMinutes(5); // 04:05 local
        DateTime utcNow = localNow.ToUniversalTime();

        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Daily",
            ScheduledRebootTime = "04:00"
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime sessionStartUtc = localNow.AddHours(-2).ToUniversalTime(); // started at 02:05 local

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStartUtc);

        bool isDue = service.IsDue(meta, utcNow);
        Assert.True(isDue);
    }

    [Fact]
    public void IsDue_DailyMode_BeforeTargetTime_ReturnsFalse()
    {
        var service = CreateService();
        DateTime localNow = DateTime.Today.AddHours(3).AddMinutes(55); // 03:55 local
        DateTime utcNow = localNow.ToUniversalTime();

        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Daily",
            ScheduledRebootTime = "04:00"
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime sessionStartUtc = localNow.AddHours(-2).ToUniversalTime();

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStartUtc);

        bool isDue = service.IsDue(meta, utcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_DailyMode_AlreadyRebootedToday_ReturnsFalse()
    {
        var service = CreateService();
        DateTime localNow = DateTime.Today.AddHours(4).AddMinutes(10);
        DateTime utcNow = localNow.ToUniversalTime();

        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Daily",
            ScheduledRebootTime = "04:00",
            LastScheduledRebootTime = DateTime.Today.AddHours(4).AddMinutes(1).ToUniversalTime()
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime sessionStartUtc = localNow.AddHours(-2).ToUniversalTime();

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStartUtc);

        bool isDue = service.IsDue(meta, utcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_DailyMode_ServerStartedAfterTargetTime_ReturnsFalse()
    {
        var service = CreateService();
        DateTime localNow = DateTime.Today.AddHours(4).AddMinutes(15);
        DateTime utcNow = localNow.ToUniversalTime();

        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Daily",
            ScheduledRebootTime = "04:00"
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        // Server booted at 04:02 local (after target 04:00)
        DateTime sessionStartUtc = DateTime.Today.AddHours(4).AddMinutes(2).ToUniversalTime();

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStartUtc);

        bool isDue = service.IsDue(meta, utcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void IsDue_DailyMode_PastToleranceWindow_ReturnsFalse()
    {
        var service = CreateService();
        // 05:00 local is > 30 minutes past 04:00
        DateTime localNow = DateTime.Today.AddHours(5).AddMinutes(0);
        DateTime utcNow = localNow.ToUniversalTime();

        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Daily",
            ScheduledRebootTime = "04:00"
        };

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        DateTime sessionStartUtc = localNow.AddHours(-2).ToUniversalTime();

        _lifecycleServiceMock.Setup(x => x.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(x => x.IsWaitingToRestart(meta.Id)).Returns(false);
        _lifecycleServiceMock.Setup(x => x.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock.Setup(x => x.GetSessionStartTime(meta.Id)).Returns(sessionStartUtc);

        bool isDue = service.IsDue(meta, utcNow);
        Assert.False(isDue);
    }

    [Fact]
    public void GetNextRebootTimeUtc_DailyMode_CalculatesCorrectly()
    {
        DateTime localNow = DateTime.Today.AddHours(2);
        DateTime utcNow = localNow.ToUniversalTime();

        var meta = new InstanceMetadata
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Daily",
            ScheduledRebootTime = "04:00"
        };

        var nextReboot = ServerRebootSchedulerService.GetNextRebootTimeUtc(meta, utcNow);
        Assert.NotNull(nextReboot);

        DateTime expectedLocal = DateTime.Today.AddHours(4);
        Assert.Equal(expectedLocal.ToUniversalTime(), nextReboot.Value);
    }

    // Regression: a scheduled reboot that stops the server used to fire the Stopping/Stopped
    // state events back into the scheduler's own state handler, which aborted the in-flight
    // reboot and canceled the token RestartAsync was waiting on — leaving the server stopped
    // and never restarting it ("auto restart just shuts the server down").
    [Theory]
    [InlineData(ServerState.Stopping, true, false)] // the reboot's own stop must NOT cancel the reboot
    [InlineData(ServerState.Stopped, true, false)]  // ...nor its own stop completion
    [InlineData(ServerState.Crashed, true, false)]   // a crash during the reboot window is owned by the in-flight task
    [InlineData(ServerState.Online, true, false)]
    [InlineData(ServerState.Stopping, false, true)]   // no in-flight reboot: a user stop must still abort pending reboots
    [InlineData(ServerState.Stopped, false, true)]
    [InlineData(ServerState.Crashed, false, true)]
    [InlineData(ServerState.Online, false, false)]
    public void ShouldAbortOnStateChange_NeverAbortsTheRebootThatCausedTheEvent(
        ServerState state, bool rebootInFlight, bool expectedAbort)
    {
        Assert.Equal(expectedAbort, ServerRebootSchedulerService.ShouldAbortOnStateChange(state, rebootInFlight));
    }

    // End-to-end regression for the ticket scenario: the reboot's own stop fires Stopping and
    // Stopped back into the scheduler's state handler. In the buggy code the handler aborted the
    // in-flight reboot (canceling the token RestartAsync checks after the stop), so the start was
    // skipped and the server stayed down. The mock below faithfully mirrors RestartAsync's
    // post-stop cancellation check, so the recorded flag catches the original bug.
    [Fact]
    public async Task ScheduledReboot_StopEventsFromRestart_DoesNotCancelTheRestart()
    {
        using var workspace = new PortReliabilityTestWorkspace();
        InstanceMetadata meta = workspace.CreateInstance("bedrock-restart");
        Guid instanceId = meta.Id;

        var lifecycleMock = new Mock<IServerLifecycleService>();
        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        bool tokenCanceledAtPostStopCheck = false;
        lifecycleMock
            .Setup(l => l.RestartAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((id, token) =>
            {
                // Mirrors ServerProcess.StopAsync: the stop state events are raised while the
                // restart task is executing (synchronously), before the post-stop token check.
                lifecycleMock.Raise(l => l.OnInstanceStateChanged += null, instanceId, ServerState.Stopping);
                lifecycleMock.Raise(l => l.OnInstanceStateChanged += null, instanceId, ServerState.Stopped);
                // This is the exact check ServerLifecycleService.RestartAsync performs after
                // StopAsync (before StartAsync): a canceled token here means the server is left
                // stopped — the reported bug.
                tokenCanceledAtPostStopCheck = token.IsCancellationRequested;
            })
            .Returns(Task.CompletedTask);

        lifecycleMock.Setup(l => l.IsRunning(instanceId)).Returns(true);
        lifecycleMock.Setup(l => l.IsWaitingToRestart(instanceId)).Returns(false);
        lifecycleMock.Setup(l => l.GetProcess(instanceId)).Returns(processMock.Object);
        lifecycleMock.Setup(l => l.GetSessionStartTime(instanceId)).Returns(DateTime.UtcNow.AddHours(-2));

        var service = new ServerRebootSchedulerService(
            workspace.AppState,
            workspace.Registry,
            workspace.InstanceManager,
            lifecycleMock.Object,
            new Mock<INotificationService>().Object,
            NullLogger<ServerRebootSchedulerService>.Instance);

        meta.EnableScheduledReboot = true;
        meta.ScheduledRebootMode = "Interval";
        meta.ScheduledRebootIntervalHours = 1;
        meta.LastScheduledRebootTime = DateTime.UtcNow.AddHours(-2); // 1h interval, 2h elapsed -> due
        meta.ScheduledRebootWarning = false;
        meta.ScheduledRebootWarningSeconds = 0;
        workspace.SaveMetadata(meta);

        // Drive the private timer path exactly as production does (30s tick).
        typeof(ServerRebootSchedulerService)
            .GetMethod("OnTimerTick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(service, new object?[] { null, null! });

        await Task.Delay(500); // async void timer handler + Task.Run(reboot) settle

        lifecycleMock.Verify(l => l.RestartAsync(instanceId, It.IsAny<CancellationToken>()), Times.Once);
        Assert.False(tokenCanceledAtPostStopCheck,
            "The Stopping/Stopped events the restart itself fires must not cancel the in-flight scheduled reboot.");
        Assert.False(service.IsRebootPending(instanceId));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task ExecuteScheduledRebootAsync_RespectsEnableServerRebootNotificationsSetting(
        bool enableRebootNotifications,
        int expectedNotificationCount)
    {
        _workspace.AppState.Settings.EnableServerRebootNotifications = enableRebootNotifications;
        InstanceMetadata meta = _workspace.CreateInstance("reboot-notify-test");
        meta.EnableScheduledReboot = true;
        meta.ScheduledRebootMode = "Interval";
        meta.ScheduledRebootIntervalHours = 1;
        meta.ScheduledRebootWarning = false;
        meta.ScheduledRebootWarningSeconds = 0;
        _workspace.SaveMetadata(meta);

        var processMock = new Mock<IServerProcess>();
        processMock.Setup(p => p.State).Returns(ServerState.Online);

        _lifecycleServiceMock.Setup(l => l.IsRunning(meta.Id)).Returns(true);
        _lifecycleServiceMock.Setup(l => l.GetProcess(meta.Id)).Returns(processMock.Object);
        _lifecycleServiceMock
            .Setup(l => l.RestartAsync(meta.Id, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var service = CreateService();
        var cts = new CancellationTokenSource();

        var task = (Task)typeof(ServerRebootSchedulerService)
            .GetMethod("ExecuteScheduledRebootAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(service, new object?[] { meta, cts })!;
        await task;

        _lifecycleServiceMock.Verify(l => l.RestartAsync(meta.Id, It.IsAny<CancellationToken>()), Times.Once);
        _notificationServiceMock.Verify(
            n => n.ShowInformation(
                "Server Rebooted",
                It.Is<string>(msg => msg.Contains(meta.Name, StringComparison.Ordinal))),
            Times.Exactly(expectedNotificationCount));
    }
}
