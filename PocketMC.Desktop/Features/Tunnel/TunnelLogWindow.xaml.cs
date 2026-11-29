using System.Windows;
using System.Windows.Controls;
using PocketMC.Desktop.Infrastructure;
using Wpf.Ui.Controls;

namespace PocketMC.Desktop.Features.Tunnel;

public partial class TunnelLogWindow : FluentWindow
{
    private readonly TunnelLogViewModel _viewModel;

    public TunnelLogWindow(TunnelLogViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.Attach();
        Closed += (_, _) => viewModel.Detach();
    }

    private void Log_TextChanged(object sender, TextChangedEventArgs e) => TxtLog.ScrollToEnd();

    private async void Copy_Click(object sender, RoutedEventArgs e) => await ClipboardHelper.TrySetTextAsync(_viewModel.Text);

    private void Clear_Click(object sender, RoutedEventArgs e) => _viewModel.Clear();
}
