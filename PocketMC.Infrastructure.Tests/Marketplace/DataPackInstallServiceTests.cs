using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Mods;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Http;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Infrastructure.Tests.Marketplace;

public sealed class DataPackInstallServiceTests : IDisposable
{
    private readonly string _server = Path.Combine(Path.GetTempPath(), "pmc-dpi-" + Guid.NewGuid().ToString("N"));

    public DataPackInstallServiceTests() => Directory.CreateDirectory(_server);
    public void Dispose() => Directory.Delete(_server, true);

    private sealed class FakeProvider(string latestId, string providerName = "Modrinth", string releaseType = "release") : IAddonProvider
    {
        public string Name => providerName;
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader) => GetLatestVersionAsync(projectId, mcVersion, new[] { loader });
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
            => Task.FromResult<MarketplaceVersion?>(new MarketplaceVersion
            {
                Id = latestId,
                Name = $"Version {latestId}",
                VersionNumber = latestId,
                ProjectId = projectId,
                ProjectTitle = "Sample Pack",
                FileName = $"pack-{latestId}.zip",
                DownloadUrl = $"https://example.invalid/pack-{latestId}.zip",
                ReleaseType = releaseType
            });
        public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId) => Task.FromResult<MarketplaceVersion?>(null);
        public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId) => Task.FromResult<MarketplaceProjectInfo?>(null);
    }

    private sealed class FallbackMcVersionProvider : IAddonProvider
    {
        public string Name => "Modrinth";
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader) => GetLatestVersionAsync(projectId, mcVersion, new[] { loader });
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
            => string.IsNullOrWhiteSpace(mcVersion)
                ? Task.FromResult<MarketplaceVersion?>(new MarketplaceVersion
                {
                    Id = "v2",
                    Name = "2.0.0",
                    VersionNumber = "2.0.0",
                    ProjectId = projectId,
                    FileName = "pack-v2.zip",
                    DownloadUrl = "https://example.invalid/pack-v2.zip"
                })
                : Task.FromResult<MarketplaceVersion?>(null);
        public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId) => Task.FromResult<MarketplaceVersion?>(null);
        public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId) => Task.FromResult<MarketplaceProjectInfo?>(null);
    }

    private async Task<DataPackInstallService> CreateAsync(string latestId)
    {
        var manifest = new AddonManifestService();
        await manifest.RegisterInstallAsync(_server, "Modrinth", "proj", "v1", "pack.zip");
        return new DataPackInstallService(new[] { new FakeProvider(latestId) }, null!, manifest);
    }

    private sealed class LoaderRecordingProvider : IAddonProvider
    {
        public IReadOnlyList<string>? LastLoaders;
        public string Name => "Modrinth";
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader) => GetLatestVersionAsync(projectId, mcVersion, new[] { loader });
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
        {
            LastLoaders = loaderCandidates;
            return Task.FromResult<MarketplaceVersion?>(null);
        }
        public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId) => Task.FromResult<MarketplaceVersion?>(null);
        public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId) => Task.FromResult<MarketplaceProjectInfo?>(null);
    }

    [Fact]
    public async Task CheckUpdate_AsksModrinthForDatapackLoader()
    {
        var manifest = new AddonManifestService();
        await manifest.RegisterInstallAsync(_server, "Modrinth", "proj", "v1", "pack.zip");
        var provider = new LoaderRecordingProvider();
        await new DataPackInstallService(new[] { provider }, null!, manifest).CheckUpdateAsync(_server, "pack.zip", "1.21");
        Assert.Equal(new[] { "datapack" }, provider.LastLoaders);
    }

    [Fact]
    public async Task CheckUpdate_ReturnsNewerVersion()
        => Assert.Equal("v2", (await (await CreateAsync("v2")).CheckUpdateAsync(_server, "pack.zip", "1.21"))?.Id);

    [Fact]
    public async Task CheckUpdate_NullWhenCurrent()
        => Assert.Null(await (await CreateAsync("v1")).CheckUpdateAsync(_server, "pack.zip", "1.21"));

    [Fact]
    public async Task CheckUpdate_NullForUntrackedPack()
        => Assert.Null(await (await CreateAsync("v2")).CheckUpdateAsync(_server, "manual.zip", "1.21"));

    [Fact]
    public async Task CheckUpdateDetailed_SupportsCurseForgeAndReleaseWarnings()
    {
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(_server, "CurseForge", "cf-99", "file-1", "cf-pack.zip", "CF Pack", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");

        var svc = new DataPackInstallService(new[] { new FakeProvider("file-2", "CurseForge", "beta") }, null!, manifest);
        var result = await svc.CheckUpdateDetailedAsync(_server, "cf-pack.zip", "1.21.1");

        Assert.Equal(AddonUpdateStatus.UpdateAvailable, result.Status);
        Assert.NotNull(result.UpdateInfo);
        Assert.Equal("file-2", result.UpdateInfo!.LatestVersionId);
        Assert.Contains(result.UpdateInfo.Warnings, w => w.Contains("beta", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckUpdateDetailed_FallsBackToAnyMinecraftVersionWithWarning()
    {
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(_server, "Modrinth", "proj", "v1", "pack.zip");

        var svc = new DataPackInstallService(new[] { new FallbackMcVersionProvider() }, null!, manifest);
        var result = await svc.CheckUpdateDetailedAsync(_server, "pack.zip", "1.21.4");

        Assert.Equal(AddonUpdateStatus.UpdateAvailable, result.Status);
        Assert.Contains(result.UpdateInfo!.Warnings, w => w.Contains("May not officially support", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CheckUpdateDetailed_ReturnsUnknownSourceForManualPack()
    {
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        var svc = new DataPackInstallService(new[] { new FakeProvider("v2") }, null!, manifest);

        var result = await svc.CheckUpdateDetailedAsync(_server, "manual.zip", "1.21.1");

        Assert.Equal(AddonUpdateStatus.UnknownSource, result.Status);
    }

    [Fact]
    public async Task UpdateFromCheckResultAsync_PreservesDisabledStateAndUpdatesManifest()
    {
        string worldDir = Path.Combine(_server, "world");
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks.disabled"));

        string oldZip = Path.Combine(worldDir, "datapacks.disabled", "pack-v1.zip");
        CreateTestDataPackZip(oldZip);

        string sourceNewZip = Path.Combine(_server, "source-v2.zip");
        CreateTestDataPackZip(sourceNewZip);

        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(_server, "Modrinth", "proj-1", "v1", "pack-v1.zip", "My Pack", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");

        var handler = new FakeFileHttpHandler(await File.ReadAllBytesAsync(sourceNewZip));
        var httpFactory = new Mock<IHttpClientFactory>();
        httpFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handler));
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(httpFactory.Object, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);

        var svc = new DataPackInstallService(Array.Empty<IAddonProvider>(), installer, manifest);
        var updateResult = new AddonUpdateCheckResult
        {
            IsUpdateAvailable = true,
            LatestVersionId = "v2",
            LatestVersionName = "2.0.0",
            LatestFileName = "pack-v2.zip",
            LatestDownloadUrl = "https://cdn.modrinth.com/data/proj-1/versions/v2/pack-v2.zip",
            ProjectTitle = "My Pack"
        };

        string installedName = await svc.UpdateFromCheckResultAsync(_server, worldDir, "pack-v1.zip", updateResult, "1.21.1");

        Assert.Equal("pack-v2.zip", installedName);
        Assert.False(File.Exists(oldZip));
        Assert.True(File.Exists(Path.Combine(worldDir, "datapacks.disabled", "pack-v2.zip")));
        Assert.False(File.Exists(Path.Combine(worldDir, "datapacks", "pack-v2.zip")));

        var updatedEntry = Assert.Single((await manifest.LoadManifestAsync(_server)).Entries);
        Assert.Equal("v2", updatedEntry.VersionId);
        Assert.Equal("pack-v2.zip", updatedEntry.FileName);
    }

    private static void CreateTestDataPackZip(string path)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("pack.mcmeta");
        using var writer = new StreamWriter(entry.Open());
        writer.Write("""{"pack":{"pack_format":48,"description":"test"}}""");
    }

    private sealed class FakeFileHttpHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var msg = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            msg.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(msg);
        }
    }
}
