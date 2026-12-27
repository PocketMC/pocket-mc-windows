using System;

namespace PocketMC.Domain.Models
{
    public class InstanceMetadata
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string ServerType { get; set; } = "Vanilla";
        public string MinecraftVersion { get; set; } = "1.20.4";
        public string LoaderVersion { get; set; } = string.Empty;
        public string Motd { get; set; } = "A Minecraft Server";
        public int MaxPlayers { get; set; } = 20;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? LastPlayedAt { get; set; }
        public DateTime? PinnedAt { get; set; }
        public bool IsHidden { get; set; } = false;
        public int MinRamMb { get; set; } = 1024;
        public int MaxRamMb { get; set; } = 4096;

        // Backup configuration
        public bool EnableAutomatedBackupRetention { get; set; } = true;
        public bool ExcludeManualBackupsFromKeepLimit { get; set; } = false;
        public int BackupIntervalHours { get; set; } = 0; // 0 = manual only
        public int MaxBackupsToKeep { get; set; } = 10;
        public DateTime? LastBackupTime { get; set; }

        // Auto-Restart configuration
        public bool EnableAutoRestart { get; set; } = false;
        public int MaxAutoRestarts { get; set; } = 3;
        public int AutoRestartDelaySeconds { get; set; } = 10;

        // Scheduled Reboot configuration
        public bool EnableScheduledReboot { get; set; } = false;
        public string ScheduledRebootMode { get; set; } = "Daily";
        public string ScheduledRebootTime { get; set; } = "04:00";
        public int ScheduledRebootIntervalHours { get; set; } = 24;
        public bool ScheduledRebootWarning { get; set; } = true;
        public int ScheduledRebootWarningSeconds { get; set; } = 60;
        public DateTime? LastScheduledRebootTime { get; set; }

        // Runtime configuration (NET-14)
        public string? CustomJavaPath { get; set; } = null;
        public string? AdvancedJvmArgs { get; set; } = null;

        // Cross-play / Bedrock support
        /// <summary>True when Geyser + Floodgate were installed for this Java instance.</summary>
        public bool HasGeyser { get; set; } = false;
        public int? GeyserBedrockPort { get; set; } = 19132;
        public int? ServerPort { get; set; }

        // Simple Voice Chat tunnel state
        public bool SimpleVoiceChatDetected { get; set; }
        public int? SimpleVoiceChatPort { get; set; }
        public string? SimpleVoiceChatTunnelId { get; set; }
        public string? SimpleVoiceChatTunnelAddress { get; set; }
        public string? SimpleVoiceChatNumericTunnelAddress { get; set; }
        public string? SimpleVoiceChatConfigPath { get; set; }
        public string? SimpleVoiceChatVoiceHost { get; set; }
        public bool SimpleVoiceChatPromptDismissed { get; set; }
        public string? SimpleVoiceChatLastWarning { get; set; }
        public string? SimpleVoiceChatStatus { get; set; }

        // Startup behavior
        public bool AutoStartWithApp { get; set; } = false;

        /// <summary>When true, automatically check and update marketplace addons when the server starts.</summary>
        public bool AutoUpdateAddons { get; set; } = false;

        /// <summary>When true, automatically check and update marketplace data packs when the server starts.</summary>
        public bool AutoUpdateDataPacks { get; set; } = false;

        /// <summary>When true, automatically check and update the configured server resource pack when the server starts.</summary>
        public bool AutoUpdateResourcePack { get; set; } = false;

        /// <summary>When true, this instance was created from a Modpack. Addon lifecycle and instance updates are disabled.</summary>
        public bool IsModpack { get; set; } = false;

        /// <summary>When true, suppresses the automatic prompt offering to delete incompatible addons on settings page load for this instance.</summary>
        public bool DontAskAgainRemoveIncompatibleAddons { get; set; } = false;

        // Custom backup destination (added for local backup routing)
        public string? CustomBackupDirectory { get; set; } = null;

        // Playit & custom tunnel configuration
        /// <summary>When true (default), PocketMC automatically manages and creates Playit.gg tunnels for this instance.</summary>
        public bool AutoCreatePlayitTunnel { get; set; } = true;

        /// <summary>Explicit per-installation consent to BDS NetherNet online play.</summary>
        public bool BedrockNetherNetEnabled { get; set; }

        /// <summary>Optional custom public address assigned to this instance when auto tunnel generation is disabled.</summary>
        public string? CustomTunnelAddress { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public EngineCompatibility Compatibility => new EngineCompatibility(ServerType);

        /// <summary>
        /// Creates a shallow copy of this metadata snapshot (all fields on <see cref="InstanceMetadata"/>
        /// are immutable values/strings/dates).
        /// </summary>
        public InstanceMetadata Clone() => (InstanceMetadata)MemberwiseClone();

        /// <summary>
        /// Clears machine-local mutable runtime/status fields (backup timestamps, reboot timestamps,
        /// play timestamps, and runtime tunnel/voice-chat state) while preserving portable server configuration.
        /// </summary>
        public void ClearRuntimeState()
        {
            LastPlayedAt = null;
            BedrockNetherNetEnabled = false;
            LastBackupTime = null;
            LastScheduledRebootTime = null;

            SimpleVoiceChatDetected = false;
            SimpleVoiceChatPort = null;
            SimpleVoiceChatTunnelId = null;
            SimpleVoiceChatTunnelAddress = null;
            SimpleVoiceChatNumericTunnelAddress = null;
            SimpleVoiceChatConfigPath = null;
            SimpleVoiceChatVoiceHost = null;
            SimpleVoiceChatPromptDismissed = false;
            SimpleVoiceChatLastWarning = null;
            SimpleVoiceChatStatus = null;
        }

        /// <summary>
        /// Clears per-installation UI presentation state (dashboard pin/hide state).
        /// </summary>
        public void ClearLocalUiState()
        {
            PinnedAt = null;
            IsHidden = false;
        }
    }
}
