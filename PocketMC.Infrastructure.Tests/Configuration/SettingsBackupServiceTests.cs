using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Configuration;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Configuration;

public sealed class SettingsBackupServiceTests
{
    private readonly SettingsBackupService _service = new();

    [Fact]
    public void ExportPackage_OnlyIncludesSelectedCategories()
    {
        var settings = new AppSettings
        {
            AppRootPath = @"D:\PocketMC\Data",
            PlayitConfigDirectory = @"C:\Users\test\.playit",
            ExternalBackupDirectory = @"E:\Backups",
            WindowBackdrop = "Mica",
            AccentColorMode = "Custom",
            CustomAccentColor = "#FF0000",
            CurseForgeApiKey = "cf-api-key-12345",
            StartWithWindows = true,
            EnableServerOnlineNotifications = false,
            EnableAiSummarization = true,
            AiProvider = "Claude"
        };
        settings.AiApiKeys["Claude"] = "claude-secret-key";

        // User only selects Appearance and AI Settings (without AI API keys)
        var categories = new SettingsBackupCategories
        {
            IncludeAppBehavior = false,
            IncludeAppearance = true,
            IncludeStoragePaths = false,
            IncludeNotifications = false,
            IncludeAiConfiguration = true,
            IncludeAiApiKeys = false,
            IncludeCurseForgeApiKey = false,
            IncludeDiscord = false,
            IncludePlayitTunnel = false,
            IncludeCloudBackups = false,
            IncludeRemoteControl = false
        };

        var package = _service.CreateBackupPackage(settings, categories, "1.4.0");

        Assert.Null(package.AppBehavior);
        Assert.Null(package.StoragePaths);
        Assert.Null(package.Notifications);
        Assert.Null(package.CurseForge);
        Assert.Null(package.Discord);
        Assert.Null(package.PlayitTunnel);
        Assert.Null(package.CloudBackups);
        Assert.Null(package.RemoteControl);

        Assert.NotNull(package.Appearance);
        Assert.Equal("Mica", package.Appearance.WindowBackdrop);
        Assert.Equal("#FF0000", package.Appearance.CustomAccentColor);

        Assert.NotNull(package.AiConfiguration);
        Assert.Equal("Claude", package.AiConfiguration.AiProvider);
        Assert.True(package.AiConfiguration.EnableAiSummarization);
        Assert.Empty(package.AiConfiguration.AiApiKeys);
    }

    [Fact]
    public void ExportPackage_IncludesKeysAndPathsWhenSelectedByUser()
    {
        var settings = new AppSettings
        {
            AppRootPath = @"D:\CustomPath\PocketMC",
            CurseForgeApiKey = "my-secret-curseforge-key",
            DiscordApiKey = "my-discord-bot-key"
        };
        settings.AiApiKeys["Gemini"] = "gemini-test-key";

        var categories = new SettingsBackupCategories
        {
            IncludeStoragePaths = true,
            IncludeCurseForgeApiKey = true,
            IncludeAiConfiguration = true,
            IncludeAiApiKeys = true,
            IncludeDiscord = true
        };

        var package = _service.CreateBackupPackage(settings, categories);

        Assert.NotNull(package.StoragePaths);
        Assert.Equal(@"D:\CustomPath\PocketMC", package.StoragePaths.AppRootPath);

        Assert.NotNull(package.CurseForge);
        Assert.Equal("my-secret-curseforge-key", package.CurseForge.CurseForgeApiKey);

        Assert.NotNull(package.AiConfiguration);
        Assert.Equal("gemini-test-key", package.AiConfiguration.AiApiKeys["Gemini"]);

        Assert.NotNull(package.Discord);
        Assert.Equal("my-discord-bot-key", package.Discord.DiscordApiKey);
    }

    [Fact]
    public void RestoreFromPackage_SelectivelyMergesWithoutWipingUnselectedFields()
    {
        var currentSettings = new AppSettings
        {
            AppRootPath = @"D:\Current\PocketMC",
            CurseForgeApiKey = "existing-cf-key",
            WindowBackdrop = "Dark",
            AccentColorMode = "Automatic",
            StartWithWindows = false
        };
        currentSettings.AiApiKeys["Gemini"] = "existing-gemini-key";

        var backupPackage = new SettingsBackupPackage
        {
            AppBehavior = new AppBehaviorBackupData { StartWithWindows = true },
            Appearance = new AppearanceBackupData { WindowBackdrop = "Mica", AccentColorMode = "Custom", CustomAccentColor = "#123456" },
            StoragePaths = new StoragePathsBackupData { AppRootPath = @"E:\NewRoot\PocketMC" },
            CurseForge = new CurseForgeBackupData { CurseForgeApiKey = "backup-cf-key" }
        };

        // User ONLY wants to restore Appearance and AppBehavior
        var restoreCategories = new SettingsBackupCategories
        {
            IncludeAppBehavior = true,
            IncludeAppearance = true,
            IncludeStoragePaths = false, // Must NOT overwrite AppRootPath!
            IncludeCurseForgeApiKey = false, // Must NOT overwrite CurseForgeApiKey!
            IncludeAiConfiguration = false,
            IncludeAiApiKeys = false,
            IncludeNotifications = false,
            IncludeDiscord = false,
            IncludePlayitTunnel = false,
            IncludeCloudBackups = false,
            IncludeRemoteControl = false
        };

        var result = _service.RestoreFromPackage(currentSettings, backupPackage, restoreCategories);

        // Updated
        Assert.True(result.StartWithWindows);
        Assert.Equal("Mica", result.WindowBackdrop);
        Assert.Equal("Custom", result.AccentColorMode);
        Assert.Equal("#123456", result.CustomAccentColor);

        // Untouched and preserved
        Assert.Equal(@"D:\Current\PocketMC", result.AppRootPath);
        Assert.Equal("existing-cf-key", result.CurseForgeApiKey);
        Assert.Equal("existing-gemini-key", result.AiApiKeys["Gemini"]);
    }

    [Fact]
    public void RoundTrip_JsonSerializationAndDeserialization()
    {
        var settings = new AppSettings
        {
            AppRootPath = @"C:\PocketMC",
            WindowBackdrop = "FakeMica",
            CustomAccentColor = "#008B00",
            CurseForgeApiKey = "secret-cf",
            EnableDiscordRpc = true,
            EnableServerRebootNotifications = false,
            Language = "zh-CN",
            UseDownloadMirrors = true,
            CustomDownloadMirror = "https://mirror.example.com/{url}",
            DownloadThreads = 12,
            DownloadConcurrency = 5,
            UiScaling = 125,
            WallpaperBlurRadius = 48.5,
            WallpaperTintOpacity = 0.55,
            OllamaMode = "Cloud"
        };

        var categories = new SettingsBackupCategories();
        string json = _service.ExportToJson(settings, categories, "1.0.0");

        var deserialized = _service.DeserializePackage(json);
        Assert.Equal(1, deserialized.Version);
        Assert.Equal("1.0.0", deserialized.AppVersion);
        Assert.NotNull(deserialized.Appearance);
        Assert.Equal("#008B00", deserialized.Appearance.CustomAccentColor);
        Assert.Equal(125, deserialized.Appearance.UiScaling);
        Assert.Equal(48.5, deserialized.Appearance.WallpaperBlurRadius);
        Assert.Equal(0.55, deserialized.Appearance.WallpaperTintOpacity);
        Assert.NotNull(deserialized.StoragePaths);
        Assert.Equal(@"C:\PocketMC", deserialized.StoragePaths.AppRootPath);
        Assert.NotNull(deserialized.Notifications);
        Assert.False(deserialized.Notifications.EnableServerRebootNotifications);

        var restored = _service.RestoreFromPackage(new AppSettings(), deserialized, new SettingsBackupCategories());
        Assert.False(restored.EnableServerRebootNotifications);
        Assert.Equal("zh-CN", restored.Language);
        Assert.True(restored.UseDownloadMirrors);
        Assert.Equal("https://mirror.example.com/{url}", restored.CustomDownloadMirror);
        Assert.Equal(12, restored.DownloadThreads);
        Assert.Equal(5, restored.DownloadConcurrency);
        Assert.Equal(125, restored.UiScaling);
        Assert.Equal(48.5, restored.WallpaperBlurRadius);
        Assert.Equal(0.55, restored.WallpaperTintOpacity);
        Assert.Equal("Cloud", restored.OllamaMode);
    }

    [Fact]
    public void ExportPackage_DefaultsAppVersionFromAppConfigWhenOmitted()
    {
        var settings = new AppSettings();
        var categories = new SettingsBackupCategories();

        var package = _service.CreateBackupPackage(settings, categories);

        Assert.NotNull(package.AppVersion);
        Assert.Equal(AppConfig.AppVersion, package.AppVersion);
    }

    [Fact]
    public void RestoreLegacyVersionOneBackup_PreservesSelectedAppearanceAndWritesSectionedSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string settingsPath = Path.Combine(directory, "settings.json");
        try
        {
            var settingsManager = new SettingsManager(settingsPath);
            settingsManager.Save(new AppSettings
            {
                AppRootPath = @"D:\PocketMC\Instances",
                HasCompletedFirstLaunch = true,
                HasMigratedToGreenWallpaperBlurTheme = true,
                HasMigratedToDefaultImageWallpaper = true,
                WindowBackdrop = "Current",
                UiScaling = 125,
                WallpaperBlurRadius = 42.0,
                WallpaperTintOpacity = 0.6,
                OllamaMode = "Cloud"
            });

            const string legacyBackup = """
            {
              "Version": 1,
              "AppVersion": "1.2.0",
              "IncludedCategories": { "IncludeAppearance": true, "IncludeAiConfiguration": true, "IncludeAiApiKeys": true },
              "Appearance": {
                "WindowBackdrop": "Mica",
                "AccentColorMode": "Custom",
                "CustomAccentColor": "#123456",
                "CustomBackgroundImagePath": null
              },
              "AiConfiguration": {
                "AiProvider": "Gemini",
                "EnableAiSummarization": true,
                "AiApiKeys": { "Gemini": "legacy-backup-api-key" }
              }
            }
            """;

            SettingsBackupPackage package = _service.DeserializePackage(legacyBackup);
            SettingsBackupCategories categories = _service.GetAvailableCategories(package);
            AppSettings current = settingsManager.Load();
            AppSettings restored = _service.RestoreFromPackage(current, package, categories);
            settingsManager.Save(restored);

            AppSettings reloaded = settingsManager.Load();
            Assert.Equal("Mica", reloaded.WindowBackdrop);
            Assert.Equal("Custom", reloaded.AccentColorMode);
            Assert.Equal("#123456", reloaded.CustomAccentColor);
            Assert.True(reloaded.HasMigratedToGreenWallpaperBlurTheme);
            Assert.True(reloaded.HasMigratedToDefaultImageWallpaper);
            Assert.Equal("legacy-backup-api-key", reloaded.AiApiKeys["Gemini"]);
            Assert.Equal(@"D:\PocketMC\Instances", reloaded.AppRootPath);
            Assert.Equal(125, reloaded.UiScaling);
            Assert.Equal(42.0, reloaded.WallpaperBlurRadius);
            Assert.Equal(0.6, reloaded.WallpaperTintOpacity);
            Assert.Equal("Cloud", reloaded.OllamaMode);

            JsonObject persisted = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
            Assert.Equal(SettingsDocumentCodec.CurrentFormatVersion, persisted[SettingsDocumentCodec.FormatVersionProperty]!.GetValue<int>());
            Assert.Equal("Mica", persisted["appearance"]!["windowBackdrop"]!.GetValue<string>());
            Assert.DoesNotContain("legacy-backup-api-key", persisted.ToJsonString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void DeserializePackage_RejectsUnsupportedFutureVersion()
    {
        const string futureBackup = """
        {
          "Version": 2,
          "Appearance": { "WindowBackdrop": "Mica" }
        }
        """;

        Assert.Throws<JsonException>(() => _service.DeserializePackage(futureBackup));
    }
}
