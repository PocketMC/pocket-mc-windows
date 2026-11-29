using PocketMC.Desktop.Features.Tunnel;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;

namespace PocketMC.Desktop.Tests.Features.Tunnel;

public sealed class VoxelPortCardViewModelTests
{
    [Fact]
    public async Task NotInstalled_OffersTheDownload()
    {
        var control = new FakeControl { IsInstalled = false };
        var card = new VoxelPortCardViewModel(control);

        await card.RefreshAsync();

        Assert.Equal("Not installed", card.StatusText);
        Assert.Equal("Download VoxelPort", card.ActionText);
        Assert.True(card.ShowAction);
        Assert.False(card.ShowSignOut);
        Assert.Equal(0, control.AccountCalls);
    }

    [Fact]
    public async Task Download_ThenAsksToSignIn()
    {
        var control = new FakeControl { IsInstalled = false };
        var card = new VoxelPortCardViewModel(control);
        await card.RefreshAsync();

        await card.RunActionAsync();

        Assert.True(control.IsInstalled);
        Assert.Equal("Not signed in", card.StatusText);
        Assert.Equal("Sign in with Discord", card.ActionText);
    }

    [Fact]
    public async Task SignIn_ShowsWhoIsSignedIn_AndSignOutUndoesIt()
    {
        var control = new FakeControl();
        var card = new VoxelPortCardViewModel(control);
        await card.RefreshAsync();

        await card.RunActionAsync();

        Assert.Equal("Connected", card.StatusText);
        Assert.Contains("Traz", card.DetailText);
        Assert.False(card.ShowAction);
        Assert.True(card.ShowSignOut);
        Assert.Equal("https://accounts.voxelport.in/x", control.SeenUrl);
        Assert.False(card.IsBusy);

        await card.SignOutAsync();

        Assert.Equal("Not signed in", card.StatusText);
        Assert.False(card.ShowSignOut);
    }

    [Fact]
    public async Task AFailure_IsShownAndLeavesTheCardUsable()
    {
        var control = new FakeControl { Fail = "no network" };
        var card = new VoxelPortCardViewModel(control);

        await card.RefreshAsync();

        Assert.Equal("Could not check", card.StatusText);
        Assert.Equal("no network", card.DetailText);
        Assert.False(card.IsBusy);
        Assert.True(card.ShowAction);
    }

    [Fact]
    public void RunningTunnels_AreListedAndKeptCurrent()
    {
        var control = new FakeControl();
        var card = new VoxelPortCardViewModel(control);
        card.Attach();
        Assert.False(card.HasTunnels);

        control.Tunnels = new[] { new VoxelPortTunnelInfo("SMP", "play.voxelport.in:26001", null) };
        control.Raise();

        Assert.True(card.HasTunnels);
        Assert.Equal("play.voxelport.in:26001", Assert.Single(card.Tunnels).Address);

        card.Detach();
        control.Tunnels = Array.Empty<VoxelPortTunnelInfo>();
        control.Raise();
        Assert.True(card.HasTunnels);
    }

    [Fact]
    public void UseForNewServers_IsSaved()
    {
        var control = new FakeControl();
        var card = new VoxelPortCardViewModel(control);

        card.UseForNewServers = true;

        Assert.True(control.UseForNewServers);
    }

    [Fact]
    public void TheRegionForNewServers_IsOfferedAndSaved()
    {
        var control = new FakeControl();
        var card = new VoxelPortCardViewModel(control);

        Assert.Equal(new[] { "auto", "in", "eu", "la" }, card.Regions.Select(r => r.Key));
        Assert.Equal("auto", card.NewServerRegion);

        card.NewServerRegion = "la";

        Assert.Equal("la", control.NewServerRegion);
    }

    [Fact]
    public async Task PerksAndTheCustomAddress_FollowTheServerThatUsesTheAccount()
    {
        var control = new FakeControl();
        var card = new VoxelPortCardViewModel(control);
        card.Attach();
        Assert.False(card.CanChangeAddress);

        control.Tunnels = new[] { new VoxelPortTunnelInfo("SMP", "play.voxelport.in:26001", null, Primary: true) };
        control.Rank = "supporter_plus";
        control.Raise();

        Assert.True(card.CanChangeAddress);
        Assert.Contains("voice chat", card.PerksText);

        card.AddressName = "bad name!";
        await card.ClaimAddressAsync();
        Assert.Empty(control.Asked);

        card.AddressName = " My-SMP ";
        await card.ClaimAddressAsync();
        await card.ReleaseAddressAsync();
        Assert.Equal(new string?[] { "my-smp", null }, control.Asked);
    }

    [Fact]
    public async Task TheVoxelPortId_IsShownSoARoleCanBeGivenToIt()
    {
        var control = new FakeControl();
        var card = new VoxelPortCardViewModel(control);
        Assert.False(card.HasVoxelPortId);

        await card.RefreshAsync();

        Assert.True(card.HasVoxelPortId);
        Assert.Equal("0123456789ab", card.VoxelPortId);
    }

    [Fact]
    public async Task AutomaticUpdates_AreOfferedAndTheVersionShown()
    {
        var control = new FakeControl { AutoUpdate = true, InstalledVersion = "1.0.0" };
        var card = new VoxelPortCardViewModel(control);

        await card.RefreshAsync();

        Assert.True(card.AutoUpdate);
        Assert.Equal("Agent 1.0.0", card.VersionText);

        card.AutoUpdate = false;

        Assert.False(control.AutoUpdate);
    }

    private sealed class FakeControl : IVoxelPortControl
    {
        public bool AutoUpdate { get; set; }
        public string? InstalledVersion { get; set; }
        public string? Rank { get; set; }
        public string? Message { get; set; }
        public List<string?> Asked { get; } = new();

        public Task<bool> ChangeAddressAsync(string? name)
        {
            Asked.Add(name);
            return Task.FromResult(true);
        }

        public string NewServerRegion { get; set; } = "auto";
        public bool IsInstalled { get; set; } = true;
        public string? Fail { get; set; }
        public bool SignedIn { get; set; }
        public int AccountCalls { get; private set; }
        public string? SeenUrl { get; private set; }
        public bool UseForNewServers { get; set; }
        public IReadOnlyList<VoxelPortTunnelInfo> Tunnels { get; set; } = Array.Empty<VoxelPortTunnelInfo>();
        public event Action? TunnelsChanged;

        public void Raise() => TunnelsChanged?.Invoke();

        public Task InstallAsync(IProgress<DownloadProgress>? progress, CancellationToken token)
        {
            IsInstalled = true;
            return Task.CompletedTask;
        }

        public Task<VoxelPortAccountStatus> AccountAsync(VoxelPortAccountCommand command, Action<string>? onSignInUrl, CancellationToken token)
        {
            AccountCalls++;
            if (Fail != null)
            {
                throw new InvalidOperationException(Fail);
            }

            if (command == VoxelPortAccountCommand.SignIn)
            {
                onSignInUrl?.Invoke("https://accounts.voxelport.in/x");
                SeenUrl = "https://accounts.voxelport.in/x";
                SignedIn = true;
            }
            else if (command == VoxelPortAccountCommand.SignOut)
            {
                SignedIn = false;
            }

            return Task.FromResult(new VoxelPortAccountStatus(SignedIn, SignedIn, SignedIn ? "Traz" : null, "0123456789ab"));
        }
    }
}
