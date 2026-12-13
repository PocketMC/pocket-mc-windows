using PocketMC.Desktop.Localization;
using PocketMC.Infrastructure.Marketplace;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using PocketMC.Domain.Models;
using Wpf.Ui.Controls;

namespace PocketMC.Desktop.Features.Marketplace
{
    public partial class DependencyConfirmationWindow : FluentWindow
    {
        public DependencyConfirmationWindow(DependencyConfirmationViewModel viewModel)
        {
            DataContext = viewModel;
            InitializeComponent();
            viewModel.CloseRequested += () => Close();
            if (System.Windows.Application.Current is App app)
            {
                var visualService = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<PocketMC.Desktop.Features.Shell.Interfaces.IShellVisualService>(app.Services);
                visualService.ApplyThemeToDialog(this);
            }
        }

        public bool? ShowDialogWithResult()
        {
            ShowDialog();
            return (DataContext as DependencyConfirmationViewModel)?.Result;
        }
    }

    public class DependencySubtitleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not ResolvedDependency dep) return string.Empty;

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(dep.VersionName))
            {
                parts.Add(dep.VersionName.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(dep.FileName))
            {
                parts.Add(dep.FileName.Trim());
            }

            if (!string.IsNullOrWhiteSpace(dep.SelectedLoader))
            {
                parts.Add(dep.SelectedLoader.Trim());
            }

            if (!string.IsNullOrWhiteSpace(dep.MatchedMinecraftVersion))
            {
                parts.Add(dep.MatchedMinecraftVersion.Trim());
            }

            if (!string.IsNullOrWhiteSpace(dep.Provider))
            {
                parts.Add(dep.Provider.Trim());
            }

            return string.Join(" · ", parts);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class DependencyToolTipConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not ResolvedDependency dep) return null;

            var lines = new List<string>();
            if (!string.IsNullOrWhiteSpace(dep.FileName))
                lines.Add($"{L.T("File")}: {dep.FileName}");
            if (!string.IsNullOrWhiteSpace(dep.TargetLocation))
                lines.Add($"{L.T("Destination")}: {dep.TargetLocation}");
            if (!string.IsNullOrWhiteSpace(dep.Provider))
                lines.Add($"{L.T("Provider")}: {dep.Provider}");
            if (!string.IsNullOrWhiteSpace(dep.ProjectId))
                lines.Add($"{L.T("Project ID")}: {dep.ProjectId}");
            if (!string.IsNullOrWhiteSpace(dep.VersionId))
                lines.Add($"{L.T("Version ID")}: {dep.VersionId}");

            return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class DependencyBadgeTextConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not ResolvedDependency dep) return string.Empty;

            if (dep.Type == DependencyType.Incompatible) return L.T("Conflict");
            if (!string.IsNullOrEmpty(dep.Error)) return L.T("Unavailable");
            if (dep.IsAlreadyInstalled && !dep.IsSelected) return L.T("Installed");
            if (dep.IsRoot) return L.T("Selected");
            if (string.IsNullOrEmpty(dep.DownloadUrl)) return L.T("Skipped");

            return dep.Type switch
            {
                DependencyType.Required => L.T("Required"),
                DependencyType.Optional => L.T("Optional"),
                DependencyType.Embedded => L.T("Included"),
                _ => dep.Type.ToString()
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class DependencyBadgeBrushConverter : IValueConverter
    {
        private static readonly Brush ConflictBrush = CreateBrush(0x3D, 0x1D, 0x24);
        private static readonly Brush ConflictTextBrush = CreateBrush(0xF3, 0x8B, 0xA8);
        private static readonly Brush InstalledBrush = CreateBrush(0x18, 0x33, 0x26);
        private static readonly Brush InstalledTextBrush = CreateBrush(0xA6, 0xE3, 0xA1);
        private static readonly Brush RootBrush = CreateBrush(0x1B, 0x2B, 0x44);
        private static readonly Brush RootTextBrush = CreateBrush(0x89, 0xB4, 0xFA);
        private static readonly Brush WarningBrush = CreateBrush(0x36, 0x2B, 0x14);
        private static readonly Brush WarningTextBrush = CreateBrush(0xF9, 0xE2, 0xAF);
        private static readonly Brush NeutralBrush = CreateBrush(0x28, 0x2C, 0x36);
        private static readonly Brush NeutralTextBrush = CreateBrush(0xD4, 0xD8, 0xE0);

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool wantForeground = string.Equals(parameter as string, "Foreground", StringComparison.OrdinalIgnoreCase);
            if (value is not ResolvedDependency dep)
            {
                return wantForeground ? NeutralTextBrush : NeutralBrush;
            }

            if (dep.Type == DependencyType.Incompatible || !string.IsNullOrEmpty(dep.Error))
            {
                return wantForeground ? ConflictTextBrush : ConflictBrush;
            }
            if (dep.IsAlreadyInstalled && !dep.IsSelected)
            {
                return wantForeground ? InstalledTextBrush : InstalledBrush;
            }
            if (dep.IsRoot)
            {
                return wantForeground ? RootTextBrush : RootBrush;
            }
            if (string.IsNullOrEmpty(dep.DownloadUrl))
            {
                return wantForeground ? WarningTextBrush : WarningBrush;
            }

            return wantForeground ? NeutralTextBrush : NeutralBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();

        private static Brush CreateBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }

    public class DependencyCheckboxVisibleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not ResolvedDependency dep) return Visibility.Collapsed;
            bool canInteract = !string.IsNullOrEmpty(dep.DownloadUrl) && string.IsNullOrEmpty(dep.Error);
            bool showIcon = string.Equals(parameter as string, "Inverse", StringComparison.OrdinalIgnoreCase);
            return (canInteract ^ showIcon) ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class DependencyTargetBadgeVisibleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not ResolvedDependency dep) return Visibility.Collapsed;
            bool show = !string.IsNullOrWhiteSpace(dep.TargetLocation) &&
                        !dep.IsRoot &&
                        string.IsNullOrEmpty(dep.Error) &&
                        !string.IsNullOrEmpty(dep.DownloadUrl);
            return show ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }

    public class DependencyTypeToAppearanceConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is DependencyType type)
            {
                return type switch
                {
                    DependencyType.Required => ControlAppearance.Primary,
                    DependencyType.Optional => ControlAppearance.Secondary,
                    DependencyType.Incompatible => ControlAppearance.Danger,
                    DependencyType.Embedded => ControlAppearance.Info,
                    _ => ControlAppearance.Secondary
                };
            }
            return ControlAppearance.Secondary;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotImplementedException();
    }
}

