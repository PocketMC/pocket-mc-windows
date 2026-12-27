using System;


namespace PocketMC.Domain.Models
{
    public class PlayitPartnerConnection
    {
        public string? AgentId { get; set; }
        public string? AgentSecretKey { get; set; }
        public long? AccountId { get; set; }
        public string? ConnectedEmail { get; set; }
        public string? Platform { get; set; }
        public string? AgentVersion { get; set; }
        public DateTimeOffset? ConnectedAtUtc { get; set; }
    }

    public class AppSettings
    {
        public int SchemaVersion { get; set; } = 3;
        public string? AppRootPath { get; set; }
        public string? PlayitConfigDirectory { get; set; }
        public string? PlayitVersion { get; set; }
        public PlayitPartnerConnection? PlayitPartnerConnection { get; set; }
        public bool HasCompletedFirstLaunch { get; set; }
        public bool StartWithWindows { get; set; } = false;
        public bool StartMinimizedToTray { get; set; }
        public bool MinimizeToTrayOnClose { get; set; }
        public bool KeepComputerAwakeWhileServersRunning { get; set; } = true;
        public string WindowBackdrop { get; set; } = "FakeMica";
        /// <summary>"system", "en", "zh-CN" or any installed language tag.</summary>
        public string Language { get; set; } = "system";
        // Download acceleration through mirror tunnels
        public bool UseDownloadMirrors { get; set; } = false;
        public string? CustomDownloadMirror { get; set; }
        /// <summary>Parallel HTTP range segments per file; 1 disables segmented download.</summary>
        public int DownloadThreads { get; set; } = 8;
        /// <summary>Files downloaded concurrently when a batch is requested.</summary>
        public int DownloadConcurrency { get; set; } = 3;
        public string AccentColorMode { get; set; } = "Custom";
        public string? CustomAccentColor { get; set; } = "#008B00";
        public bool HasMigratedToGreenWallpaperBlurTheme { get; set; }
        public bool HasMigratedToDefaultImageWallpaper { get; set; }
        public string? CustomBackgroundImagePath { get; set; }
        public double WallpaperBlurRadius { get; set; } = 80.0;
        public double WallpaperTintOpacity { get; set; } = 0.72;
        /// <summary>User-configured UI scaling percentage (75–200). Applied on top of system DPI isolation.</summary>
        public int UiScaling { get; set; } = 100;
        public string? CurseForgeApiKey { get; set; }

        // Optional ongoing telemetry. The one-time installation/country report is required.
        public bool EnableTelemetry { get; set; } = true;
        public Guid? TelemetryClientId { get; set; }
        public bool HasReportedInstall { get; set; }

        // Window State & Dimensions
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        public bool IsWindowMaximized { get; set; }

        // AI Summarization
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? AiApiKey { get; set; }
        public System.Collections.Generic.Dictionary<string, string> AiApiKeys { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, string> AiModels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Generic.Dictionary<string, string> AiEndpoints { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public bool EnableAiSummarization { get; set; } = false;
        public string AiProvider { get; set; } = "Gemini";
        public bool AlwaysAutoSummarize { get; set; } = false;
        public string OllamaMode { get; set; } = "Local";

        public string? GetCurrentAiKey() => AiApiKeys.TryGetValue(AiProvider, out var key) ? key : null;
        public string? GetCurrentAiModel() => AiModels.TryGetValue(AiProvider, out var model) ? model : null;
        public string? GetCurrentAiEndpoint() => AiEndpoints.TryGetValue(AiProvider, out var ep) ? ep : null;

        public bool IsAiConfigured()
        {
            if (string.Equals(AiProvider, "Ollama", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(OllamaMode, "Cloud", StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrWhiteSpace(GetCurrentAiKey());
                }
                return true;
            }
            return !string.IsNullOrWhiteSpace(GetCurrentAiKey());
        }

        // Disaster Recovery
        public string? ExternalBackupDirectory { get; set; }

        // Console Settings
        public int ConsoleBufferSize { get; set; } = 5000;
        public bool HidePeriodicListPolling { get; set; } = true;

        // Discord Rich Presence
        public DiscordRpcSettings DiscordRpc { get; set; } = new();
        public bool EnableDiscordRpc
        {
            get => DiscordRpc.Enabled;
            set => DiscordRpc.Enabled = value;
        }

        // User Intent Flags
        public System.Collections.Generic.HashSet<int> UserRemovedJavaVersions { get; set; } = new();

        // Cloud Backups
        public CloudBackupSettings CloudBackups { get; set; } = new();
        public System.Collections.Generic.Dictionary<string, CloudOAuthTokenSet> CloudTokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        // Remote Control
        public RemoteControlSettings RemoteControl { get; set; } = new();

        // Discord Bot Integration
        public string? DiscordUserId { get; set; }
        public string? DiscordApiUrl { get; set; }
        public string? DiscordApiKey { get; set; }
        public bool EnableDiscordNotifications { get; set; } = true;
        public bool EnableServerOnlineNotifications { get; set; } = true;
        public bool EnableServerRebootNotifications { get; set; } = true;
        public bool EnableAgentConnectNotifications { get; set; } = true;
        public bool EnableRemoteControlNotifications { get; set; } = true;
        public bool EnableAiSummaryNotifications { get; set; } = true;

        // What's New
        public string? LastSeenChangelogVersion { get; set; }
    }

    public class DiscordRpcSettings
    {
        public bool Enabled { get; set; } = true;
        public bool ShowIdle { get; set; } = true;
        public bool ShowServerName { get; set; } = false;
        public bool ShowServerAddress { get; set; } = false;
        public bool ShowPlayerCount { get; set; } = true;
        public bool ShowVersionAndEngine { get; set; } = true;
        public bool ShowUptimeTimer { get; set; } = true;
        public bool ShowSoftwareIcon { get; set; } = false;
        public bool ShowDownloadButton { get; set; } = true;
    }
}
