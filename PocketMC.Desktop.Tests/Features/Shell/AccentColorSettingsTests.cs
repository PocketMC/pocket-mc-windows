using PocketMC.Infrastructure.Configuration;
using System.Text.Json;
using System.Windows.Media;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Shell;
using PocketMC.Domain.Models;

namespace PocketMC.Desktop.Tests.Features.Shell;

public sealed class AccentColorSettingsTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void NewSettings_DefaultToCustomGreenAccent()
    {
        var settings = new AppSettings();

        Assert.Equal(AccentColorService.CustomMode, settings.AccentColorMode);
        Assert.Equal("#008B00", settings.CustomAccentColor);
    }

    [Theory]
    [InlineData("#E3008C", 0xE3, 0x00, 0x8C, "#E3008C")]
    [InlineData("ca5010", 0xCA, 0x50, 0x10, "#CA5010")]
    public void TryParseHexColor_AcceptsSixDigitRgbHex(string input, byte red, byte green, byte blue, string normalized)
    {
        bool parsed = AccentColorService.TryParseHexColor(input, out Color color, out string normalizedHex);

        Assert.True(parsed);
        Assert.Equal(Color.FromRgb(red, green, blue), color);
        Assert.Equal(normalized, normalizedHex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("ZZZZZZ")]
    [InlineData("#12-456")]
    public void TryParseHexColor_RejectsInvalidHex(string input)
    {
        bool parsed = AccentColorService.TryParseHexColor(input, out _, out string normalizedHex);

        Assert.False(parsed);
        Assert.Equal(string.Empty, normalizedHex);
    }

    [Fact]
    public void SettingsManager_PersistsCustomAccentAsPlainNonSecretSetting()
    {
        Directory.CreateDirectory(_tempDirectory);
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");
        var settings = new AppSettings
        {
            AccentColorMode = AccentColorService.CustomMode,
            CustomAccentColor = "#CA5010"
        };

        new SettingsManager(settingsPath).Save(settings);

        string persisted = File.ReadAllText(settingsPath);
        Assert.Contains("\"AccentColorMode\": \"Custom\"", persisted);
        Assert.Contains("\"CustomAccentColor\": \"#CA5010\"", persisted);
        Assert.DoesNotContain("dpapi:v1:#CA5010", persisted, StringComparison.Ordinal);

        AppSettings loaded = new SettingsManager(settingsPath).Load();
        Assert.Equal(AccentColorService.CustomMode, loaded.AccentColorMode);
        Assert.Equal("#CA5010", loaded.CustomAccentColor);
    }

    [Fact]
    public void DeserializedLegacySettings_DefaultToCustomGreenAccent()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("{}");

        Assert.NotNull(settings);
        Assert.Equal(AccentColorService.CustomMode, settings!.AccentColorMode);
        Assert.Equal("#008B00", settings.CustomAccentColor);
    }

    [Fact]
    public void TryParseWindowsAccentPaletteBytes_ReadsLight2ForDarkThemeAndDarkForLightTheme()
    {
        // Mirrors Windows 11 Registry AccentPalette slots:
        // [0]=Light3, [1]=Light2 (#D0B3DB), [2]=Light1, [3]=Accent, [4]=Dark1, [5]=Dark2, [6]=Dark3, [7]=Extra
        byte[] raw =
        [
            0xEB, 0xD4, 0xF0, 0x00,
            0xD0, 0xB3, 0xDB, 0x00,
            0xA0, 0x79, 0xB7, 0x00,
            0x8E, 0x63, 0xA9, 0x00,
            0x75, 0x4D, 0x8E, 0x00,
            0x55, 0x32, 0x6C, 0x00,
            0x30, 0x12, 0x45, 0x00,
            0x88, 0x17, 0x98, 0x00
        ];

        bool parsed = AccentColorService.TryParseWindowsAccentPaletteBytes(raw, out WindowsAccentPalette palette);

        Assert.True(parsed);
        Assert.Equal(Color.FromRgb(0xD0, 0xB3, 0xDB), palette.Light2);
        Assert.Equal(Color.FromRgb(0x8E, 0x63, 0xA9), palette.Accent);
        Assert.Equal(Color.FromRgb(0xD0, 0xB3, 0xDB), AccentColorService.ResolveSystemPrimaryFill(palette, Wpf.Ui.Appearance.ApplicationTheme.Dark));
        Assert.Equal(Color.FromRgb(0x8E, 0x63, 0xA9), AccentColorService.ResolveSystemPrimaryFill(palette, Wpf.Ui.Appearance.ApplicationTheme.Light));
    }

    [Theory]
    [InlineData(0xD0, 0xB3, 0xDB, 0x00, 0x00, 0x00)] // Light lavender uses crisp black text
    [InlineData(0x00, 0x8B, 0x00, 0xFF, 0xFF, 0xFF)] // PocketMC Green uses crisp white text
    [InlineData(0x74, 0x4D, 0xA9, 0xFF, 0xFF, 0xFF)] // Purple uses crisp white text
    [InlineData(0x00, 0x3E, 0x92, 0xFF, 0xFF, 0xFF)] // Dark Blue uses crisp white text
    public void GetContrastForeground_MatchesWcagContrast(
        byte bgR, byte bgG, byte bgB,
        byte fgR, byte fgG, byte fgB)
    {
        Color foreground = AccentColorService.GetContrastForeground(Color.FromRgb(bgR, bgG, bgB));
        Assert.Equal(Color.FromRgb(fgR, fgG, fgB), foreground);
    }

    [Fact]
    public async Task ApplyCustomAccent_PopulatesAllControlAndButtonBrushesWithReadableForeground()
    {
        System.Windows.Application? usedApplication = null;
        await SharedWpfStaHost.RunAsync(() =>
        {
            var app = System.Windows.Application.Current!;
            app.VerifyAccess();
            usedApplication = app;
            // Preserve the shared resource state for other WPF tests.
            var original = app.Resources.Keys.Cast<object>()
                .ToDictionary(key => key, key => app.Resources[key]);
            var previousAccent = app.Resources["SystemAccentColor"] is Color color
                ? color : Wpf.Ui.Appearance.ApplicationAccentColorManager.SystemAccent;
            var appState = new PocketMC.Application.Services.Shell.ApplicationState();
            appState.Settings.WindowBackdrop = "FakeMica";
            appState.Settings.AccentColorMode = AccentColorService.CustomMode;
            appState.Settings.CustomAccentColor = "#744DA9";

            using var service = new AccentColorService(appState);
            try
            {
                service.ApplyCustomAccent(Color.FromRgb(0x74, 0x4D, 0xA9));
                Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), ((SolidColorBrush)app.Resources["AccentButtonForeground"]).Color);
                Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), ((SolidColorBrush)app.Resources["TextOnAccentFillColorPrimaryBrush"]).Color);
                Assert.Equal(Color.FromRgb(0x74, 0x4D, 0xA9), ((SolidColorBrush)app.Resources["AccentButtonBackground"]).Color);
                Assert.Equal(Color.FromRgb(0x74, 0x4D, 0xA9), ((SolidColorBrush)app.Resources["SystemAccentColorPrimaryBrush"]).Color);
                Assert.Equal(Color.FromRgb(0x74, 0x4D, 0xA9), ((SolidColorBrush)app.Resources["NavigationViewSelectionIndicatorForeground"]).Color);
                Assert.Equal(Color.FromRgb(0x74, 0x4D, 0xA9), ((SolidColorBrush)app.Resources["ToggleSwitchFillOn"]).Color);
                Assert.Equal(Color.FromRgb(0x74, 0x4D, 0xA9), ((SolidColorBrush)app.Resources["SliderThumbBackground"]).Color);
            }
            finally
            {
                service.ApplyCustomAccent(previousAccent);
                foreach (var key in app.Resources.Keys.Cast<object>().Where(key => !original.ContainsKey(key)).ToArray())
                    app.Resources.Remove(key);
                foreach (var entry in original)
                    app.Resources[entry.Key] = entry.Value;
            }
            return Task.CompletedTask;
        });

        // Regression: running the accent test must leave a live dispatcher for the
        // subsequent marketplace and settings tests, not a dead global Application.
        await SharedWpfStaHost.RunAsync(async () =>
        {
            await Task.Yield();
            Assert.Same(usedApplication, System.Windows.Application.Current);
            Assert.True(System.Windows.Application.Current!.Dispatcher.CheckAccess());
            Assert.False(System.Windows.Application.Current.Dispatcher.HasShutdownStarted);
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}


