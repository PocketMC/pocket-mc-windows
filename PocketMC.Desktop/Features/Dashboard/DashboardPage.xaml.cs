using PocketMC.Desktop.Infrastructure;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.OS;
using PocketMC.Desktop.Localization;

namespace PocketMC.Desktop.Features.Dashboard
{
    public partial class DashboardPage : Page
    {
        public DashboardViewModel ViewModel { get; }

        public DashboardPage(DashboardViewModel viewModel)
        {
            InitializeComponent();
            ViewModel = viewModel;
            DataContext = ViewModel;

            Loaded += DashboardPage_Loaded;
            Unloaded += DashboardPage_Unloaded;
            KeyDown += DashboardPage_KeyDown;
        }

        private void DashboardPage_Loaded(object sender, RoutedEventArgs e)
        {
            ScrollViewerHelper.EnableMouseWheelScrolling(this, DashboardScrollViewer);
            ViewModel.Activate();
        }

        private void DashboardPage_Unloaded(object sender, RoutedEventArgs e)
        {
            ScrollViewerHelper.DisableMouseWheelScrolling(this);
            ViewModel.Deactivate();
        }

        // Keep UI-specific visual handlers (like drag-drop visual effects, hover animations, scrollbar adjustments) here
        private void Page_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }

        private void Page_DragLeave(object sender, DragEventArgs e)
        { }

        private void Page_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                {
                    string zipPath = files[0];
                    if (zipPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        PocketMC.Desktop.Infrastructure.AppDialog.ShowInfo(L.T("Info"), L.T("Modpack import is now available from Server Settings > Mods."));
                    }
                }
            }
        }


        private void BtnNewInstance_Click(object sender, RoutedEventArgs e)
        {
            if (ViewModel is DashboardViewModel vm) vm.NewInstanceCommand.Execute(null);
        }

        private void BtnMoreOptions_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.ContextMenu != null)
            {
                btn.ContextMenu.DataContext = btn.DataContext;
                btn.ContextMenu.PlacementTarget = btn;
                btn.ContextMenu.IsOpen = true;
            }
        }

        private async void BtnCopyIp_Click(object sender, RoutedEventArgs e) =>
            await CopyAddressAsync(sender, vm => vm.HasTunnelAddress ? vm.TunnelAddress : null);

        private async void BtnCopyLanIp_Click(object sender, RoutedEventArgs e) =>
            await CopyAddressAsync(sender, vm => vm.HasLanAddress ? vm.LanAddressDisplayText : null);

        private async void BtnCopyNumericIp_Click(object sender, RoutedEventArgs e) =>
            await CopyAddressAsync(sender, vm => vm.HasNumericTunnelAddress ? vm.NumericTunnelAddress : null);

        private async void BtnCopyBedrockNumericIp_Click(object sender, RoutedEventArgs e) =>
            await CopyAddressAsync(sender, vm => vm.HasBedrockNumericTunnelAddress ? vm.BedrockNumericTunnelAddress : null);

        private async void BtnCopyBedrockIp_Click(object sender, RoutedEventArgs e) =>
            await CopyAddressAsync(sender, vm => vm.IsBedrockServer ? vm.TunnelAddress : vm.HasGeyser ? vm.BedrockTunnelAddress : null);

        private async Task CopyAddressAsync(object sender, Func<InstanceCardViewModel, string?> getAddress)
        {
            if (sender is not FrameworkElement element || element.DataContext is not InstanceCardViewModel vm)
                return;

            string? address = getAddress(vm);
            if (string.IsNullOrWhiteSpace(address))
            {
                ShowCopyError();
                return;
            }

            // The card, tunnel, or LAN address may change while another write holds the gate
            // or while a retry waits. Never place the old address on the clipboard.
            bool IsCurrent() => ReferenceEquals(element.DataContext, vm) &&
                string.Equals(getAddress(vm), address, StringComparison.Ordinal);

            bool copied = await ClipboardHelper.TrySetTextAsync(address, isCurrent: IsCurrent);
            if (!copied)
            {
                ShowCopyError();
                return;
            }

            if (IsCurrent())
                await ShowCopiedFeedback(element);
        }

        private static void ShowCopyError() =>
            AppDialog.ShowWarning(L.T("Clipboard Error"), L.T("Failed to copy. The clipboard may be locked by another application."));

        private async Task ShowCopiedFeedback(FrameworkElement element)
        {
            if (element is Wpf.Ui.Controls.Button btn)
            {
                if (btn.Tag?.ToString() == "Copying") return;
                btn.Tag = "Copying";

                var oldForeground = btn.Foreground;
                var oldIcon = btn.Icon;
                btn.Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Checkmark24);
                btn.Foreground = System.Windows.Media.Brushes.LimeGreen;

                await Task.Delay(1000);

                btn.Icon = oldIcon;
                btn.Foreground = oldForeground;
                btn.Tag = null;
            }
        }

        private void Card_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter || e.Key == Key.Space)
            {
                if (sender is FrameworkElement fe && fe.DataContext is InstanceCardViewModel vm)
                {
                    if (ViewModel.OpenConsoleCommand.CanExecute(vm))
                    {
                        ViewModel.OpenConsoleCommand.Execute(vm);
                        e.Handled = true;
                    }
                }
            }
        }

        private void DashboardPage_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5 || (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control))
            {
                if (ViewModel.RefreshInstancesCommand.CanExecute(null))
                {
                    ViewModel.RefreshInstancesCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }
    }
}
