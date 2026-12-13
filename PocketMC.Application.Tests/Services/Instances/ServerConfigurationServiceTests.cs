using PocketMC.Application.Services.Shell;
using PocketMC.Application.Interfaces.Instances;
using Moq;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Interfaces;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Domain.Models;

namespace PocketMC.Application.Tests.Services.Instances;

public sealed class ServerConfigurationServiceTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(Path.GetTempPath(), "PocketMC.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Load_WhenBooleanValuesAreUpperCase_TheyAreHonored()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Bool Case Test", "");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllLines(
            Path.Combine(serverDir, "server.properties"),
            new[] { "pvp=TRUE", "allow-nether=TRUE", "online-mode=FALSE", "enable-command-block=TrUe" },
            new UTF8Encoding(false));

        var configuration = service.Load(metadata, serverDir);

        Assert.True(configuration.Pvp);
        Assert.True(configuration.AllowNether);
        Assert.False(configuration.OnlineMode);
        Assert.True(configuration.AllowCommandBlock);
    }

    [Fact]
    public void TryValidateConfiguration_RejectsInvalidServerPortValues()
    {
        (string?, bool)[] ports =
        {
            ("25565", true),
            ("1", true),
            ("65535", true),
            ("0", false),
            ("99999", false),
            ("abc", false),
            ("", false),
            (null, false)
        };

        foreach ((string? port, bool isValid) in ports)
        {
            var configuration = new ServerConfiguration { ServerPort = port ?? "", MaxPlayers = "20" };
            bool ok = ServerConfigurationService.TryValidateConfiguration(configuration, out string? error);
            Assert.True(ok == isValid, $"port '{port}' expected valid={isValid} (got {ok}), error={error}");
        }
    }

    [Fact]
    public void TryValidateConfiguration_RejectsInvalidMaxPlayersValues()
    {
        foreach (string maxPlayers in new[] { "abc", "-5", "" })
        {
            var configuration = new ServerConfiguration { ServerPort = "25565", MaxPlayers = maxPlayers };
            Assert.False(ServerConfigurationService.TryValidateConfiguration(configuration, out string? error));
            Assert.Contains("max players", error, StringComparison.OrdinalIgnoreCase);
        }

        var valid = new ServerConfiguration { ServerPort = "25565", MaxPlayers = "100" };
        Assert.True(ServerConfigurationService.TryValidateConfiguration(valid, out _));
    }

    [Fact]
    public void TryValidateConfiguration_RejectsInvalidBedrockPortWhenPresent()
    {
        var configuration = new ServerConfiguration { ServerPort = "19132", ServerPortV6 = "19133", MaxPlayers = "20" };
        Assert.True(ServerConfigurationService.TryValidateConfiguration(configuration, out _));

        configuration.ServerPortV6 = "0";
        Assert.False(ServerConfigurationService.TryValidateConfiguration(configuration, out string? error));
        Assert.Contains("ipv6", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_SeparatesCoreAndAdvancedServerProperties()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Settings Test", "");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllLines(
            Path.Combine(serverDir, "server.properties"),
            new[] { "motd=Hello", "max-players=12", "view-distance=9", "entity-broadcast-range-percentage=75" },
            new UTF8Encoding(false));

        var configuration = service.Load(metadata, serverDir);

        Assert.Equal("Hello", configuration.Motd);
        Assert.Equal("12", configuration.MaxPlayers);
        Assert.Equal("9", configuration.ViewDistance);
        Assert.Equal("75", configuration.AdvancedProperties["entity-broadcast-range-percentage"]);
        Assert.Equal("Hello", configuration.AllProperties["motd"]);
        Assert.Equal("12", configuration.AllProperties["max-players"]);
        Assert.Equal("9", configuration.AllProperties["view-distance"]);
        Assert.False(configuration.AdvancedProperties.ContainsKey("motd"));
        Assert.False(configuration.AdvancedProperties.ContainsKey("view-distance"));
    }

    [Fact]
    public void Save_UpdatesMetadataAndServerProperties()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Settings Save Test", "");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "motd=Old" + Environment.NewLine, new UTF8Encoding(false));

        var configuration = new ServerConfiguration
        {
            MinRamMb = 2048,
            MaxRamMb = 6144,
            Motd = "New",
            MaxPlayers = "30",
            ServerPort = "25566",
            SpawnProtection = "8",
            LevelType = "minecraft:flat",
            Gamemode = "creative",
            Difficulty = "hard",
            Pvp = true,
            AllowNether = true
        };
        configuration.AdvancedProperties["entity-broadcast-range-percentage"] = "75";
        configuration.ViewDistance = "10";

        service.Save(metadata, serverDir, configuration);

        var props = ServerPropertiesParser.Read(Path.Combine(serverDir, "server.properties"));
        Assert.Equal("New", props["motd"]);
        Assert.Equal("30", props["max-players"]);
        Assert.Equal("10", props["view-distance"]);
        Assert.Equal("75", props["entity-broadcast-range-percentage"]);

        var metadataJson = File.ReadAllText(Path.Combine(serverDir, ".pocket-mc.json"));
        var savedMetadata = JsonSerializer.Deserialize<InstanceMetadata>(metadataJson)!;
        Assert.Equal(2048, savedMetadata.MinRamMb);
        Assert.Equal(6144, savedMetadata.MaxRamMb);
    }

    [Fact]
    public void Load_BedrockUsesServerNameAndBedrockDefaults()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Bedrock Settings Test", "", "Bedrock Dedicated Server");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllLines(
            Path.Combine(serverDir, "server.properties"),
            new[]
            {
                "server-name=Bedrock Realm",
                "server-port=19132",
                "server-portv6=19133",
                "allow-cheats=true",
                "texturepack-required=true",
                "default-player-permission-level=operator",
                "tick-distance=8"
            },
            new UTF8Encoding(false));

        var configuration = service.Load(metadata, serverDir);

        Assert.Equal("Bedrock Realm", configuration.Motd);
        Assert.Equal("19132", configuration.ServerPort);
        Assert.Equal("19133", configuration.ServerPortV6);
        Assert.True(configuration.AllowCheats);
        Assert.True(configuration.TexturepackRequired);
        Assert.Equal("operator", configuration.DefaultPlayerPermissionLevel);
        Assert.Equal("8", configuration.TickDistance);
    }

    [Fact]
    public void Save_BedrockWritesBedrockPropertiesAndSkipsJavaOnlyKeys()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Bedrock Save Test", "", "Bedrock Dedicated Server");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-type=minecraft:normal" + Environment.NewLine, new UTF8Encoding(false));

        var configuration = new ServerConfiguration
        {
            Motd = "Bedrock Name",
            MaxPlayers = "12",
            ServerPort = "19132",
            ServerPortV6 = "19134",
            Gamemode = "creative",
            Difficulty = "normal",
            OnlineMode = true,
            Pvp = true,
            WhiteList = false,
            AllowCheats = true,
            TexturepackRequired = true,
            DefaultPlayerPermissionLevel = "member",
            TickDistance = "6"
        };

        service.Save(metadata, serverDir, configuration);

        var props = ServerPropertiesParser.Read(Path.Combine(serverDir, "server.properties"));
        Assert.Equal("Bedrock Name", props["server-name"]);
        Assert.Equal("19134", props["server-portv6"]);
        Assert.Equal("true", props["allow-cheats"]);
        Assert.Equal("true", props["texturepack-required"]);
        Assert.Equal("member", props["default-player-permission-level"]);
        Assert.Equal("6", props["tick-distance"]);
        Assert.False(props.ContainsKey("motd"));
        Assert.False(props.ContainsKey("level-type"));
        Assert.False(props.ContainsKey("allow-nether"));
        Assert.False(props.ContainsKey("enable-command-block"));
    }

    [Fact]
    public void Save_JavaWritesJavaPropertiesAndSkipsBedrockOnlyKeys()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Java Save Test", "", "Paper");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "server-name=Old Bedrock Name" + Environment.NewLine, new UTF8Encoding(false));

        var configuration = new ServerConfiguration
        {
            Motd = "Java MOTD",
            MaxPlayers = "20",
            ServerPort = "25565",
            SpawnProtection = "16",
            LevelType = "minecraft:flat",
            Gamemode = "survival",
            Difficulty = "easy",
            Pvp = true,
            AllowNether = true,
            AllowFlight = false,
            AllowCommandBlock = false,
            AllowCheats = true,
            TexturepackRequired = true
        };

        service.Save(metadata, serverDir, configuration);

        var props = ServerPropertiesParser.Read(Path.Combine(serverDir, "server.properties"));
        Assert.Equal("Java MOTD", props["motd"]);
        Assert.Equal("minecraft:flat", props["level-type"]);
        Assert.Equal("true", props["allow-nether"]);
        Assert.False(props.ContainsKey("server-name"));
        Assert.False(props.ContainsKey("allow-cheats"));
        Assert.False(props.ContainsKey("texturepack-required"));
    }

    [Fact]
    public void LoadRawProperties_WhenFileIsOpenWithReadWriteShare_ReadsSuccessfully()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Shared File Test", "");
        string serverDir = registry.GetPath(metadata.Id)!;
        string propsPath = Path.Combine(serverDir, "server.properties");
        File.WriteAllText(propsPath, "motd=SharedAccessTest\nmax-players=20\n", Encoding.UTF8);

        // Open file with FileShare.ReadWrite mimicking an active Minecraft server process
        using var fs = new FileStream(propsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        string content = service.LoadRawProperties(serverDir);

        Assert.Contains("motd=SharedAccessTest", content);
        Assert.Contains("max-players=20", content);
    }

    [Fact]
    public void LoadRawProperties_WhenFileDoesNotExist_ReturnsEmptyString()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        string content = service.LoadRawProperties(Path.Combine(_tempDirectory, "NonExistentServer"));
        Assert.Equal(string.Empty, content);
    }

    [Fact]
    public void SaveAndLoad_PersistsScheduledRebootSettings()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Reboot Test", "");
        string serverDir = registry.GetPath(metadata.Id)!;

        var configuration = new ServerConfiguration
        {
            EnableScheduledReboot = true,
            ScheduledRebootMode = "Interval",
            ScheduledRebootTime = "06:30",
            ScheduledRebootIntervalHours = 12,
            ScheduledRebootWarning = true,
            ScheduledRebootWarningSeconds = 120
        };

        service.Save(metadata, serverDir, configuration);

        var loadedConfig = service.Load(metadata, serverDir);
        Assert.True(loadedConfig.EnableScheduledReboot);
        Assert.Equal("Interval", loadedConfig.ScheduledRebootMode);
        Assert.Equal("06:30", loadedConfig.ScheduledRebootTime);
        Assert.Equal(12, loadedConfig.ScheduledRebootIntervalHours);
        Assert.True(loadedConfig.ScheduledRebootWarning);
        Assert.Equal(120, loadedConfig.ScheduledRebootWarningSeconds);

        var metadataJson = File.ReadAllText(Path.Combine(serverDir, ".pocket-mc.json"));
        var savedMetadata = JsonSerializer.Deserialize<InstanceMetadata>(metadataJson)!;
        Assert.True(savedMetadata.EnableScheduledReboot);
        Assert.Equal("Interval", savedMetadata.ScheduledRebootMode);
        Assert.Equal("06:30", savedMetadata.ScheduledRebootTime);
        Assert.Equal(12, savedMetadata.ScheduledRebootIntervalHours);
        Assert.True(savedMetadata.ScheduledRebootWarning);
        Assert.Equal(120, savedMetadata.ScheduledRebootWarningSeconds);
    }

    [Fact]
    public void Load_WhenOnlineModeMissing_DefaultsToTrue()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("Online Mode Default Test", "", "Paper");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "motd=Hello" + Environment.NewLine, new UTF8Encoding(false));

        var configuration = service.Load(metadata, serverDir);

        Assert.True(configuration.OnlineMode);
    }

    [Fact]
    public void Save_PocketMineUsesWhiteListAndSkipsBedrockOnlyKeys()
    {
        var manager = CreateManager(out var registry, out _);
        var service = new ServerConfigurationService(manager, Mock.Of<IGeyserDetector>());
        var metadata = manager.CreateInstance("PocketMine Save Test", "", "Pocketmine (PHP)");
        string serverDir = registry.GetPath(metadata.Id)!;
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "allow-list=true\nserver-portv6=19133\n", new UTF8Encoding(false));

        var configuration = new ServerConfiguration
        {
            Motd = "PM Server",
            MaxPlayers = "20",
            ServerPort = "19132",
            WhiteList = true,
            OnlineMode = true,
            AllowFlight = true,
            SpawnProtection = "12"
        };

        service.Save(metadata, serverDir, configuration);

        var props = ServerPropertiesParser.Read(Path.Combine(serverDir, "server.properties"));
        Assert.Equal("true", props["white-list"]);
        Assert.Equal("true", props["allow-flight"]);
        Assert.Equal("12", props["spawn-protection"]);
        Assert.False(props.ContainsKey("allow-list"));
        Assert.False(props.ContainsKey("server-portv6"));
    }

    private sealed class MockAssetProvider : PocketMC.Application.Interfaces.IAssetProvider
    {
        public Stream? GetAssetStream(string assetName) => null;
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private InstanceManager CreateManager(out InstanceRegistry registry, out InstancePathService pathService)
    {
        var state = new ApplicationState();
        state.ApplySettings(new AppSettings { AppRootPath = _tempDirectory });

        pathService = new InstancePathService(state);
        registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);

        return new InstanceManager(registry, pathService, state, new MockAssetProvider(), NullLogger<InstanceManager>.Instance, new EmptyServiceProvider());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            foreach (var file in Directory.GetFiles(_tempDirectory, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_tempDirectory, recursive: true);
        }
    }
}



