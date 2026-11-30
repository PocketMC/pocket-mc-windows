using PocketMC.Desktop.Tests.TestSupport.Utilities;

namespace PocketMC.Desktop.Tests.Features.Dashboard.Architecture;

public sealed class DispatcherThreadingArchitectureTests
{
    private static string Read(string project, params string[] segments)
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            new[] { project }.Concat(segments).ToArray()));
        return source.Replace("\r", "");
    }

    // Background event/timer threads must never synchronously block the UI thread.
    // The state, crash, metrics and tunnel-resolution paths fan out from ServerProcessManager /
    // IResourceMonitorService / the background Task.Run on the dashboard, so they must use
    // fire-and-forget InvokeAsync. "Dispatcher.Invoke(" (blocking, with the opening paren) is
    // what we guard against — InvokeAsync does not match that literal.
    [Theory]
    [InlineData("PocketMC.Desktop", "Features", "Console", "ServerConsolePage.xaml.cs")]
    [InlineData("PocketMC.Desktop", "Features", "Dashboard", "DashboardViewModel.cs")]
    [InlineData("PocketMC.Desktop", "Features", "Shell", "TrayIconViewModel.cs")]
    [InlineData("PocketMC.Desktop", "Features", "Tunnel", "PlayitStatusViewModel.cs")]
    public void BackgroundEventHandlers_DoNotBlockTheUiThreadWithSynchronousDispatcherInvokes(
        string project, params string[] segments)
    {
        string source = Read(project, segments);
        Assert.DoesNotContain("Dispatcher.Invoke(", source);
        Assert.DoesNotContain("_dispatcher.Invoke(", source);
    }
}
