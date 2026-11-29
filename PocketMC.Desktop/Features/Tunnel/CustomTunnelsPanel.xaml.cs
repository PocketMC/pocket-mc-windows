using System.Windows;
using System.Windows.Controls;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Tunnel.VoxelPort;

namespace PocketMC.Desktop.Features.Tunnel;

public partial class CustomTunnelsPanel : UserControl
{
    private readonly CustomTunnelsViewModel _viewModel;
    private readonly TunnelLog _log;
    private readonly IDialogService _dialogService;
    private readonly IShellVisualService _visuals;

    public CustomTunnelsPanel(CustomTunnelRunner runner, TunnelLog log, IDialogService dialogService, IShellVisualService visuals, IAppDispatcher dispatcher)
    {
        InitializeComponent();
        _log = log;
        _dialogService = dialogService;
        _visuals = visuals;
        _viewModel = new CustomTunnelsViewModel(runner, action => dispatcher.Invoke(action));
        DataContext = _viewModel;
        Loaded += (_, _) => _viewModel.Attach();
        Unloaded += (_, _) => _viewModel.Detach();
    }

    private void Show(Window window)
    {
        window.Owner = System.Windows.Application.Current.MainWindow;
        _visuals.ApplyThemeToDialog((Wpf.Ui.Controls.FluentWindow)window);
        window.Show();
    }

    private void Create_Click(object sender, RoutedEventArgs e) => Show(new CreateVoxelPortTunnelWindow(_viewModel));

    private void Logs_Click(object sender, RoutedEventArgs e) =>
        Show(new TunnelLogWindow(new TunnelLogViewModel(_log, action => Dispatcher.BeginInvoke(action))));

    private static CustomTunnelItem? Item(object sender) => (sender as FrameworkElement)?.Tag as CustomTunnelItem;

    private async void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender)?.Address is string address)
        {
            await ClipboardHelper.TrySetTextAsync(address);
        }
    }

    private void Domain_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is CustomTunnelItem item)
        {
            Show(new OwnDomainWindow(item));
        }
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is CustomTunnelItem item)
        {
            await _viewModel.ToggleAsync(item.Id);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Item(sender) is CustomTunnelItem item &&
            await _dialogService.ShowDialogAsync("Delete Tunnel", $"Delete '{item.Name}'? Its address stops working.", DialogType.Warning, showCancel: true) == DialogResult.Yes)
        {
            await _viewModel.DeleteAsync(item.Id);
        }
    }
}
