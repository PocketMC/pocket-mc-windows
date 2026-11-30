using PocketMC.Desktop.Tests.TestSupport.Utilities;

namespace PocketMC.Desktop.Tests.Features.Setup.Architecture;

public sealed class UwpLoopbackThreadingTests
{
    [Fact]
    public void FixUwpLoopback_ClickHandler_AwaitsTheAsyncCheckInsteadOfBlockingTheUiThread()
    {
        string source = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop", "Features", "Setup", "AppSettingsPage.xaml.cs"));

        // The sync IsExemptionPresent() blocks the UI thread for up to 5s (it internally
        // GetAwaiter().GetResult() on a CheckNetIsolation.exe spawn). The WPF click handler
        // must instead await the async overload so the UI thread is never parked.
        Assert.DoesNotContain("UwpLoopbackHelper.IsExemptionPresent()", source);
        Assert.Contains("await UwpLoopbackHelper.IsExemptionPresentAsync()", source);
    }
}
