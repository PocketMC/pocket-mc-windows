using System.Windows;
using Wpf.Ui.Controls;

namespace PocketMC.Desktop.Features.Tunnel;

public partial class CreateVoxelPortTunnelWindow : FluentWindow
{
    private readonly CustomTunnelsViewModel _viewModel;

    public CreateVoxelPortTunnelWindow(CustomTunnelsViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        // Starting can take a while the first time: one press only.
        BtnCreate.IsEnabled = false;
        if (await _viewModel.CreateAsync())
        {
            Close();
            return;
        }

        BtnCreate.IsEnabled = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
