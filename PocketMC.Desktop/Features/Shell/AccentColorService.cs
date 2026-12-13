using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PocketMC.Application.Services.Shell;
using Wpf.Ui.Appearance;

namespace PocketMC.Desktop.Features.Shell;

public readonly record struct WindowsAccentPalette(
    Color Accent,
    Color Light1,
    Color Light2,
    Color Light3,
    Color Dark1,
    Color Dark2,
    Color Dark3);

public sealed class AccentColorService : IDisposable
{
    public const string AutomaticMode = "Automatic";
    public const string CustomMode = "Custom";
    public const string DefaultCustomAccentColor = "#008B00";

    private static readonly Color FallbackSystemAccent = Color.FromRgb(0x00, 0x78, 0xD4);
    private readonly ApplicationState _applicationState;
    private bool _disposed;

    public event Action<Color>? AccentChanged;
    public static event Action<Color>? GlobalAccentChanged;

    public AccentColorService(ApplicationState applicationState)
    {
        _applicationState = applicationState;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public void ApplyCurrentAccent()
    {
        var settings = _applicationState.Settings;
        if (IsCustomMode(settings.AccentColorMode) &&
            TryParseHexColor(settings.CustomAccentColor, out Color customColor, out _))
        {
            ApplyCustomAccent(customColor);
            return;
        }

        ApplySystemAccent();
    }

    public void ApplyCustomAccent(Color color)
    {
        ApplicationTheme theme = GetEffectiveTheme();
        Color effective = ApplyCustomPaletteResources(color, theme);
        NotifyAccentChanged(effective);
    }

    public void ApplySystemAccent()
    {
        ApplicationTheme theme = GetEffectiveTheme();
        WindowsAccentPalette palette = GetSystemAccentPalette();
        Color effective = ApplySystemPaletteResources(palette, theme);
        NotifyAccentChanged(effective);
    }

    /// <summary>
    /// Re-applies the current accent to application resources.
    /// Call this after any operation that may have reset the accent resources
    /// (e.g., new FluentWindow initialization, theme dictionary reload).
    /// </summary>
    public void ReassertAccent()
    {
        ApplicationTheme theme = GetEffectiveTheme();
        var settings = _applicationState.Settings;
        if (IsCustomMode(settings.AccentColorMode) &&
            TryParseHexColor(settings.CustomAccentColor, out Color customColor, out _))
        {
            ApplyCustomPaletteResources(customColor, theme);
            return;
        }

        WindowsAccentPalette palette = GetSystemAccentPalette();
        ApplySystemPaletteResources(palette, theme);
    }

    public Color GetCurrentAccentColor()
    {
        ApplicationTheme theme = GetEffectiveTheme();
        var settings = _applicationState.Settings;
        if (IsCustomMode(settings.AccentColorMode) &&
            TryParseHexColor(settings.CustomAccentColor, out Color customColor, out _))
        {
            return ResolveCustomPrimaryFill(customColor, theme);
        }

        WindowsAccentPalette palette = GetSystemAccentPalette();
        return ResolveSystemPrimaryFill(palette, theme);
    }

    public static bool IsCustomMode(string? mode) =>
        string.Equals(mode, CustomMode, StringComparison.OrdinalIgnoreCase);

    public static bool TryParseHexColor(string? value, out Color color, out string normalizedHex)
    {
        color = default;
        normalizedHex = string.Empty;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string hex = value.Trim();
        if (hex.StartsWith("#", StringComparison.Ordinal))
        {
            hex = hex[1..];
        }

        if (hex.Length != 6 || hex.Any(c => !Uri.IsHexDigit(c)))
        {
            return false;
        }

        byte red = byte.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte green = byte.Parse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte blue = byte.Parse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        color = Color.FromRgb(red, green, blue);
        normalizedHex = "#" + hex.ToUpperInvariant();
        return true;
    }

    public static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static bool TryParseWindowsAccentPaletteBytes(byte[]? paletteBytes, out WindowsAccentPalette palette)
    {
        palette = default;
        if (paletteBytes is null || paletteBytes.Length < 28)
        {
            return false;
        }

        // Windows stores Explorer\Accent\AccentPalette as 8 RGBA entries:
        // [0]=Light3, [1]=Light2, [2]=Light1, [3]=Accent, [4]=Dark1, [5]=Dark2, [6]=Dark3
        palette = new WindowsAccentPalette(
            Accent: ReadPaletteEntry(paletteBytes, 3),
            Light1: ReadPaletteEntry(paletteBytes, 2),
            Light2: ReadPaletteEntry(paletteBytes, 1),
            Light3: ReadPaletteEntry(paletteBytes, 0),
            Dark1: ReadPaletteEntry(paletteBytes, 4),
            Dark2: ReadPaletteEntry(paletteBytes, 5),
            Dark3: ReadPaletteEntry(paletteBytes, 6));
        return true;
    }

    public static Color GetContrastForeground(Color background) =>
        GetRelativeLuminance(background) > 0.30
            ? Color.FromRgb(0x00, 0x00, 0x00)
            : Color.FromRgb(0xFF, 0xFF, 0xFF);

    public static double GetRelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(color.R)) +
               (0.7152 * Linearize(color.G)) +
               (0.0722 * Linearize(color.B));
    }

    internal static WindowsAccentPalette BuildDerivedPalette(Color baseAccent) =>
        new(
            Accent: baseAccent,
            Light1: Blend(baseAccent, Colors.White, 0.25),
            Light2: Blend(baseAccent, Colors.White, 0.45),
            Light3: Blend(baseAccent, Colors.White, 0.65),
            Dark1: Blend(baseAccent, Colors.Black, 0.18),
            Dark2: Blend(baseAccent, Colors.Black, 0.35),
            Dark3: Blend(baseAccent, Colors.Black, 0.55));

    internal static Color ResolveSystemPrimaryFill(WindowsAccentPalette palette, ApplicationTheme theme)
    {
        if (theme == ApplicationTheme.Light)
        {
            return GetRelativeLuminance(palette.Accent) > 0.42 ? palette.Dark1 : palette.Accent;
        }

        // Windows 11 Dark theme renders primary accent surfaces (Quick Settings, buttons, sliders) with AccentLight2.
        return palette.Light2;
    }

    internal static Color ResolveCustomPrimaryFill(Color customColor, ApplicationTheme theme)
    {
        if (theme == ApplicationTheme.Dark && GetRelativeLuminance(customColor) < 0.05)
        {
            return Blend(customColor, Colors.White, 0.18);
        }

        return customColor;
    }

    private ApplicationTheme GetEffectiveTheme()
    {
        string backdrop = _applicationState.Settings.WindowBackdrop ?? string.Empty;
        if (backdrop.Equals("Light", StringComparison.OrdinalIgnoreCase))
        {
            return ApplicationTheme.Light;
        }

        var current = ApplicationThemeManager.GetAppTheme();
        return current == ApplicationTheme.Light ? ApplicationTheme.Light : ApplicationTheme.Dark;
    }

    private Color ApplySystemPaletteResources(WindowsAccentPalette palette, ApplicationTheme theme)
    {
        Color primaryFill = ResolveSystemPrimaryFill(palette, theme);
        Color hoverFill;
        Color pressedFill;
        Color accentText;
        Color accentTextSecondary;

        if (theme == ApplicationTheme.Light)
        {
            hoverFill = Blend(primaryFill, palette.Dark2, 0.35);
            pressedFill = palette.Dark2;
            accentText = GetRelativeLuminance(palette.Dark1) > 0.28 ? palette.Dark2 : palette.Dark1;
            accentTextSecondary = palette.Dark2;
        }
        else
        {
            hoverFill = Blend(primaryFill, palette.Light1, 0.14);
            pressedFill = Blend(primaryFill, palette.Light1, 0.32);
            accentText = EnsureMinLuminanceOnDark(palette.Light2, 0.28);
            accentTextSecondary = palette.Light3;
        }

        // Let WPF-UI synchronize its internal state, then overwrite all resource colors/brushes
        // consistently (WPF-UI misses AccentButtonBackground/Foreground, TextOnAccentFillColorPrimaryBrush, etc.).
        ApplicationAccentColorManager.Apply(palette.Accent, theme, false);
        ApplyResourceTokens(
            baseAccent: palette.Accent,
            primaryFill: primaryFill,
            hoverFill: hoverFill,
            pressedFill: pressedFill,
            accentText: accentText,
            accentTextSecondary: accentTextSecondary);
        return primaryFill;
    }

    private Color ApplyCustomPaletteResources(Color customColor, ApplicationTheme theme)
    {
        Color primaryFill = ResolveCustomPrimaryFill(customColor, theme);
        Color hoverFill = theme == ApplicationTheme.Dark
            ? Blend(primaryFill, Colors.White, 0.12)
            : Blend(primaryFill, Colors.Black, 0.12);
        Color pressedFill = theme == ApplicationTheme.Dark
            ? Blend(primaryFill, Colors.Black, 0.14)
            : Blend(primaryFill, Colors.Black, 0.22);

        Color accentText = theme == ApplicationTheme.Dark
            ? EnsureMinLuminanceOnDark(customColor, 0.26)
            : EnsureMaxLuminanceOnLight(customColor, 0.24);
        Color accentTextSecondary = theme == ApplicationTheme.Dark
            ? Blend(accentText, Colors.White, 0.18)
            : Blend(accentText, Colors.Black, 0.15);

        ApplicationAccentColorManager.Apply(customColor, theme, false);
        ApplyResourceTokens(
            baseAccent: customColor,
            primaryFill: primaryFill,
            hoverFill: hoverFill,
            pressedFill: pressedFill,
            accentText: accentText,
            accentTextSecondary: accentTextSecondary);
        return primaryFill;
    }

    private static void ApplyResourceTokens(
        Color baseAccent,
        Color primaryFill,
        Color hoverFill,
        Color pressedFill,
        Color accentText,
        Color accentTextSecondary)
    {
        var resources = System.Windows.Application.Current?.Resources;
        if (resources is null)
        {
            return;
        }

        Color onAccent = GetContrastForeground(primaryFill);
        Color onAccentSecondary = onAccent == Colors.Black
            ? Color.FromArgb(0xB3, 0x00, 0x00, 0x00)
            : Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF);

        // Color tokens
        resources["SystemAccentColor"] = baseAccent;
        resources["SystemAccentColorPrimary"] = primaryFill;
        resources["SystemAccentColorSecondary"] = hoverFill;
        resources["SystemAccentColorTertiary"] = pressedFill;
        resources["SystemFillColorAttention"] = primaryFill;
        resources["TextOnAccentFillColorPrimary"] = onAccent;
        resources["TextOnAccentFillColorSecondary"] = onAccentSecondary;
        resources["TextOnAccentFillColorSelectedText"] = onAccent;

        // Frozen SolidColorBrush tokens used across WPF-UI Dark/Light dictionaries & PocketMC XAML
        var primaryBrush = CreateFrozenBrush(primaryFill);
        var hoverBrush = CreateFrozenBrush(hoverFill);
        var pressedBrush = CreateFrozenBrush(pressedFill);
        var selectedTextBgBrush = CreateFrozenBrush(baseAccent);
        var textBrush = CreateFrozenBrush(accentText);
        var textSecondaryBrush = CreateFrozenBrush(accentTextSecondary);
        var onAccentBrush = CreateFrozenBrush(onAccent);
        var onAccentSecondaryBrush = CreateFrozenBrush(onAccentSecondary);

        resources["SystemAccentBrush"] = primaryBrush;
        resources["SystemAccentColorPrimaryBrush"] = primaryBrush;
        resources["SystemAccentColorSecondaryBrush"] = hoverBrush;
        resources["SystemAccentColorTertiaryBrush"] = pressedBrush;
        resources["SystemFillColorAttentionBrush"] = primaryBrush;

        resources["AccentFillColorDefaultBrush"] = primaryBrush;
        resources["AccentFillColorSecondaryBrush"] = hoverBrush;
        resources["AccentFillColorTertiaryBrush"] = pressedBrush;
        resources["AccentFillColorSelectedTextBackgroundBrush"] = selectedTextBgBrush;

        resources["AccentTextFillColorPrimaryBrush"] = textBrush;
        resources["AccentTextFillColorSecondaryBrush"] = textSecondaryBrush;
        resources["AccentTextFillColorTertiaryBrush"] = hoverBrush;

        resources["TextOnAccentFillColorPrimaryBrush"] = onAccentBrush;
        resources["TextOnAccentFillColorSecondaryBrush"] = onAccentSecondaryBrush;
        resources["TextOnAccentFillColorSelectedTextBrush"] = onAccentBrush;

        resources["AccentButtonBackground"] = primaryBrush;
        resources["AccentButtonBackgroundPointerOver"] = hoverBrush;
        resources["AccentButtonBackgroundPressed"] = pressedBrush;
        resources["AccentButtonForeground"] = onAccentBrush;
        resources["AccentButtonForegroundPointerOver"] = onAccentBrush;
        resources["AccentButtonForegroundPressed"] = onAccentSecondaryBrush;

        resources["ToggleSwitchFillOn"] = primaryBrush;
        resources["ToggleSwitchFillOnPointerOver"] = hoverBrush;
        resources["ToggleSwitchStrokeOn"] = primaryBrush;
        resources["ToggleSwitchStrokeOnPointerOver"] = hoverBrush;
        resources["ToggleSwitchKnobFillOn"] = onAccentBrush;
        resources["ToggleSwitchKnobFillOnPointerOver"] = onAccentBrush;
        resources["ToggleSwitchKnobFillOnPressed"] = onAccentBrush;

        resources["SliderThumbBackground"] = primaryBrush;
        resources["SliderThumbBackgroundPointerOver"] = hoverBrush;

        resources["CheckBoxCheckBackgroundFillChecked"] = primaryBrush;
        resources["CheckBoxCheckBackgroundFillCheckedPointerOver"] = hoverBrush;
        resources["CheckBoxCheckBorderBrush"] = primaryBrush;
        resources["CheckBoxCheckGlyphForeground"] = onAccentBrush;

        resources["NavigationViewSelectionIndicatorForeground"] = primaryBrush;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color ReadPaletteEntry(byte[] bytes, int index)
    {
        int offset = index * 4;
        return Color.FromRgb(bytes[offset], bytes[offset + 1], bytes[offset + 2]);
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0.0, 1.0);
        byte r = (byte)Math.Round(from.R + ((to.R - from.R) * amount));
        byte g = (byte)Math.Round(from.G + ((to.G - from.G) * amount));
        byte b = (byte)Math.Round(from.B + ((to.B - from.B) * amount));
        return Color.FromRgb(r, g, b);
    }

    private static Color EnsureMinLuminanceOnDark(Color color, double minLuminance)
    {
        if (GetRelativeLuminance(color) >= minLuminance)
        {
            return color;
        }

        Color candidate = color;
        for (int step = 1; step <= 10; step++)
        {
            candidate = Blend(color, Colors.White, step * 0.08);
            if (GetRelativeLuminance(candidate) >= minLuminance)
            {
                return candidate;
            }
        }

        return candidate;
    }

    private static Color EnsureMaxLuminanceOnLight(Color color, double maxLuminance)
    {
        if (GetRelativeLuminance(color) <= maxLuminance)
        {
            return color;
        }

        Color candidate = color;
        for (int step = 1; step <= 10; step++)
        {
            candidate = Blend(color, Colors.Black, step * 0.08);
            if (GetRelativeLuminance(candidate) <= maxLuminance)
            {
                return candidate;
            }
        }

        return candidate;
    }

    private static WindowsAccentPalette GetSystemAccentPalette()
    {
        try
        {
            var ui = new Windows.UI.ViewManagement.UISettings();
            static Color ToMediaColor(Windows.UI.Color c) => Color.FromRgb(c.R, c.G, c.B);

            Color accent = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent));
            Color light1 = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentLight1));
            Color light2 = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentLight2));
            Color light3 = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentLight3));
            Color dark1 = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentDark1));
            Color dark2 = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentDark2));
            Color dark3 = ToMediaColor(ui.GetColorValue(Windows.UI.ViewManagement.UIColorType.AccentDark3));

            return new WindowsAccentPalette(accent, light1, light2, light3, dark1, dark2, dark3);
        }
        catch
        {
            // Fallback to Explorer AccentPalette registry
        }

        try
        {
            using RegistryKey? accentKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (accentKey?.GetValue("AccentPalette") is byte[] paletteBytes &&
                TryParseWindowsAccentPaletteBytes(paletteBytes, out WindowsAccentPalette regPalette))
            {
                return regPalette;
            }
        }
        catch
        {
            // Fallback to WPF-UI colorization query
        }

        return BuildDerivedPalette(GetSystemAccentColor());
    }

    private static Color GetSystemAccentColor()
    {
        try
        {
            return ApplicationAccentColorManager.GetColorizationColor();
        }
        catch
        {
            try
            {
                return ApplicationAccentColorManager.SystemAccent;
            }
            catch
            {
                return FallbackSystemAccent;
            }
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.Color &&
            e.Category != UserPreferenceCategory.General)
        {
            return;
        }

        if (IsCustomMode(_applicationState.Settings.AccentColorMode))
        {
            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher?.CheckAccess() == false)
        {
            dispatcher.BeginInvoke(ApplyCurrentAccent);
        }
        else
        {
            ApplyCurrentAccent();
        }
    }

    private void NotifyAccentChanged(Color color)
    {
        AccentChanged?.Invoke(color);
        GlobalAccentChanged?.Invoke(color);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _disposed = true;
    }
}

