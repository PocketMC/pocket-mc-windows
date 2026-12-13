using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Players;
using PocketMC.Application.Services.Shell;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Backups;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Infrastructure.Instances;

namespace PocketMC.Infrastructure.Tests.Backups;

public sealed class BackupRetentionPolicyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PocketMC-BackupRetention-" + Guid.NewGuid().ToString("N"));

    public BackupRetentionPolicyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Fact]
    public async Task RunBackupAsync_WhenAutomatedRetentionDisabled_NeverPrunesExistingBackups()
    {
        var metadata = CreateServerInstance("NoRetention", intervalHours: 12, keepLimit: 1);
        metadata.EnableAutomatedBackupRetention = false;
        string serverDir = Path.Combine(_root, "servers", "noretention");

        string oldSched = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-01", BackupTrigger.Scheduled, DateTime.UtcNow.AddHours(-3));
        string oldManual = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-02", BackupTrigger.Manual, DateTime.UtcNow.AddHours(-2));

        BackupService service = CreateBackupService();
        await service.RunBackupAsync(metadata, serverDir, isManualBackup: true);

        Assert.True(File.Exists(oldSched));
        Assert.True(File.Exists(oldManual));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(serverDir, "backups"), $"world-{metadata.Id:N}-*.zip").Length);
    }

    [Fact]
    public async Task RunBackupAsync_WhenManualBackupsExemptedAndScheduledRuns_KeepsAllManualBackupsAndPrunesScheduledOnly()
    {
        var metadata = CreateServerInstance("ExemptManual", intervalHours: 6, keepLimit: 1);
        metadata.EnableAutomatedBackupRetention = true;
        metadata.ExcludeManualBackupsFromKeepLimit = true;
        string serverDir = Path.Combine(_root, "servers", "exempt");

        string oldSched1 = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-01", BackupTrigger.Scheduled, DateTime.UtcNow.AddHours(-4));
        string oldSched2 = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-02", BackupTrigger.Scheduled, DateTime.UtcNow.AddHours(-3));
        string manual1 = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-03", BackupTrigger.Manual, DateTime.UtcNow.AddHours(-2));
        string manual2 = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-04", BackupTrigger.Manual, DateTime.UtcNow.AddHours(-1));

        BackupService service = CreateBackupService();
        await service.RunBackupAsync(metadata, serverDir, isManualBackup: false);

        // New scheduled backup counts as the 1 kept scheduled backup; old scheduled backups are pruned, both manual backups remain.
        Assert.False(File.Exists(oldSched1));
        Assert.False(File.Exists(oldSched2));
        Assert.True(File.Exists(manual1));
        Assert.True(File.Exists(manual2));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(serverDir, "backups"), $"world-{metadata.Id:N}-*.zip").Length);
    }

    [Fact]
    public async Task RunBackupAsync_WhenManualBackupsExemptedAndManualRuns_DoesNotPruneExistingBackups()
    {
        var metadata = CreateServerInstance("ManualRunSafe", intervalHours: 6, keepLimit: 1);
        metadata.EnableAutomatedBackupRetention = true;
        metadata.ExcludeManualBackupsFromKeepLimit = true;
        string serverDir = Path.Combine(_root, "servers", "manualsafe");

        string sched1 = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-01", BackupTrigger.Scheduled, DateTime.UtcNow.AddHours(-3));
        string manual1 = SeedBackupZip(serverDir, metadata.Id, "2026-01-01-00-00-02", BackupTrigger.Manual, DateTime.UtcNow.AddHours(-2));

        BackupService service = CreateBackupService();
        await service.RunBackupAsync(metadata, serverDir, isManualBackup: true);

        Assert.True(File.Exists(sched1));
        Assert.True(File.Exists(manual1));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(serverDir, "backups"), $"world-{metadata.Id:N}-*.zip").Length);
    }

    [Fact]
    public void BackupSchedulerService_SkipsScheduledRunWhenAutomatedRetentionDisabled()
    {
        var appState = new ApplicationState();
        appState.ApplySettings(new AppSettings { AppRootPath = _root });
        var registry = new InstanceRegistry(new InstancePathService(appState), NullLogger<InstanceRegistry>.Instance);
        var metadata = CreateServerInstance("DisabledSchedule", intervalHours: 1, keepLimit: 2);
        metadata.EnableAutomatedBackupRetention = false;
        metadata.LastBackupTime = DateTime.UtcNow.AddDays(-2);
        string serverDir = Path.Combine(_root, "servers", "disabled-schedule");
        Directory.CreateDirectory(serverDir);
        registry.Register(metadata, serverDir);

        var service = CreateBackupService();
        var scheduler = new BackupSchedulerService(appState, service, registry, NullLogger<BackupSchedulerService>.Instance);

        MethodInfo? onTick = typeof(BackupSchedulerService).GetMethod("OnTimerTick", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(onTick);
        onTick!.Invoke(scheduler, new object?[] { null, null! });

        // Give async void tick a short window; no backup folder should be created because automated retention is disabled.
        Thread.Sleep(200);
        Assert.False(Directory.Exists(Path.Combine(serverDir, "backups")));
    }

    private InstanceMetadata CreateServerInstance(string folderSlug, int intervalHours, int keepLimit)
    {
        string serverDir = Path.Combine(_root, "servers", folderSlug.ToLowerInvariant().Replace(' ', '-'));
        if (folderSlug == "NoRetention") serverDir = Path.Combine(_root, "servers", "noretention");
        if (folderSlug == "ExemptManual") serverDir = Path.Combine(_root, "servers", "exempt");
        if (folderSlug == "ManualRunSafe") serverDir = Path.Combine(_root, "servers", "manualsafe");
        if (folderSlug == "DisabledSchedule") serverDir = Path.Combine(_root, "servers", "disabled-schedule");

        Directory.CreateDirectory(Path.Combine(serverDir, "world"));
        File.WriteAllText(Path.Combine(serverDir, "world", "level.dat"), "DATA", Encoding.UTF8);

        return new InstanceMetadata
        {
            Id = Guid.NewGuid(),
            Name = folderSlug,
            ServerType = "Paper",
            MinecraftVersion = "1.21.4",
            BackupIntervalHours = intervalHours,
            MaxBackupsToKeep = keepLimit
        };
    }

    private static string SeedBackupZip(string serverDir, Guid instanceId, string stamp, BackupTrigger trigger, DateTime createdUtc)
    {
        string backupsDir = Path.Combine(serverDir, "backups");
        Directory.CreateDirectory(backupsDir);
        string fileName = $"world-{instanceId:N}-{stamp}.zip";
        string fullPath = Path.Combine(backupsDir, fileName);
        File.WriteAllBytes(fullPath, new byte[] { 80, 75, 5, 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        File.SetCreationTimeUtc(fullPath, createdUtc);

        var manifest = BackupManifest.Load(serverDir);
        manifest.Entries.Add(new BackupMetadataEntry
        {
            FileName = fileName,
            CreatedAtUtc = createdUtc,
            Trigger = trigger,
            SizeBytes = 22,
            Version = manifest.GetNextVersion()
        });
        manifest.Save(serverDir);
        return fullPath;
    }

    private BackupService CreateBackupService()
    {
        var job = (JobObject)RuntimeHelpers.GetUninitializedObject(typeof(JobObject));
        var processManager = new ServerProcessManager(
            job,
            null!,
            null!,
            null!,
            new PlayerListParser(),
            NullLogger<ServerProcessManager>.Instance,
            NullLoggerFactory.Instance);
        var settings = new SettingsManager(Path.Combine(_root, "settings.json"));
        var history = new CloudBackupUploadHistoryStore(
            NullLogger<CloudBackupUploadHistoryStore>.Instance,
            Path.Combine(_root, "history.json"));
        var cloud = new CloudBackupService(
            Array.Empty<PocketMC.Application.Interfaces.Backups.ICloudBackupProvider>(),
            history,
            settings,
            NullLogger<CloudBackupService>.Instance);

        return new BackupService(
            processManager,
            new ServerConfigurationService(null!, new GeyserDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService())),
            settings,
            cloud,
            NullLogger<BackupService>.Instance);
    }
}
