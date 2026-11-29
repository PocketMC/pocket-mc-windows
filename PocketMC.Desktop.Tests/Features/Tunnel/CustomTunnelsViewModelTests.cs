using System.Diagnostics;
using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;

namespace PocketMC.Desktop.Tests.Features.Tunnel;

public sealed class CustomTunnelsViewModelTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vp-vm-").FullName;
    private readonly TunnelLog _log = new();
    private readonly CustomTunnelRunner _runner;

    public CustomTunnelsViewModelTests()
    {
        var store = new CustomTunnelStore(() => Path.Combine(_folder, "list.json"));
        // nothing is enabled in these tests, so no program is ever started
        _runner = new CustomTunnelRunner(store, _ => new ProcessStartInfo("unused.exe"), _ => Task.CompletedTask,
            () => Task.FromResult<string?>("supporter"), () => false, () => _folder, _log);
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task CreatingFromTheForm_AddsItToTheList_AndDeletingRemovesIt()
    {
        var vm = new CustomTunnelsViewModel(_runner);
        vm.NewName = "Valheim";
        vm.NewType = CustomTunnelTypes.Udp;
        vm.NewPort = "2456";
        vm.NewRegion = "eu";
        vm.NewEnabled = false;

        Assert.True(await vm.CreateAsync());

        CustomTunnelItem item = Assert.Single(vm.Items);
        Assert.Equal("Valheim", item.Name);
        Assert.Equal("Custom UDP · port 2456 · Europe", item.Summary);
        Assert.Equal("Off", item.Status);
        Assert.False(item.HasAddress);
        Assert.Equal(string.Empty, vm.NewName);

        await vm.DeleteAsync(item.Id);
        Assert.Empty(vm.Items);
        Assert.False(vm.HasItems);
    }

    [Theory]
    [InlineData("x", "abc", "port")]
    [InlineData("x", "3389", "3389")]
    [InlineData("", "7000", "name")]
    public async Task AMistakeIsExplained_AndNothingIsAdded(string name, string port, string expected)
    {
        var vm = new CustomTunnelsViewModel(_runner) { NewName = name, NewPort = port, NewType = CustomTunnelTypes.Tcp, NewEnabled = false };

        Assert.False(await vm.CreateAsync());

        Assert.Contains(expected, vm.FormError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void TheLogWindow_FiltersByTunnelAndClears()
    {
        _log.Add("SMP", "one");
        _log.Add("Valheim", "two");
        var vm = new TunnelLogViewModel(_log);
        vm.Attach();

        Assert.Equal(new[] { TunnelLogViewModel.All, "SMP", "Valheim" }, vm.Sources);
        Assert.Contains("one", vm.Text);

        vm.SelectedSource = "Valheim";
        Assert.DoesNotContain("one", vm.Text);
        Assert.Contains("two", vm.Text);

        _log.Add("Valheim", "three");
        Assert.Contains("three", vm.Text);

        vm.Clear();
        Assert.Equal(string.Empty, vm.Text);
    }
}
