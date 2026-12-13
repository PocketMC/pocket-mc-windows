using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Shell.Interfaces;
using Wpf.Ui.Controls;

using PocketMC.Application.Services.Shell;

namespace PocketMC.Desktop.Features.Shell
{
    public sealed class ShellVisualService : IShellVisualService, IDisposable
    {
        private const string SolidDarkFallback = "#FF242424";
        private const string AcrylicActiveTint = "#40202020";
        private const string MicaActiveTint = "#00000000";
        private const string SolidLightFallback = "#FFF7F7F7";
        private const string TransparentTint = "#00FFFFFF";
        private const int DwmUseImmersiveDarkMode = 20;
        private const int DwmUseImmersiveDarkModeBefore20H1 = 19;

        private readonly ApplicationState _applicationState;
        private readonly WallpaperMicaService _wallpaperMicaService;
        private readonly AccentColorService _accentColorService;
        private FluentWindow? _boundWindow;
        private bool _isWindowActive = true;

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public ShellVisualService(
            ApplicationState applicationState,
            AccentColorService accentColorService)
        {
            _applicationState = applicationState;
            _accentColorService = accentColorService;
            _wallpaperMicaService = new WallpaperMicaService();
        }

        public void Attach(FluentWindow window)
        {
            _boundWindow = window;
            ApplyTheme();
            // Do not call RequestMicaUpdate() here. Wait until the window handle is created (e.g., Loaded/Activated).
        }

        public void RequestMicaUpdate()
        {
            var window = _boundWindow;
            if (window == null) return;

            if (!window.Dispatcher.CheckAccess())
            {
                window.Dispatcher.Invoke(RequestMicaUpdate);
                return;
            }

            try
            {
                bool isLightMode = IsLightThemeConfigured();
                ApplyDwmDarkMode(window, isLightMode);

                string backdrop = _applicationState.Settings.WindowBackdrop ?? "Acrylic";

                if (!_isWindowActive)
                {
                    HideFakeMicaLayer(window);
                    string fallbackColor = backdrop.Equals("Light", StringComparison.OrdinalIgnoreCase) 
                        ? SolidLightFallback 
                        : SolidDarkFallback;
                    ApplySolidFallback(window, fallbackColor);
                    return;
                }

                // Native Mica/Acrylic handled by DWM (includes native inactive dimming)
                if (backdrop.Equals("Mica", StringComparison.OrdinalIgnoreCase) &&
                    OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    HideFakeMicaLayer(window);
                    window.Background = Brushes.Transparent;
                    if (window.WindowBackdropType == WindowBackdropType.Mica)
                        window.WindowBackdropType = WindowBackdropType.None;
                    window.WindowBackdropType = WindowBackdropType.Mica;

                    SetTintLayer(window, MicaActiveTint);
                    return;
                }

                if (backdrop.Equals("Acrylic", StringComparison.OrdinalIgnoreCase) &&
                    OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    HideFakeMicaLayer(window);
                    window.Background = Brushes.Transparent;
                    if (window.WindowBackdropType == WindowBackdropType.Acrylic)
                        window.WindowBackdropType = WindowBackdropType.None;
                    window.WindowBackdropType = WindowBackdropType.Acrylic;

                    SetTintLayer(window, AcrylicActiveTint);
                    return;
                }

                if (backdrop.Equals("Light", StringComparison.OrdinalIgnoreCase))
                {
                    HideFakeMicaLayer(window);
                    window.WindowBackdropType = WindowBackdropType.None;
                    window.Background = CreateBrush(SolidLightFallback);
                    SetTintLayer(window, TransparentTint);
                    return;
                }

                if (backdrop.Equals("FakeMica", StringComparison.OrdinalIgnoreCase))
                {
                    window.WindowBackdropType = WindowBackdropType.None;
                    window.Background = CreateBrush("#FF1A1A1A");
                    SetTintLayer(window, TransparentTint);

                    string? customImagePath = _applicationState.Settings.CustomBackgroundImagePath;
                    double blurRadius = _applicationState.Settings.WallpaperBlurRadius;
                    double tintOpacity = _applicationState.Settings.WallpaperTintOpacity;

                    if (!string.IsNullOrWhiteSpace(customImagePath) && ApplyFakeMicaLayerWithCustomImage(window, customImagePath, blurRadius, tintOpacity))
                    {
                        return;
                    }
                    ApplyFakeMicaLayer(window, blurRadius, tintOpacity);
                    return;
                }

                ApplySolidFallback(window, SolidDarkFallback);
            }
            catch
            {
                ApplySolidFallbackBestEffort(window);
            }
        }

        public void ApplyTheme()
        {
            var window = _boundWindow;
            if (window == null) return;

            if (!window.Dispatcher.CheckAccess())
            {
                window.Dispatcher.Invoke(ApplyTheme);
                return;
            }

            try
            {
                string backdrop = _applicationState.Settings.WindowBackdrop ?? "Acrylic";
                bool explicitLightMode = backdrop.Equals("Light", StringComparison.OrdinalIgnoreCase);

                var wpfUiBackdrop = Wpf.Ui.Controls.WindowBackdropType.None;
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    if (backdrop.Equals("Mica", StringComparison.OrdinalIgnoreCase))
                        wpfUiBackdrop = Wpf.Ui.Controls.WindowBackdropType.Mica;
                    else if (backdrop.Equals("Acrylic", StringComparison.OrdinalIgnoreCase))
                        wpfUiBackdrop = Wpf.Ui.Controls.WindowBackdropType.Acrylic;
                }

                Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
                    explicitLightMode
                        ? Wpf.Ui.Appearance.ApplicationTheme.Light
                        : Wpf.Ui.Appearance.ApplicationTheme.Dark,
                    wpfUiBackdrop,
                    updateAccent: false);

                // Synchronously re-apply the accent color so it overrides the default theme brushes immediately
                _accentColorService.ApplyCurrentAccent();

                ApplyDwmDarkMode(window, explicitLightMode);
                RefreshOpenDialogsTheme(window, explicitLightMode);
            }
            catch
            {
                // Visual polish should never block startup or server control.
            }
        }

        public void ClearWallpaperCache() => _wallpaperMicaService.ClearCachedBitmap();

        private bool IsLightThemeConfigured() =>
            string.Equals(_applicationState.Settings.WindowBackdrop, "Light", StringComparison.OrdinalIgnoreCase);

        private void RefreshOpenDialogsTheme(FluentWindow mainWindow, bool isLightMode)
        {
            var windows = System.Windows.Application.Current?.Windows;
            if (windows is null) return;

            foreach (Window openWindow in windows)
            {
                if (ReferenceEquals(openWindow, mainWindow) || openWindow is SplashWindow)
                {
                    continue;
                }

                if (openWindow is FluentWindow dialog)
                {
                    ApplyThemeToDialog(dialog);
                }
                else
                {
                    ApplyDwmDarkMode(openWindow, isLightMode);
                }
            }
        }

        public void SetWindowActive(bool isActive)
        {
            _isWindowActive = isActive;
            RequestMicaUpdate();
        }

        // ── Fake Mica Helpers ──────────────────────────────────────────

        private void ApplyFakeMicaLayer(FluentWindow window, double blurRadius, double tintOpacity)
        {
            try
            {
                var imageElement = window.FindName("WallpaperBlurLayer") as System.Windows.Controls.Image;
                var tintOverlay = window.FindName("WallpaperTintOverlay") as Border;
                if (imageElement == null || tintOverlay == null) return;

                _wallpaperMicaService.Apply(window, imageElement, tintOverlay, blurRadius, tintOpacity);
            }
            catch
            {
                // Non-critical — fall through silently
            }
        }

        private bool ApplyFakeMicaLayerWithCustomImage(FluentWindow window, string customImagePath, double blurRadius, double tintOpacity)
        {
            try
            {
                var imageElement = window.FindName("WallpaperBlurLayer") as System.Windows.Controls.Image;
                var tintOverlay = window.FindName("WallpaperTintOverlay") as Border;
                if (imageElement == null || tintOverlay == null) return false;

                return _wallpaperMicaService.ApplyCustomImage(window, imageElement, tintOverlay, customImagePath, blurRadius, tintOpacity);
            }
            catch
            {
                return false;
            }
        }

        private void HideFakeMicaLayer(FluentWindow window)
        {
            try
            {
                var imageElement = window.FindName("WallpaperBlurLayer") as System.Windows.Controls.Image;
                var tintOverlay = window.FindName("WallpaperTintOverlay") as Border;
                if (imageElement != null)
                {
                    _wallpaperMicaService.Detach(window, imageElement);
                }
                if (tintOverlay != null)
                {
                    tintOverlay.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        // ── Existing Helpers ──────────────────────────────────────────

        public void ApplyThemeToDialog(FluentWindow dialog)
        {
            if (!dialog.Dispatcher.CheckAccess())
            {
                dialog.Dispatcher.Invoke(() => ApplyThemeToDialog(dialog));
                return;
            }

            try
            {
                bool isLightMode = IsLightThemeConfigured();
                ApplyDwmDarkMode(dialog, isLightMode);

                // ApplyDwmDarkMode silently skips when the window is not loaded
                // (no HWND yet). Hook SourceInitialized to apply it as soon as
                // the native handle is created — this eliminates the white DWM
                // border that would otherwise flash on every dialog.
                if (!dialog.IsLoaded)
                {
                    dialog.SourceInitialized += (_, _) => ApplyDwmDarkMode(dialog, IsLightThemeConfigured());
                }

                string backdrop = _applicationState.Settings.WindowBackdrop ?? "Acrylic";

                if (backdrop.Equals("Mica", StringComparison.OrdinalIgnoreCase) &&
                    OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    dialog.Background = Brushes.Transparent;
                    dialog.WindowBackdropType = WindowBackdropType.Mica;
                    return;
                }

                if (backdrop.Equals("Acrylic", StringComparison.OrdinalIgnoreCase) &&
                    OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    dialog.Background = Brushes.Transparent;
                    dialog.WindowBackdropType = WindowBackdropType.Acrylic;
                    return;
                }

                dialog.WindowBackdropType = WindowBackdropType.None;

                if (backdrop.Equals("Light", StringComparison.OrdinalIgnoreCase))
                {
                    dialog.Background = CreateBrush(SolidLightFallback);
                    return;
                }

                dialog.Background = CreateBrush(SolidDarkFallback);
            }
            catch
            {
                dialog.Background = CreateBrush(SolidDarkFallback);
            }
        }

        private static void ApplyDwmDarkMode(Window window, bool isLightMode)
        {
            try
            {
                if (!window.IsLoaded) return;

                var helper = new WindowInteropHelper(window);
                if (helper.Handle == IntPtr.Zero) return;

                int isDark = isLightMode ? 0 : 1;
                int size = sizeof(int);
                DwmSetWindowAttribute(helper.Handle, DwmUseImmersiveDarkMode, ref isDark, size);
                DwmSetWindowAttribute(helper.Handle, DwmUseImmersiveDarkModeBefore20H1, ref isDark, size);
            }
            catch
            {
                // Best-effort only. Older Windows builds or hosted previews may reject this.
            }
        }

        private static void ApplySolidFallback(FluentWindow window, string color)
        {
            window.WindowBackdropType = WindowBackdropType.None;
            window.Background = CreateBrush(color);
            SetTintLayer(window, color);
        }

        private static void ApplySolidFallbackBestEffort(FluentWindow window)
        {
            try
            {
                ApplySolidFallback(window, SolidDarkFallback);
            }
            catch
            {
                // Nothing else to do; failures here must not crash the shell.
            }
        }

        private static void SetTintLayer(FluentWindow window, string color)
        {
            if (window.FindName("BackdropTintLayer") is Border tintLayer)
            {
                tintLayer.Background = CreateBrush(color);
            }
        }

        private static SolidColorBrush CreateBrush(string color)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)!);
            brush.Freeze();
            return brush;
        }

        public void Dispose()
        {
            _wallpaperMicaService.Dispose();
        }
    }
}
