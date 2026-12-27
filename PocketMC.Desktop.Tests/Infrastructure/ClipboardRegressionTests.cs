using System.Runtime.InteropServices;

namespace PocketMC.Desktop.Tests.Infrastructure;

public class ClipboardRegressionTests
{
    [Fact]
    public async Task ConcurrentCopy_IsNotSilentlyDroppedAndNewestAddressWins()
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = new List<string>();
        var firstAttempt = true;
        var first = ClipboardHelper.TrySetTextAsync("first:25565", text =>
        {
            if (firstAttempt)
            {
                firstAttempt = false;
                throw new COMException("locked");
            }
            values.Add(text);
        }, _ => { waiting.SetResult(); return resume.Task; });
        await waiting.Task;
        var second = ClipboardHelper.TrySetTextAsync("second:25565", values.Add, _ => Task.CompletedTask);
        resume.SetResult();
        Assert.True(await first);
        Assert.True(await second);
        Assert.Equal(new[] { "first:25565", "second:25565" }, values);
    }

    [Fact]
    public async Task Retry_RejectsAnAddressThatChangedWhileClipboardWasLocked()
    {
        bool current = true;
        int attempts = 0;
        var result = await ClipboardHelper.TrySetTextAsync("old:25565", _ =>
        {
            if (++attempts == 1) throw new COMException("locked");
        }, _ => { current = false; return Task.CompletedTask; }, isCurrent: () => current);
        Assert.False(result);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task PermanentFailure_ReturnsFalseAndNextClickCanRecover()
    {
        int attempts = 0;
        Assert.False(await ClipboardHelper.TrySetTextAsync("first", _ =>
        {
            attempts++;
            throw new COMException("locked");
        }, _ => Task.CompletedTask));
        Assert.Equal(3, attempts);
        Assert.True(await ClipboardHelper.TrySetTextAsync("second", _ => { }, _ => Task.CompletedTask));
    }

    [Fact]
    public void Dashboard_DoesNotIgnoreCopyResultOrCopyBedrockFeedbackText()
    {
        var source = File.ReadAllText(TestSourceFileResolver.Resolve("PocketMC.Desktop", "Features", "Dashboard", "DashboardPage.xaml.cs"));
        Assert.DoesNotContain("await TrySetClipboardText(", source);
        Assert.DoesNotContain("vm.BedrockIpDisplayText", source);
    }
    [Fact]
    public void PortsMapCopy_AvoidsLoggingAddressAndShowsFailure()
    {
        var source = File.ReadAllText(TestSourceFileResolver.Resolve("PocketMC.Desktop", "Features", "Tunnel", "PortsMapPage.xaml.cs"));
        Assert.DoesNotContain("Copied public tunnel address to clipboard: {Address}", source);
        Assert.Contains("AppDialog.ShowWarning(L.T(\"Clipboard Error\")", source);
    }

    [Fact]
    public void TunnelAndPlayitConsole_ShowVisibleCopyFailure()
    {
        foreach (string name in new[] { "TunnelPage.xaml.cs", "PlayitConsoleWindow.xaml.cs" })
        {
            var source = File.ReadAllText(TestSourceFileResolver.Resolve("PocketMC.Desktop", "Features", "Tunnel", name));
            Assert.Contains("AppDialog.ShowWarning(L.T(\"Clipboard Error\")", source);
        }
    }
}