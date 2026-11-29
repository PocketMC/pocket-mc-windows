using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PocketMC.Desktop.Infrastructure;

namespace PocketMC.Desktop.Features.Tunnel;

public partial class VoxelPortCard : UserControl
{
    private const string DiscordInvite = "https://discord.gg/JAUfmey2fP";

    private readonly VoxelPortCardViewModel _viewModel;

    public VoxelPortCard(VoxelPortCardViewModel viewModel, CustomTunnelsPanel? customTunnels = null)
    {
        InitializeComponent();
        CustomTunnelsHost.Content = customTunnels;
        _viewModel = viewModel;
        DataContext = viewModel;
        Loaded += async (_, _) =>
        {
            _viewModel.Attach();
            await _viewModel.RefreshAsync();
        };
        Unloaded += (_, _) => _viewModel.Detach();
    }

    private async void Action_Click(object sender, RoutedEventArgs e) => await _viewModel.RunActionAsync();

    private async void SignOut_Click(object sender, RoutedEventArgs e) => await _viewModel.SignOutAsync();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await _viewModel.RefreshAsync();

    private async void Claim_Click(object sender, RoutedEventArgs e) => await _viewModel.ClaimAddressAsync();

    private async void Release_Click(object sender, RoutedEventArgs e) => await _viewModel.ReleaseAddressAsync();

    private void Cancel_Click(object sender, RoutedEventArgs e) => _viewModel.Cancel();

    private void Discord_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(DiscordInvite) { UseShellExecute = true });

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string address })
        {
            await ClipboardHelper.TrySetTextAsync(address);
        }
    }
}
