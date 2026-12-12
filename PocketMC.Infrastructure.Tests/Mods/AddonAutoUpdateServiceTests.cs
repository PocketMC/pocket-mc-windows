using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Interfaces.Mods;
using PocketMC.Application.Services.Mods;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Http;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Infrastructure.Mods;

namespace PocketMC.Infrastructure.Tests.Mods;

public sealed class AddonAutoUpdateServiceTests : IDisposable
{
    private readonly string _serverDir = Path.Combine(Path.GetTempPath(), "pmc-autoupdate-" + Guid.NewGuid().ToString("N"));

    public AddonAutoUpdateServiceTests() => Directory.CreateDirectory(_serverDir);

    public void Dispose()
    {
        try { Directory.Delete(_serverDir, true); } catch { }
    }

    [Theory]
    [InlineData("Vanilla")]
    [InlineData("Forge")]
    [InlineData("Paper")]
    public async Task CheckAndPromptUpdatesAsync_ChecksEnabledDataPacksAcrossJavaEngines_SkipsDisabled(string serverType)
    {
        string worldDir = Path.Combine(_serverDir, "world");
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks.disabled"));

        CreateMinimalZip(Path.Combine(worldDir, "datapacks", "enabled-pack.zip"), "pack.mcmeta", """{"pack":{"pack_format":48,"description":"ok"}}""");
        CreateMinimalZip(Path.Combine(worldDir, "datapacks.disabled", "disabled-pack.zip"), "pack.mcmeta", """{"pack":{"pack_format":48,"description":"disabled"}}""");

        var dpManifest = new AddonManifestService(null, "datapack_manifest.json");
        await dpManifest.RegisterInstallAsync(_serverDir, "Modrinth", "dp-enabled", "v1", "enabled-pack.zip", "Enabled DP", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");
        await dpManifest.RegisterInstallAsync(_serverDir, "Modrinth", "dp-disabled", "v1", "disabled-pack.zip", "Disabled DP", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");

        string updatedBytesPath = Path.Combine(_serverDir, "new-dp.zip");
        CreateMinimalZip(updatedBytesPath, "pack.mcmeta", """{"pack":{"pack_format":48,"description":"updated"}}""");
        byte[] zipBytes = await File.ReadAllBytesAsync(updatedBytesPath);

        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns("Modrinth");
        providerMock.Setup(p => p.GetLatestVersionAsync("dp-enabled", "1.21.1", It.IsAny<IReadOnlyList<string>>()))
            .ReturnsAsync(new MarketplaceVersion
            {
                Id = "v2",
                Name = "2.0.0",
                VersionNumber = "2.0.0",
                ProjectId = "dp-enabled",
                ProjectTitle = "Enabled DP",
                FileName = "enabled-pack-2.0.0.zip",
                DownloadUrl = "https://cdn.modrinth.com/data/dp-enabled/versions/v2/enabled-pack-2.0.0.zip"
            });

        var installer = CreateFileInstaller(zipBytes);
        var dataPackService = new DataPackInstallService(new[] { providerMock.Object }, installer, dpManifest);

        var addonManifest = new AddonManifestService();
        var stateStore = new AddonStateStore();
        var lifecycle = new Mock<IServerLifecycleService>().Object;
        var inventory = new AddonInventoryService(addonManifest, stateStore, lifecycle);
        var addonUpdateSvc = new AddonUpdateService(addonManifest, null!, null!, null!, null!, installer);
        var addonCheckSvc = new AddonUpdateCheckService(addonManifest, addonUpdateSvc);

        IReadOnlyList<AutoUpdateDialogItem>? capturedItems = null;
        var dialogMock = new Mock<IAddonAutoUpdateDialog>();
        dialogMock.Setup(d => d.ShowAutoUpdateDialogAsync(
                It.IsAny<IReadOnlyList<AutoUpdateDialogItem>>(),
                It.IsAny<Func<AutoUpdateDialogItem, IProgress<DownloadProgress>, CancellationToken, Task>>()))
            .Returns<IReadOnlyList<AutoUpdateDialogItem>, Func<AutoUpdateDialogItem, IProgress<DownloadProgress>, CancellationToken, Task>>(async (items, installAction) =>
            {
                capturedItems = items;
                foreach (var item in items)
                {
                    await installAction(item, new Progress<DownloadProgress>(), CancellationToken.None);
                }
                return true;
            });

        var autoUpdater = new AddonAutoUpdateService(
            addonCheckSvc,
            addonUpdateSvc,
            addonManifest,
            inventory,
            dialogMock.Object,
            NullLogger<AddonAutoUpdateService>.Instance,
            dataPackService);

        var metadata = new InstanceMetadata
        {
            Name = "StartupTest",
            ServerType = serverType,
            MinecraftVersion = "1.21.1",
            AutoUpdateAddons = false,
            AutoUpdateDataPacks = true
        };

        bool installed = await autoUpdater.CheckAndPromptUpdatesAsync(metadata, _serverDir);

        Assert.True(installed);
        Assert.NotNull(capturedItems);
        var single = Assert.Single(capturedItems!);
        Assert.Equal("Enabled DP", single.DisplayName);
        Assert.Equal("1.0.0", single.InstalledVersion);
        Assert.Equal("2.0.0", single.LatestVersion);

        providerMock.Verify(p => p.GetLatestVersionAsync("dp-disabled", It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()), Times.Never);
        Assert.True(File.Exists(Path.Combine(worldDir, "datapacks", "enabled-pack-2.0.0.zip")));
        Assert.False(File.Exists(Path.Combine(worldDir, "datapacks", "enabled-pack.zip")));
    }

    [Fact]
    public async Task CheckAndPromptUpdatesAsync_DoesNotCheckDataPacksWhenAutoUpdateDataPacksIsFalse()
    {
        string worldDir = Path.Combine(_serverDir, "world");
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
        CreateMinimalZip(Path.Combine(worldDir, "datapacks", "pack.zip"), "pack.mcmeta", """{"pack":{"pack_format":48,"description":"ok"}}""");

        var dpManifest = new AddonManifestService(null, "datapack_manifest.json");
        await dpManifest.RegisterInstallAsync(_serverDir, "Modrinth", "dp-1", "v1", "pack.zip");

        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns("Modrinth");

        var dataPackService = new DataPackInstallService(new[] { providerMock.Object }, CreateFileInstaller(Array.Empty<byte>()), dpManifest);
        var addonManifest = new AddonManifestService();
        var stateStore = new AddonStateStore();
        var lifecycle = new Mock<IServerLifecycleService>().Object;
        var inventory = new AddonInventoryService(addonManifest, stateStore, lifecycle);
        var addonUpdateSvc = new AddonUpdateService(addonManifest, null!, null!, null!, null!, CreateFileInstaller(Array.Empty<byte>()));
        var addonCheckSvc = new AddonUpdateCheckService(addonManifest, addonUpdateSvc);

        var dialogMock = new Mock<IAddonAutoUpdateDialog>();
        var autoUpdater = new AddonAutoUpdateService(
            addonCheckSvc,
            addonUpdateSvc,
            addonManifest,
            inventory,
            dialogMock.Object,
            NullLogger<AddonAutoUpdateService>.Instance,
            dataPackService);

        var metadata = new InstanceMetadata
        {
            Name = "NoAuto",
            ServerType = "Vanilla",
            MinecraftVersion = "1.21.1",
            AutoUpdateAddons = false,
            AutoUpdateDataPacks = false
        };

        bool installed = await autoUpdater.CheckAndPromptUpdatesAsync(metadata, _serverDir);

        Assert.False(installed);
        providerMock.Verify(p => p.GetLatestVersionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()), Times.Never);
        dialogMock.Verify(d => d.ShowAutoUpdateDialogAsync(It.IsAny<IReadOnlyList<AutoUpdateDialogItem>>(), It.IsAny<Func<AutoUpdateDialogItem, IProgress<DownloadProgress>, CancellationToken, Task>>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckAndPromptUpdatesAsync_ChecksEnabledResourcePackOnStartupAndSkipsDisabled(bool packEnabled)
    {
        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns("Modrinth");
        providerMock.Setup(p => p.GetLatestVersionAsync("rp-1", "1.21.1", It.IsAny<IReadOnlyList<string>>()))
            .ReturnsAsync(new MarketplaceVersion
            {
                Id = "v2",
                Name = "2.0.0",
                VersionNumber = "2.0.0",
                ProjectId = "rp-1",
                ProjectTitle = "Startup RP",
                FileName = "startup-rp-2.0.zip",
                DownloadUrl = "https://cdn.modrinth.com/data/rp-1/versions/v2/startup-rp-2.0.zip",
                Sha1Hash = "sha2"
            });

        var rpService = new ServerResourcePackService(new[] { providerMock.Object });
        await rpService.ApplySelectionAsync(_serverDir, new ResourcePackSelection(
            DownloadUrl: "https://cdn.modrinth.com/data/rp-1/versions/v1/startup-rp-1.0.zip",
            Sha1Hash: "sha1",
            FileName: "startup-rp-1.0.zip",
            DisplayName: "Startup RP",
            Provider: "Modrinth",
            ProjectId: "rp-1",
            VersionId: "v1",
            VersionName: "1.0.0",
            MinecraftVersion: "1.21.1",
            IconUrl: "https://cdn.modrinth.com/data/rp-1/icon.png"), enabled: packEnabled);

        var addonManifest = new AddonManifestService();
        var stateStore = new AddonStateStore();
        var lifecycle = new Mock<IServerLifecycleService>().Object;
        var inventory = new AddonInventoryService(addonManifest, stateStore, lifecycle);
        var addonUpdateSvc = new AddonUpdateService(addonManifest, null!, null!, null!, null!, CreateFileInstaller(Array.Empty<byte>()));
        var addonCheckSvc = new AddonUpdateCheckService(addonManifest, addonUpdateSvc);

        var dialogMock = new Mock<IAddonAutoUpdateDialog>();
        dialogMock.Setup(d => d.ShowAutoUpdateDialogAsync(
                It.IsAny<IReadOnlyList<AutoUpdateDialogItem>>(),
                It.IsAny<Func<AutoUpdateDialogItem, IProgress<DownloadProgress>, CancellationToken, Task>>()))
            .Returns<IReadOnlyList<AutoUpdateDialogItem>, Func<AutoUpdateDialogItem, IProgress<DownloadProgress>, CancellationToken, Task>>(async (items, installAction) =>
            {
                foreach (var item in items)
                {
                    await installAction(item, new Progress<DownloadProgress>(), CancellationToken.None);
                }
                return true;
            });

        var autoUpdater = new AddonAutoUpdateService(
            addonCheckSvc,
            addonUpdateSvc,
            addonManifest,
            inventory,
            dialogMock.Object,
            NullLogger<AddonAutoUpdateService>.Instance,
            dataPackService: null,
            resourcePackService: rpService);

        var metadata = new InstanceMetadata
        {
            Name = "ResourcePackAuto",
            ServerType = "Vanilla",
            MinecraftVersion = "1.21.1",
            AutoUpdateResourcePack = true
        };

        bool installed = await autoUpdater.CheckAndPromptUpdatesAsync(metadata, _serverDir);

        Assert.Equal(packEnabled, installed);
        if (packEnabled)
        {
            var props = PocketMC.Application.Services.Instances.ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"));
            Assert.Equal("https://cdn.modrinth.com/data/rp-1/versions/v2/startup-rp-2.0.zip", props["resource-pack"]);
            Assert.Equal("sha2", props["resource-pack-sha1"]);
        }
        else
        {
            providerMock.Verify(p => p.GetLatestVersionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()), Times.Never);
        }
    }

    private static MarketplaceFileInstaller CreateFileInstaller(byte[] payload)
    {
        var httpFactory = new Mock<IHttpClientFactory>();
        httpFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(new StubBytesHandler(payload)));
        return new MarketplaceFileInstaller(
            new DownloaderService(httpFactory.Object, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);
    }

    private static void CreateMinimalZip(string path, string entryName, string content)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private sealed class StubBytesHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        }
    }
}
