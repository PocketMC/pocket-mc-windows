using PocketMC.Infrastructure.Configuration;
using PocketMC.Application.Services.Instances;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Domain.Models;
using PocketMC.Domain.Security;



using PocketMC.Infrastructure.Networking;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Infrastructure.Backups;

namespace PocketMC.Infrastructure.Backups;

public class LocalBackupResult
{
    public bool Success { get; set; }
    public string ZipPath { get; set; } = string.Empty;
    public Exception? Error { get; set; }
}

public class BackupService
{
    private static readonly Regex SaveCompletedRegex = new(
        @"(saved the game|saved the world|saved chunks|saved all chunks|all dimensions are saved|world saved)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex BedrockSaveReadyRegex = new(
        @"Data saved\.\s*Files are now ready to be copied\.",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex BedrockSaveResumedRegex = new(
        @"Changes\s+to\s+the\s+(?:world|level)\s+are\s+resumed\.?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static readonly Regex LeadingBracketPrefixRegex = new(
        @"^\s*(?:\[[^\]]+\]\s*)+",
        RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    internal TimeSpan BedrockSaveTimeout { get; set; } = TimeSpan.FromSeconds(20);
    internal TimeSpan BedrockSavePollInterval { get; set; } = TimeSpan.FromMilliseconds(500);
    internal TimeSpan BedrockSettleDelay { get; set; } = TimeSpan.FromMilliseconds(100);
    internal TimeSpan BedrockResumeTimeout { get; set; } = TimeSpan.FromSeconds(10);

    private readonly ServerProcessManager _serverProcessManager;
    private readonly ServerConfigurationService _configService;
    private readonly SettingsManager _settingsManager;
    private readonly CloudBackupService _cloudBackupService;
    private readonly ILogger<BackupService> _logger;
    private readonly InstanceOperationCoordinator _operations;

    public BackupService(ServerProcessManager processManager, ServerConfigurationService configurationService,
        SettingsManager settingsManager, CloudBackupService cloudService, ILogger<BackupService> logger)
        : this(processManager, configurationService, settingsManager, cloudService, logger, null) { }

    public BackupService(
        ServerProcessManager serverProcessManager,
        ServerConfigurationService configService,
        SettingsManager settingsManager,
        CloudBackupService cloudBackupService,
        ILogger<BackupService> logger, InstanceOperationCoordinator? operations)
    {
        _serverProcessManager = serverProcessManager;
        _configService = configService;
        _settingsManager = settingsManager;
        _cloudBackupService = cloudBackupService;
        _logger = logger;
        _operations = operations ?? new();
    }

    private static readonly HashSet<string> SkipFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "session.lock"
    };

    public virtual async Task RunBackupAsync(InstanceMetadata metadata, string serverDir, bool isManualBackup = true, Action<string>? onProgress = null, IProgress<double>? progress = null)
    {
        using var operation = await _operations.AcquireAsync(serverDir);
        InstanceFileTransaction.Recover(serverDir);
        var localResult = await CreateLocalBackupAsync(metadata, serverDir, onProgress, progress);

        if (!localResult.Success || string.IsNullOrEmpty(localResult.ZipPath))
        {
            // Record failure in manifest for health warnings
            RecordBackupFailure(serverDir, localResult.Error?.Message ?? "Unknown error");
            if (localResult.Error != null) throw localResult.Error;
            return;
        }

        // Record metadata entry for this backup
        onProgress?.Invoke("Recording backup metadata...");
        RecordBackupMetadata(metadata, serverDir, localResult.ZipPath, isManualBackup);

        // External replication
        await ReplicateToExternalDirectoryAsync(metadata, localResult.ZipPath, onProgress);

        // Cloud replication
        await _cloudBackupService.UploadBackupToEnabledProvidersAsync(
            metadata.Id,
            metadata.Name,
            localResult.ZipPath,
            isManualBackup,
            onProgress,
            progress);

        // Update metadata
        metadata.LastBackupTime = DateTime.UtcNow;
        SaveMetadata(metadata, serverDir);

        // Prune old backups when automated retention is enabled
        if (metadata.EnableAutomatedBackupRetention &&
            !(isManualBackup && metadata.ExcludeManualBackupsFromKeepLimit))
        {
            var backupDir = GetBackupDirectory(serverDir, metadata);
            HashSet<string>? excludedFiles = null;
            if (metadata.ExcludeManualBackupsFromKeepLimit)
            {
                var retentionManifest = BackupManifest.Load(serverDir);
                excludedFiles = retentionManifest.Entries
                    .Where(e => e.Trigger == BackupTrigger.Manual && !string.IsNullOrWhiteSpace(e.FileName))
                    .Select(e => Path.GetFileName(e.FileName))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            PruneOldBackups(backupDir, Math.Max(1, metadata.MaxBackupsToKeep), metadata.Id, excludedFiles);
        }

        // Purge manifest entries whose files were pruned
        try
        {
            var manifest = BackupManifest.Load(serverDir);
            string defaultBackupDir = Path.Combine(serverDir, "backups");
            manifest.PurgeOrphanedEntries(defaultBackupDir, metadata.CustomBackupDirectory);
            manifest.Save(serverDir);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to purge orphaned manifest entries.");
        }
    }

    private void RecordBackupMetadata(InstanceMetadata metadata, string serverDir, string zipPath, bool isManual)
    {
        try
        {
            var manifest = BackupManifest.Load(serverDir);
            var fi = new FileInfo(zipPath);
            var previousEntry = manifest.Entries
                .OrderByDescending(e => e.Version)
                .FirstOrDefault();

            var entry = new BackupMetadataEntry
            {
                FileName = fi.Name,
                CreatedAtUtc = DateTime.UtcNow,
                Trigger = isManual ? BackupTrigger.Manual : BackupTrigger.Scheduled,
                SizeBytes = fi.Length,
                ServerType = metadata.ServerType ?? "Unknown",
                MinecraftVersion = metadata.MinecraftVersion ?? "Unknown",
                Version = manifest.GetNextVersion(),
                SizeDeltaBytes = previousEntry != null ? fi.Length - previousEntry.SizeBytes : null,
                Sha256Checksum = ComputeSha256(zipPath),
                IntegrityVerified = false // A checksum is not a restore drill.
            };

            manifest.Entries.Add(entry);

            // Clear failure state on success
            manifest.LastFailedBackupUtc = null;
            manifest.LastFailureReason = null;

            manifest.Save(serverDir);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record backup metadata for {ZipPath}.", zipPath);
        }
    }

    private void RecordBackupFailure(string serverDir, string reason)
    {
        try
        {
            var manifest = BackupManifest.Load(serverDir);
            manifest.LastFailedBackupUtc = DateTime.UtcNow;
            manifest.LastFailureReason = reason;
            manifest.Save(serverDir);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record backup failure.");
        }
    }

    private string? ComputeSha256(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(stream);
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not compute backup checksum for {FilePath}.", filePath);
            return null;
        }
    }

    /// <summary>
    /// Verify the integrity of a backup ZIP against its stored checksum.
    /// Returns null if no checksum is available, true if match, false if corrupt.
    /// </summary>
    public bool? VerifyBackupIntegrity(string serverDir, string fileName, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
        {
            return false;
        }

        var manifest = BackupManifest.Load(serverDir);
        var entry = manifest.Entries.FirstOrDefault(e =>
            string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase));

        if (entry?.Sha256Checksum == null) return null;

        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath)) return false;

        var currentHash = ComputeSha256(fullPath);
        return string.Equals(entry.Sha256Checksum, currentHash, StringComparison.OrdinalIgnoreCase);
    }

    private string GetBackupDirectory(string serverDir, InstanceMetadata? metadata)
    {
        if (metadata != null && !string.IsNullOrWhiteSpace(metadata.CustomBackupDirectory))
        {
            return metadata.CustomBackupDirectory;
        }

        try
        {
            var metaFile = Path.Combine(serverDir, ".pocket-mc.json");
            if (File.Exists(metaFile))
            {
                var content = File.ReadAllText(metaFile);
                var meta = System.Text.Json.JsonSerializer.Deserialize<InstanceMetadata>(content);
                if (meta != null && !string.IsNullOrWhiteSpace(meta.CustomBackupDirectory))
                {
                    return meta.CustomBackupDirectory;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not resolve custom backup directory for {ServerDir}; falling back to default backups directory.", serverDir);
        }
        return Path.Combine(serverDir, "backups");
    }

    private string? ResolveBackupFilePath(string serverDir, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
        {
            return null;
        }

        string backupDir = GetBackupDirectory(serverDir, null);
        return PathSafety.ValidateContainedPath(backupDir, fileName);
    }

    private async Task<LocalBackupResult> CreateLocalBackupAsync(InstanceMetadata metadata, string serverDir, Action<string>? onProgress, IProgress<double>? progress)
    {
        string worldDir;
        string worldDisplayName;
        try
        {
            worldDir = ResolveWorldDirectory(metadata, serverDir);
            worldDisplayName = Path.GetRelativePath(serverDir, worldDir);
        }
        catch (Exception ex)
        {
            return new LocalBackupResult { Success = false, Error = ex };
        }

        if (!Directory.Exists(worldDir))
        {
            return new LocalBackupResult { Success = false, Error = new DirectoryNotFoundException($"World folder '{worldDisplayName}' not found in server directory.") };
        }

        var backupDir = GetBackupDirectory(serverDir, metadata);
        Directory.CreateDirectory(backupDir);

        string timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd-HH-mm-ss-fffffff");
        string completedPath = Path.Combine(backupDir, $"world-{metadata.Id:N}-{timestamp}-{Guid.NewGuid():N}.zip");
        string zipPath = completedPath + ".partial";
        var roots = WorldInventory.Resolve(serverDir, metadata);
        foreach (var root in roots)
        {
            string rel = Path.GetRelativePath(root.DirectoryPath, Path.GetFullPath(backupDir));
            if (!rel.StartsWith(".." + Path.DirectorySeparatorChar) && rel != ".." && !Path.IsPathRooted(rel))
                throw new InvalidOperationException("The backup destination cannot be inside a world directory.");
        }

        // Safely delete pre-existing file if one exists at the same timestamp (or from a prior partial run)
        if (File.Exists(zipPath))
        {
            try
            {
                File.Delete(zipPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete pre-existing backup file at {ZipPath}", zipPath);
            }
        }

        var (isRunning, process) = GetServerProcessState(metadata.Id);
        var skippedFiles = new List<string>();
        LocalBackupResult result;
        bool bedrockHoldSent = false;
        bool javaSyncUsedRcon = false;
        bool javaSyncUsedConsole = false;
        IReadOnlyDictionary<string, long>? bedrockSnapshotLengths = null;

        try
        {
            if (isRunning && process != null)
            {
                if (metadata.Compatibility.Family == EngineFamily.Bedrock)
                {
                    if (process.State != ServerState.Online)
                        throw new InvalidOperationException("Wait for Bedrock to finish starting or stop it before backing up.");

                    bedrockHoldSent = true;
                    bedrockSnapshotLengths = await PrepareBedrockSaveSnapshotAsync(process, roots[0].DirectoryPath, onProgress);
                }
                else if (!metadata.Compatibility.IsJavaEngine)
                {
                    throw new InvalidOperationException("Stop PocketMine before backing up. Live snapshots require an engine-specific save protocol.");
                }
                else if (await TrySyncSaveViaRconAsync(serverDir, onProgress))
                {
                    javaSyncUsedRcon = true;
                }
                else if (process.State == ServerState.Online && await TrySyncSaveViaConsoleAsync(process, onProgress))
                {
                    javaSyncUsedConsole = true;
                }
                else
                {
                    throw new InvalidOperationException("Live backups require RCON or an online console to flush world saves. Stop the server or wait until it finishes starting.");
                }
            }

            onProgress?.Invoke("Compressing world...");
            await Task.Run(() => CreateWorldArchive(
                roots,
                zipPath,
                progress,
                limits: null,
                snapshotFileLengths: bedrockSnapshotLengths,
                allowSharedRead: bedrockSnapshotLengths != null));

            var zipInfo = new FileInfo(zipPath);
            if (!zipInfo.Exists || zipInfo.Length == 0)
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
                return new LocalBackupResult { Success = false, Error = new IOException("Backup produced an empty ZIP file.") };
            }

            if (skippedFiles.Count > 0)
                onProgress?.Invoke($"Backup complete! ({skippedFiles.Count} locked file(s) skipped)");
            else
                onProgress?.Invoke("Backup complete!");

            FileUtils.PromoteFile(zipPath, completedPath);
            result = new LocalBackupResult { Success = true, ZipPath = completedPath };
        }
        catch (Exception ex)
        {
            if (File.Exists(zipPath))
            {
                TryDeleteFile(zipPath, "partial backup ZIP");
            }
            _logger.LogError(ex, "Backup failed for server {ServerName}.", metadata.Name);
            result = new LocalBackupResult { Success = false, Error = ex };
        }

        // Resuming world saving happens after the backup outcome is fixed: a broken RCON channel
        // must not turn an already promoted backup into a reported failure.
        if (isRunning && process != null && bedrockHoldSent && GetServerProcessState(metadata.Id).IsRunning)
        {
            try
            {
                onProgress?.Invoke("Resuming Bedrock world saving (save resume)...");
                await ResumeBedrockSaveAsync(process);
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "World saving could not be resumed. Run save resume on the server immediately.");
                if (result.Success)
                {
                    result = new LocalBackupResult
                    {
                        Success = false,
                        Error = new InvalidOperationException(
                            "Backup was created, but world saving could not be resumed. Run save resume on the server immediately.", ex)
                    };
                }
            }
        }
        else if (isRunning && process != null && metadata.Compatibility.IsJavaEngine && (javaSyncUsedRcon || javaSyncUsedConsole) && GetServerProcessState(metadata.Id).IsRunning)
        {
            try
            {
                if (javaSyncUsedRcon)
                {
                    if (!_configService.TryGetProperty(serverDir, "rcon.password", out string? password) || string.IsNullOrEmpty(password))
                        throw new InvalidOperationException("RCON credentials are missing.");
                    _configService.TryGetProperty(serverDir, "rcon.port", out string? rawPort);
                    using var rcon = new RconClient("127.0.0.1", int.Parse(rawPort ?? "25575"), password);
                    await rcon.ConnectAsync();
                    string response = await rcon.ExecuteCommandAsync("save-on");
                    if (!response.Contains("enabled", StringComparison.OrdinalIgnoreCase) && !response.Contains("already", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The server did not confirm save-on.");
                }
                else if (javaSyncUsedConsole)
                {
                    await ResumeJavaSaveViaConsoleAsync(process);
                }
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "World saving could not be resumed. Run save-on on the server immediately.");
                if (result.Success)
                {
                    result = new LocalBackupResult
                    {
                        Success = false,
                        Error = new InvalidOperationException(
                            "Backup was created, but world saving could not be resumed. Run save-on on the server immediately.", ex)
                    };
                }
            }
        }

        return result;
    }

    private string ResolveWorldDirectory(InstanceMetadata metadata, string serverDir)
    {
        if (metadata.ServerType?.StartsWith("Pocketmine", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Path.Combine(serverDir, "worlds");
        }

        if (metadata.ServerType?.StartsWith("Bedrock", StringComparison.OrdinalIgnoreCase) == true)
        {
            string levelName = "Bedrock level";
            if (_configService.TryGetProperty(serverDir, "level-name", out var configuredLevelName) &&
                !string.IsNullOrWhiteSpace(configuredLevelName))
            {
                levelName = configuredLevelName.Trim();
            }

            string safeLevelName = ValidateBedrockLevelName(levelName);
            string worldsRoot = Path.Combine(serverDir, "worlds");
            string? resolved = PathSafety.ValidateContainedPath(worldsRoot, safeLevelName);
            if (resolved == null)
            {
                throw new InvalidDataException("Bedrock level-name resolves outside the worlds directory. Refusing backup/restore for safety.");
            }

            return resolved;
        }

        return WorldInventory.Resolve(serverDir, metadata)[0].DirectoryPath;
    }

    internal static string ValidateBedrockLevelName(string levelName)
    {
        string trimmed = levelName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new InvalidDataException("Bedrock level-name cannot be empty.");
        }

        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            trimmed.IndexOfAny(new[] { '/', '\\', ':', '\0', '\r', '\n', '\t' }) >= 0 ||
            PathSafety.ContainsTraversal(trimmed) ||
            Path.IsPathRooted(trimmed))
        {
            throw new InvalidDataException($"Bedrock level-name '{trimmed}' is not safe to use as a world folder name.");
        }

        return trimmed;
    }

    private async Task ReplicateToExternalDirectoryAsync(InstanceMetadata metadata, string zipPath, Action<string>? onProgress)
    {
        var appSettings = _settingsManager.Load();
        if (!string.IsNullOrWhiteSpace(appSettings.ExternalBackupDirectory) && Directory.Exists(appSettings.ExternalBackupDirectory))
        {
            onProgress?.Invoke("Replicating to external storage...");
            try
            {
                string timestamp = Path.GetFileNameWithoutExtension(zipPath).Replace("world-", "");
                string externalTarget = Path.Combine(appSettings.ExternalBackupDirectory, metadata.Name, "backups");
                Directory.CreateDirectory(externalTarget);

                string destinationPath = Path.Combine(externalTarget, $"world-{timestamp}.zip");
                await Task.Run(() => File.Copy(zipPath, destinationPath, true));
                _logger.LogInformation("Successfully replicated backup to external location: {Destination}", destinationPath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to replicate backup to external directory");
                onProgress?.Invoke("Warning: External replication failed (Check logs)");
            }
        }
    }

    private async Task<bool> TrySyncSaveViaRconAsync(string serverDir, Action<string>? onProgress)
    {
        try
        {
            if (!_configService.TryGetProperty(serverDir, "enable-rcon", out var rconEnabled) || rconEnabled != "true") return false;

            _configService.TryGetProperty(serverDir, "rcon.port", out var portStr);
            _configService.TryGetProperty(serverDir, "rcon.password", out var password);

            if (string.IsNullOrEmpty(password) || !int.TryParse(portStr ?? "25575", out int port)) return false;

            onProgress?.Invoke("Connecting to RCON...");
            using var rcon = new RconClient("127.0.0.1", port, password);
            await rcon.ConnectAsync();

            onProgress?.Invoke("Syncing via RCON: save-off");
            string disabled = await rcon.ExecuteCommandAsync("save-off");
            if (!disabled.Contains("disabled", StringComparison.OrdinalIgnoreCase) && !disabled.Contains("already", StringComparison.OrdinalIgnoreCase)) return false;

            onProgress?.Invoke("Syncing via RCON: save-all");
            var response = await rcon.ExecuteCommandAsync("save-all flush");

            return SaveCompletedRegex.IsMatch(response);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "RCON sync failed.");
            return false;
        }
    }

    private async Task<bool> TrySyncSaveViaConsoleAsync(IServerProcess process, Action<string>? onProgress)
    {
        var saveCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void HandleLine(string line)
        {
            if (!string.IsNullOrWhiteSpace(line) && SaveCompletedRegex.IsMatch(line))
            {
                saveCompleted.TrySetResult(true);
            }
        }

        process.OnOutputLine += HandleLine;
        try
        {
            onProgress?.Invoke("Syncing via console: save-off");
            await process.WriteInputAsync("save-off");
            onProgress?.Invoke("Syncing via console: save-all");
            await process.WriteInputAsync("save-all flush");

            Task completed = await Task.WhenAny(saveCompleted.Task, Task.Delay(BedrockSaveTimeout));
            return completed == saveCompleted.Task && await saveCompleted.Task;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Console live save sync failed.");
            return false;
        }
        finally
        {
            process.OnOutputLine -= HandleLine;
        }
    }

    private static async Task ResumeJavaSaveViaConsoleAsync(IServerProcess process)
    {
        await process.WriteInputAsync("save-on");
    }

    internal virtual (bool IsRunning, IServerProcess? Process) GetServerProcessState(Guid instanceId)
    {
        bool isRunning = _serverProcessManager.IsRunning(instanceId);
        return (isRunning, _serverProcessManager.GetProcess(instanceId));
    }

    private async Task<IReadOnlyDictionary<string, long>> PrepareBedrockSaveSnapshotAsync(
        IServerProcess process,
        string worldRootDir,
        Action<string>? onProgress)
    {
        string levelName = Path.GetFileName(worldRootDir);
        var sync = new object();
        bool readySeen = false;
        var snapshotFiles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var signal = new SemaphoreSlim(0);

        void HandleLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            bool shouldSignal = false;
            lock (sync)
            {
                Match readyMatch = BedrockSaveReadyRegex.Match(line);
                if (readyMatch.Success)
                {
                    readySeen = true;
                    string remainder = line[(readyMatch.Index + readyMatch.Length)..];
                    if (!string.IsNullOrWhiteSpace(remainder))
                    {
                        TryParseBedrockSaveQueryLine(remainder, levelName, worldRootDir, snapshotFiles);
                    }
                    shouldSignal = snapshotFiles.Count > 0;
                }
                else if (readySeen)
                {
                    if (TryParseBedrockSaveQueryLine(line, levelName, worldRootDir, snapshotFiles) && snapshotFiles.Count > 0)
                    {
                        shouldSignal = true;
                    }
                }
            }

            if (shouldSignal)
            {
                signal.Release();
            }
        }

        process.OnOutputLine += HandleLine;
        try
        {
            onProgress?.Invoke("Holding Bedrock world saves (save hold)...");
            await process.WriteInputAsync("save hold");

            DateTime deadline = DateTime.UtcNow + BedrockSaveTimeout;
            while (DateTime.UtcNow < deadline)
            {
                if (process.State is ServerState.Stopped or ServerState.Crashed)
                {
                    throw new InvalidOperationException("Bedrock server stopped while preparing live backup snapshot.");
                }

                onProgress?.Invoke("Querying Bedrock snapshot files (save query)...");
                await process.WriteInputAsync("save query");

                TimeSpan remaining = deadline - DateTime.UtcNow;
                TimeSpan waitTime = remaining < BedrockSavePollInterval ? remaining : BedrockSavePollInterval;
                if (waitTime > TimeSpan.Zero)
                {
                    await signal.WaitAsync(waitTime);
                }

                bool hasSnapshot;
                lock (sync)
                {
                    hasSnapshot = readySeen && snapshotFiles.Count > 0;
                }

                if (hasSnapshot)
                {
                    if (BedrockSettleDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(BedrockSettleDelay);
                    }

                    lock (sync)
                    {
                        return new Dictionary<string, long>(snapshotFiles, StringComparer.OrdinalIgnoreCase);
                    }
                }
            }

            throw new InvalidOperationException("Bedrock server did not confirm 'save query' within the timeout. Stop the server to take a backup.");
        }
        finally
        {
            process.OnOutputLine -= HandleLine;
            signal.Dispose();
        }
    }

    private async Task ResumeBedrockSaveAsync(IServerProcess process)
    {
        var resumedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        void HandleLine(string line)
        {
            if (!string.IsNullOrWhiteSpace(line) && BedrockSaveResumedRegex.IsMatch(line))
            {
                resumedTcs.TrySetResult(true);
            }
        }

        process.OnOutputLine += HandleLine;
        try
        {
            await process.WriteInputAsync("save resume");
            Task completed = await Task.WhenAny(resumedTcs.Task, Task.Delay(BedrockResumeTimeout));
            if (completed != resumedTcs.Task || !await resumedTcs.Task)
            {
                throw new InvalidOperationException("The Bedrock server did not confirm save resume.");
            }
        }
        finally
        {
            process.OnOutputLine -= HandleLine;
        }
    }

    internal static bool TryParseBedrockSaveQueryLine(
        string line,
        string levelName,
        string worldRootDir,
        IDictionary<string, long> target)
    {
        string cleaned = LeadingBracketPrefixRegex.Replace(line, string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        bool parsedAny = false;
        string[] segments = cleaned.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string segment in segments)
        {
            int colon = segment.LastIndexOf(':');
            if (colon <= 0 || colon >= segment.Length - 1)
            {
                continue;
            }

            string lengthPart = segment[(colon + 1)..].Trim();
            if (!long.TryParse(lengthPart, NumberStyles.None, CultureInfo.InvariantCulture, out long length) || length < 0)
            {
                continue;
            }

            string rawPath = segment[..colon].Trim().Replace('\\', '/').TrimStart('/');
            string worldsPrefix = $"worlds/{levelName}/";
            string levelPrefix = $"{levelName}/";
            if (rawPath.StartsWith(worldsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                rawPath = rawPath[worldsPrefix.Length..];
            }
            else if (rawPath.StartsWith(levelPrefix, StringComparison.OrdinalIgnoreCase))
            {
                rawPath = rawPath[levelPrefix.Length..];
            }

            if (string.IsNullOrWhiteSpace(rawPath) || PathSafety.ValidateContainedPath(worldRootDir, rawPath) == null)
            {
                continue;
            }

            target[rawPath] = length;
            parsedAny = true;
        }

        return parsedAny;
    }

    internal static void CreateWorldArchive(IReadOnlyList<WorldRoot> roots, string zipPath, IProgress<double>? progress, ArchiveLimits? limits = null)
        => CreateWorldArchive(roots, zipPath, progress, limits, snapshotFileLengths: null, allowSharedRead: false);

    internal static void CreateWorldArchive(
        IReadOnlyList<WorldRoot> roots,
        string zipPath,
        IProgress<double>? progress,
        ArchiveLimits? limits,
        IReadOnlyDictionary<string, long>? snapshotFileLengths,
        bool allowSharedRead)
    {
        limits ??= new ArchiveLimits();
        long bytes = 0;
        int entries = 0;
        void CheckLimits(string name, long length)
        {
            bytes = checked(bytes + length);
            if (++entries > limits.MaxEntries || bytes > limits.MaxBytes || name.Count(c => c is '/' or '\\') + 1 > limits.MaxDepth)
                throw new InvalidDataException("World exceeds the archive safety limits. The previous backups have been preserved.");
        }
        byte[] layout = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(roots.Select(r => r.RelativePath).ToArray());
        CheckLimits(".pocketmc-worlds.json", layout.Length);
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        using (var manifest = archive.CreateEntry(".pocketmc-worlds.json").Open())
            manifest.Write(layout);

        FileShare shareMode = allowSharedRead
            ? FileShare.ReadWrite | FileShare.Delete
            : FileShare.Read;
        var writtenSnapshotFiles = snapshotFileLengths != null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var root in roots)
        {
            PathSafety.RequireNoLinks(root.DirectoryPath);
            foreach (var file in FileUtils.EnumerateFilesNoLinks(root.DirectoryPath))
            {
                if (SkipFiles.Contains(Path.GetFileName(file))) continue;

                string relativeInsideRoot = Path.GetRelativePath(root.DirectoryPath, file).Replace('\\', '/');
                if (snapshotFileLengths != null && relativeInsideRoot.Equals("db/LOCK", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string name = root.RelativePath + "/" + relativeInsideRoot;
                if (snapshotFileLengths != null)
                {
                    if (snapshotFileLengths.TryGetValue(relativeInsideRoot, out long snapshotLength))
                    {
                        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, shareMode);
                        CheckLimits(name, snapshotLength);
                        var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
                        using var output = entry.Open();
                        CopyExactBytes(input, output, snapshotLength, file);
                        writtenSnapshotFiles!.Add(relativeInsideRoot);
                        continue;
                    }

                    if (relativeInsideRoot.StartsWith("db/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, shareMode))
                {
                    long expectedLength = input.Length;
                    CheckLimits(name, expectedLength);
                    var entry = archive.CreateEntry(name, CompressionLevel.Fastest);
                    using var output = entry.Open();
                    input.CopyTo(output); // Any required-file failure aborts the entire candidate.
                    if (input.Position != expectedLength) throw new IOException($"World file changed while being backed up: {file}");
                }
            }
        }

        if (snapshotFileLengths != null && writtenSnapshotFiles!.Count != snapshotFileLengths.Count)
        {
            string missing = string.Join(", ", snapshotFileLengths.Keys.Where(k => !writtenSnapshotFiles.Contains(k)));
            throw new FileNotFoundException($"Bedrock snapshot file(s) missing from disk: {missing}");
        }

        progress?.Report(100);
    }

    private static void CopyExactBytes(Stream input, Stream output, long expectedLength, string filePath)
    {
        byte[] buffer = new byte[81920];
        long remaining = expectedLength;
        while (remaining > 0)
        {
            int toRead = (int)Math.Min(buffer.Length, remaining);
            int read = input.Read(buffer, 0, toRead);
            if (read <= 0)
            {
                throw new IOException($"Snapshot file ended before expected {expectedLength} bytes: {filePath}");
            }

            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    public async Task RestoreBackupAsync(InstanceMetadata metadata, string backupZipPath, string serverDir, Action<string>? onProgress = null, IProgress<double>? progress = null)
    {
        using var operation = await _operations.AcquireAsync(serverDir, requiresStopped: true);
        if (_serverProcessManager?.IsRunning(metadata.Id) == true) throw new InvalidOperationException("Stop the server before restoring a backup.");
        InstanceFileTransaction.Recover(serverDir);
        string worldDir = ResolveWorldDirectory(metadata, serverDir);

        if (string.IsNullOrWhiteSpace(backupZipPath) || !File.Exists(backupZipPath))
        {
            throw new FileNotFoundException("Backup file not found.", backupZipPath);
        }

        onProgress?.Invoke("Verifying backup integrity...");
        try
        {
            using var archive = ZipFile.OpenRead(backupZipPath);
            _ = archive.Entries.Count; // Force reading ZIP contents to ensure it is not corrupt
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Backup ZIP file is corrupt or cannot be read.", ex);
        }

        var fileName = Path.GetFileName(backupZipPath);
        var integrity = VerifyBackupIntegrity(serverDir, fileName, backupZipPath);
        if (integrity == false)
        {
            throw new InvalidDataException("Backup ZIP file is corrupt (checksum mismatch).");
        }

        var stageDir = Path.Combine(serverDir, $".restore-stage-{Guid.NewGuid():N}");
        if (Directory.Exists(stageDir))
        {
            await FileUtils.CleanDirectoryAsync(stageDir);
        }

        onProgress?.Invoke("Extracting backup to staging area...");
        try
        {
            await SafeZipExtractor.ExtractAsync(backupZipPath, stageDir, (current, total) =>
            {
                if (total > 0)
                {
                    double percent = (double)current / total * 100.0;
                    progress?.Report(percent);
                }
            });
        }
        catch (Exception ex)
        {
            await TryCleanDirectoryAsync(stageDir, "restore staging directory");
            throw new InvalidDataException($"Failed to extract backup ZIP: {ex.Message}", ex);
        }

        try
        {
            var replacements = new List<InstanceFileTransaction.Replacement>();
            string layout = Path.Combine(stageDir, ".pocketmc-worlds.json");
            if (File.Exists(layout))
            {
                var roots = System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(layout)) ?? throw new InvalidDataException("Missing world layout.");
                if (roots.Length == 0 || roots.Distinct(StringComparer.OrdinalIgnoreCase).Count() != roots.Length) throw new InvalidDataException("Invalid world layout.");
                foreach (string relative in roots)
                {
                    string source = PathSafety.ValidateContainedPath(stageDir, relative) ?? throw new InvalidDataException("Unsafe world root.");
                    if (!HasLevelDat(source)) throw new InvalidDataException("Backup world is missing level.dat.");
                    // Never permit an archive layout to replace the instance/config/runtime roots.
                    string first = relative.Split('/', '\\')[0];
                    if (first.StartsWith('.') || new[] { "plugins", "mods", "libraries", "config", "backups", "runtime" }.Contains(first, StringComparer.OrdinalIgnoreCase))
                        throw new InvalidDataException("Backup layout contains a protected directory.");
                    replacements.Add(new(source, relative));
                }
            }
            else
            {
                string source = stageDir;
                // Legacy flat backups and one wrapped world are accepted; ambiguous nesting is rejected.
                if (!File.Exists(Path.Combine(source, "level.dat")) && metadata.Compatibility.Family != EngineFamily.Pocketmine)
                {
                    var candidates = Directory.GetFiles(stageDir, "level.dat", SearchOption.AllDirectories);
                    if (candidates.Length != 1) throw new InvalidDataException("Backup has no unambiguous world root.");
                    source = Path.GetDirectoryName(candidates[0])!;
                }
                if (!HasLevelDat(source)) throw new InvalidDataException("Backup is missing level.dat.");
                replacements.Add(new(source, Path.GetRelativePath(serverDir, worldDir)));
            }
            onProgress?.Invoke("Applying restored world...");
            InstanceFileTransaction.Commit(serverDir, replacements);
            onProgress?.Invoke("World restored successfully!");
        }
        finally { if (Directory.Exists(stageDir)) await TryCleanDirectoryAsync(stageDir, "restore staging directory"); }
    }

    private bool HasLevelDat(string dir)
    {
        if (File.Exists(Path.Combine(dir, "level.dat")))
            return true;

        foreach (var subDir in Directory.GetDirectories(dir))
        {
            if (HasLevelDat(subDir))
                return true;
        }

        return false;
    }

    private void PruneOldBackups(
        string backupDirectory,
        int maxToKeep,
        Guid instanceId,
        IReadOnlySet<string>? excludedFileNames = null)
    {
        var files = new DirectoryInfo(backupDirectory)
            .GetFiles($"world-{instanceId:N}-*.zip")
            .Where(f => excludedFileNames == null || !excludedFileNames.Contains(f.Name))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        for (int i = maxToKeep; i < files.Count; i++)
        {
            try
            {
                files[i].Delete();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to prune old backup {BackupFile}.", files[i].FullName);
            }
        }
    }

    private async Task TryCleanDirectoryAsync(string directory, string description)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                await FileUtils.CleanDirectoryAsync(directory);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort cleanup could not clean {Description} at {Directory}.", description, directory);
        }
    }

    private void TryDeleteFile(string path, string description)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Best-effort cleanup could not delete {Description} at {Path}.", description, path);
        }
    }

    private void SaveMetadata(InstanceMetadata metadata, string serverDir)
    {
        var metaFile = Path.Combine(serverDir, ".pocket-mc.json");
        var json = System.Text.Json.JsonSerializer.Serialize(metadata,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        FileUtils.AtomicWriteAllText(metaFile, json);
    }
}

