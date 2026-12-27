using PocketMC.Infrastructure.Configuration;
using PocketMC.Domain.Models;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PocketMC.Infrastructure.Tests.Configuration;

/// <summary>
/// Regression tests for user-visible "settings reset on restart" bugs:
/// - Load() must not rewrite or mutate current-format settings (e.g. forced DiscordRpc flips).
/// - Undecryptable DPAPI blobs must survive Load→Save cycles instead of being dropped.
/// </summary>
public sealed class SettingsManagerPersistenceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Load_CurrentFormatFile_IsReadOnlyAndDoesNotRewriteTheFile()
    {
        Directory.CreateDirectory(_tempDirectory);
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");
        var manager = new SettingsManager(settingsPath);

        var seed = new AppSettings
        {
            AppRootPath = @"D:\PocketMC\Instances",
            HasMigratedToGreenWallpaperBlurTheme = true,
            HasMigratedToDefaultImageWallpaper = true
        };
        manager.Save(seed);

        string beforeLoad = File.ReadAllText(settingsPath);

        AppSettings loaded = manager.Load();

        Assert.Equal(@"D:\PocketMC\Instances", loaded.AppRootPath);
        Assert.Equal(beforeLoad, File.ReadAllText(settingsPath));
    }

    [Fact]
    public void Load_DoesNotForceFlipDiscordRpcFlagsSetByUser()
    {
        Directory.CreateDirectory(_tempDirectory);
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");
        var manager = new SettingsManager(settingsPath);

        var seed = new AppSettings();
        seed.DiscordRpc.ShowServerAddress = true;
        seed.DiscordRpc.ShowVersionAndEngine = true;
        manager.Save(seed);

        AppSettings loaded = manager.Load();

        // Both flags are user data; the persistence layer must not silently rewrite either one.
        Assert.True(loaded.DiscordRpc.ShowServerAddress);
        Assert.True(loaded.DiscordRpc.ShowVersionAndEngine);
        // Sectioned shape: discord section nests the DiscordRpc object under "discordRpc".
        Assert.True(JsonNode.Parse(File.ReadAllText(settingsPath))!["discord"]!["discordRpc"]!["showVersionAndEngine"]!.GetValue<bool>());
    }

    [Fact]
    public void Load_ThenSave_KeepsUndecryptableSecretBlobInsteadOfDroppingIt()
    {
        Directory.CreateDirectory(_tempDirectory);
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");

        // A dpapi:v1 blob that cannot be decrypted by the current user (e.g. written by another account).
        string undecryptableBlob = "dpapi:v1:" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var seed = new AppSettings { CurseForgeApiKey = undecryptableBlob, WindowBackdrop = "Mica" };
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(seed));

        var manager = new SettingsManager(settingsPath);
        AppSettings loaded = manager.Load();

        // The blob must stay in memory so the next Save re-persists it (lossless round-trip).
        Assert.Equal(undecryptableBlob, loaded.CurseForgeApiKey);

        loaded.WindowBackdrop = "FakeMica";
        manager.Save(loaded);

        // Compare via parsed JSON (the file stores DPAPI blobs with JSON string escaping,
        // so a raw substring check is unreliable).
        JsonObject persisted = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        Assert.Equal(undecryptableBlob, persisted["marketplace"]!["curseForgeApiKey"]!.GetValue<string>());
        Assert.Equal("FakeMica", persisted["appearance"]!["windowBackdrop"]!.GetValue<string>());
    }

    [Fact]
    public void Load_ThenSave_KeepsUndecryptableCloudTokenBlobInsteadOfRemovingProvider()
    {
        Directory.CreateDirectory(_tempDirectory);
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");

        string undecryptableBlob = "dpapi:v1:" + Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var seed = new AppSettings();
        seed.CloudTokens["GoogleDrive"] = new CloudOAuthTokenSet
        {
            Provider = CloudBackupProviderType.GoogleDrive,
            AccessToken = undecryptableBlob,
            RefreshToken = "refresh-token-plain"
        };
        File.WriteAllText(settingsPath, JsonSerializer.Serialize(seed));

        var manager = new SettingsManager(settingsPath);
        AppSettings loaded = manager.Load();

        // The undecryptable provider entry must be preserved (blob intact), not deleted.
        Assert.True(loaded.CloudTokens.ContainsKey("GoogleDrive"));
        Assert.Equal(undecryptableBlob, loaded.CloudTokens["GoogleDrive"].AccessToken);
        Assert.Equal("refresh-token-plain", loaded.CloudTokens["GoogleDrive"].RefreshToken);

        manager.Save(loaded);

        JsonObject persisted = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        Assert.Equal(undecryptableBlob, persisted["cloud"]!["cloudTokens"]!["GoogleDrive"]!["accessToken"]!.GetValue<string>());
    }

    [Fact]
    public void Update_MutatesAgainstTheCurrentOnDiskFileNotStaleSnapshots()
    {
        Directory.CreateDirectory(_tempDirectory);
        string settingsPath = Path.Combine(_tempDirectory, "settings.json");
        var manager = new SettingsManager(settingsPath);
        var seed = new AppSettings
        {
            AppRootPath = @"D:\PocketMC\Instances",
            HasMigratedToGreenWallpaperBlurTheme = true,
            HasMigratedToDefaultImageWallpaper = true
        };
        manager.Save(seed);

        // Simulates a background writer holding a snapshot taken before a UI save went to disk.
        AppSettings stale = manager.Load();
        stale.WindowBackdrop = "Mica";

        AppSettings updated = manager.Update(s =>
        {
            s.ConsoleBufferSize = 1234;
            return s;
        });

        Assert.Equal(1234, updated.ConsoleBufferSize);
        JsonObject persisted = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        Assert.Equal(1234, persisted["application"]!["consoleBufferSize"]!.GetValue<int>());
    }

    [Fact]
    public void HidePeriodicListPolling_DefaultsOnAndRoundTripsWithoutClobberingSettings()
    {
        Directory.CreateDirectory(_tempDirectory);
        var manager = new SettingsManager(Path.Combine(_tempDirectory, "settings.json"));
        Assert.True(manager.Load().HidePeriodicListPolling);
        manager.Update(s => { s.ConsoleBufferSize = 1234; s.HidePeriodicListPolling = false; return s; });
        var reloaded = manager.Load();
        Assert.False(reloaded.HidePeriodicListPolling);
        Assert.Equal(1234, reloaded.ConsoleBufferSize);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}
