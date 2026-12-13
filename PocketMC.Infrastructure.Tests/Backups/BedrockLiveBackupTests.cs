using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Players;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Backups;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Infrastructure.Instances;

namespace PocketMC.Infrastructure.Tests.Backups;

public sealed class BedrockLiveBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PocketMC-BedrockBackup-" + Guid.NewGuid().ToString("N"));

    public BedrockLiveBackupTests() => Directory.CreateDirectory(_root);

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

    private string WriteFile(string relative, string content)
    {
        string full = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return full;
    }

    private TestableBackupService CreateBackupService(IServerProcess? process, bool isRunning)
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

        return new TestableBackupService(
            processManager,
            new ServerConfigurationService(null!, null!),
            settings,
            cloud,
            process,
            isRunning);
    }

    [Fact]
    public async Task RunBackupAsync_RunningBedrockServer_UsesSaveHoldQueryResumeAndTruncatesSnapshot()
    {
        WriteFile("server.properties", "level-name=Bedrock level\n");
        string worldDir = Path.Combine(_root, "worlds", "Bedrock level");
        WriteFile("worlds/Bedrock level/level.dat", "LEVELDAT_V1");
        WriteFile("worlds/Bedrock level/world_behavior_packs.json", "[{\"pack_id\":\"abc\"}]");
        // Simulate LevelDB file with trailing pre-allocated bytes past the save query length (16 bytes vs 24 bytes on disk).
        string currentPath = WriteFile("worlds/Bedrock level/db/CURRENT", "MANIFEST-000002\nTRAILING");
        string lockPath = WriteFile("worlds/Bedrock level/db/LOCK", string.Empty);

        using var lockStream = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var sharedCurrentStream = new FileStream(currentPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var processMock = new Mock<IServerProcess>();
        processMock.SetupGet(p => p.State).Returns(ServerState.Online);
        var commands = new List<string>();
        processMock.Setup(p => p.WriteInputAsync(It.IsAny<string>()))
            .Returns<string>(cmd =>
            {
                commands.Add(cmd);
                if (cmd == "save hold")
                {
                    processMock.Raise(p => p.OnOutputLine += null, "Saving...");
                }
                else if (cmd == "save query")
                {
                    processMock.Raise(p => p.OnOutputLine += null, "Data saved. Files are now ready to be copied.");
                    processMock.Raise(p => p.OnOutputLine += null, "Bedrock level/db/CURRENT:16, Bedrock level/level.dat:11");
                }
                else if (cmd == "save resume")
                {
                    processMock.Raise(p => p.OnOutputLine += null, "Changes to the world are resumed.");
                }
                return Task.CompletedTask;
            });

        var service = CreateBackupService(processMock.Object, isRunning: true);
        var metadata = new InstanceMetadata { Id = Guid.NewGuid(), Name = "Bedrock Survival", ServerType = "Bedrock", MaxBackupsToKeep = 3 };

        await service.RunBackupAsync(metadata, _root, isManualBackup: false);

        Assert.Equal(new[] { "save hold", "save query", "save resume" }, commands);
        string zipPath = Directory.GetFiles(Path.Combine(_root, "backups"), "*.zip").Single();
        using var zip = ZipFile.OpenRead(zipPath);

        Assert.Null(zip.GetEntry("worlds/Bedrock level/db/LOCK"));
        var currentEntry = zip.GetEntry("worlds/Bedrock level/db/CURRENT");
        Assert.NotNull(currentEntry);
        using (var reader = new StreamReader(currentEntry.Open(), Encoding.UTF8))
        {
            Assert.Equal("MANIFEST-000002\n", await reader.ReadToEndAsync());
        }

        Assert.NotNull(zip.GetEntry("worlds/Bedrock level/level.dat"));
        Assert.NotNull(zip.GetEntry("worlds/Bedrock level/world_behavior_packs.json"));
        Assert.Single(BackupManifest.Load(_root).Entries);
    }

    [Fact]
    public async Task RunBackupAsync_RunningBedrockServer_WhenSaveResumeNotConfirmed_ThrowsCriticalError()
    {
        WriteFile("server.properties", "level-name=Bedrock level\n");
        WriteFile("worlds/Bedrock level/level.dat", "LEVELDAT");
        WriteFile("worlds/Bedrock level/db/CURRENT", "MANIFEST-000002\n");

        var processMock = new Mock<IServerProcess>();
        processMock.SetupGet(p => p.State).Returns(ServerState.Online);
        processMock.Setup(p => p.WriteInputAsync(It.IsAny<string>()))
            .Returns<string>(cmd =>
            {
                if (cmd == "save query")
                {
                    processMock.Raise(p => p.OnOutputLine += null, "Data saved. Files are now ready to be copied.");
                    processMock.Raise(p => p.OnOutputLine += null, "Bedrock level/db/CURRENT:16, Bedrock level/level.dat:8");
                }
                // Intentionally never confirm "save resume"
                return Task.CompletedTask;
            });

        var service = CreateBackupService(processMock.Object, isRunning: true);
        var metadata = new InstanceMetadata { Id = Guid.NewGuid(), Name = "Bedrock", ServerType = "Bedrock" };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunBackupAsync(metadata, _root));
        Assert.Contains("save resume", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "backups"), "*.zip"));
    }

    [Fact]
    public async Task RunBackupAsync_RunningBedrockServer_WhenSaveQueryTimesOut_ReleasesHoldWithSaveResume()
    {
        WriteFile("server.properties", "level-name=Bedrock level\n");
        WriteFile("worlds/Bedrock level/level.dat", "LEVELDAT");

        var processMock = new Mock<IServerProcess>();
        processMock.SetupGet(p => p.State).Returns(ServerState.Online);
        var commands = new List<string>();
        processMock.Setup(p => p.WriteInputAsync(It.IsAny<string>()))
            .Returns<string>(cmd =>
            {
                commands.Add(cmd);
                if (cmd == "save resume")
                {
                    processMock.Raise(p => p.OnOutputLine += null, "Changes to the level are resumed.");
                }
                return Task.CompletedTask;
            });

        var service = CreateBackupService(processMock.Object, isRunning: true);
        var metadata = new InstanceMetadata { Id = Guid.NewGuid(), Name = "Bedrock", ServerType = "Bedrock" };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunBackupAsync(metadata, _root));
        Assert.Contains("save query", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("save hold", commands[0]);
        Assert.Equal("save resume", commands[^1]);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "backups"), "*.zip"));
    }

    [Fact]
    public async Task RunBackupAsync_RunningPocketMineServer_StillRequiresStop()
    {
        WriteFile("worlds/world/level.dat", "PM");

        var processMock = new Mock<IServerProcess>();
        processMock.SetupGet(p => p.State).Returns(ServerState.Online);

        var service = CreateBackupService(processMock.Object, isRunning: true);
        var metadata = new InstanceMetadata { Id = Guid.NewGuid(), Name = "PocketMine", ServerType = "Pocketmine (PHP)" };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunBackupAsync(metadata, _root));
        Assert.Contains("PocketMine", ex.Message, StringComparison.OrdinalIgnoreCase);
        processMock.Verify(p => p.WriteInputAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void TryParseBedrockSaveQueryLine_HandlesTimestampsCustomLevelAndRejectsTraversal()
    {
        string worldDir = Path.Combine(_root, "worlds", "My World");
        var parsed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        bool result = BackupService.TryParseBedrockSaveQueryLine(
            "[2026-10-16 01:51:00 INFO] My World/db/000003.log:128, My World/level.dat:2938, ../escape.txt:10",
            "My World",
            worldDir,
            parsed);

        Assert.True(result);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(128, parsed["db/000003.log"]);
        Assert.Equal(2938, parsed["level.dat"]);
        Assert.False(parsed.ContainsKey("../escape.txt"));
    }

    [Fact]
    public async Task RunBackupAsync_OnlineJavaWithoutRcon_SyncsAndResumesViaConsole()
    {
        WriteFile("server.properties", "level-name=world\n");
        WriteFile(Path.Combine("world", "level.dat"), "world-data");

        var commands = new List<string>();
        var processMock = new Mock<IServerProcess>();
        processMock.SetupGet(p => p.State).Returns(ServerState.Online);
        processMock.Setup(p => p.WriteInputAsync(It.IsAny<string>()))
            .Callback<string>(cmd =>
            {
                commands.Add(cmd);
                if (cmd == "save-all flush")
                {
                    processMock.Raise(p => p.OnOutputLine += null!, "[12:00:00] [Server thread/INFO]: Saved the game");
                }
            })
            .Returns(Task.CompletedTask);

        var service = CreateBackupService(processMock.Object, isRunning: true);
        var metadata = new InstanceMetadata { Id = Guid.NewGuid(), Name = "Paper", ServerType = "Paper" };

        await service.RunBackupAsync(metadata, _root);

        Assert.Single(Directory.GetFiles(Path.Combine(_root, "backups"), "*.zip"));
        Assert.Equal(new[] { "save-off", "save-all flush", "save-on" }, commands);
    }

    private sealed class TestableBackupService : BackupService
    {
        private readonly IServerProcess? _process;
        private readonly bool _isRunning;

        public TestableBackupService(
            ServerProcessManager processManager,
            ServerConfigurationService configService,
            SettingsManager settingsManager,
            CloudBackupService cloudService,
            IServerProcess? process,
            bool isRunning)
            : base(processManager, configService, settingsManager, cloudService, NullLogger<BackupService>.Instance)
        {
            _process = process;
            _isRunning = isRunning;
            BedrockSaveTimeout = TimeSpan.FromMilliseconds(250);
            BedrockSavePollInterval = TimeSpan.FromMilliseconds(40);
            BedrockSettleDelay = TimeSpan.FromMilliseconds(10);
            BedrockResumeTimeout = TimeSpan.FromMilliseconds(150);
        }

        internal override (bool IsRunning, IServerProcess? Process) GetServerProcessState(Guid instanceId)
            => (_isRunning, _process);
    }
}
