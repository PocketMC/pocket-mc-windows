using System.Windows;
using System.Windows.Controls;
using PocketMC.Desktop.Infrastructure;
using Wpf.Ui.Controls;

namespace PocketMC.Desktop.Features.Tunnel;

public partial class OwnDomainWindow : FluentWindow
{
    private readonly CustomTunnelItem _item;

    public OwnDomainWindow(CustomTunnelItem item)
    {
        InitializeComponent();
        _item = item;
        TxtRecord.Text = CustomTunnelsViewModel.DnsText(item, string.Empty);
    }

    private void Domain_TextChanged(object sender, TextChangedEventArgs e) => TxtRecord.Text = CustomTunnelsViewModel.DnsText(_item, TxtDomain.Text);

    private async void Copy_Click(object sender, RoutedEventArgs e) => await ClipboardHelper.TrySetTextAsync(TxtRecord.Text);
}
