using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Infrastructure.Tests.Marketplace;

public sealed class DataPackMetadataTests : IDisposable
{
    private readonly string _server = Path.Combine(Path.GetTempPath(), "pmc-dpmeta-" + Guid.NewGuid().ToString("N"));
    private string World => Path.Combine(_server, "world");

    public DataPackMetadataTests()
    {
        Directory.CreateDirectory(Path.Combine(World, "datapacks"));
        Directory.CreateDirectory(Path.Combine(World, "datapacks.disabled"));
    }

    public void Dispose() => Directory.Delete(_server, true);

    [Fact]
    public void DataPackMetadataReader_ReadsPackPngAndPackMcmetaFromZip()
    {
        string zipPath = Path.Combine(World, "datapacks", "sample.zip");
        byte[] fakePng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var pngEntry = archive.CreateEntry("pack.png");
            using (var s = pngEntry.Open()) s.Write(fakePng);

            var metaEntry = archive.CreateEntry("pack.mcmeta");
            using var writer = new StreamWriter(metaEntry.Open(), Encoding.UTF8);
            writer.Write("""{"pack":{"pack_format":48,"description":"Cool pack"}}""");
        }

        var meta = DataPackMetadataReader.Read(zipPath, isFolder: false);

        Assert.Equal(fakePng, meta.IconBytes);
        Assert.Equal(48, meta.PackFormat);
        Assert.Equal("1.21–1.21.1", meta.MinecraftVersionRange);
        Assert.Equal("Cool pack", meta.Description);
        Assert.True(meta.SizeBytes > 0);
    }

    [Fact]
    public void DataPackMetadataReader_ReadsFolderPackAndMinFormatArray()
    {
        string dirPath = Path.Combine(World, "datapacks", "folder-pack");
        Directory.CreateDirectory(dirPath);
        File.WriteAllText(
            Path.Combine(dirPath, "pack.mcmeta"),
            """{"pack":{"min_format":[88,0],"description":"Folder pack"}}""");

        var meta = DataPackMetadataReader.Read(dirPath, isFolder: true);

        Assert.Null(meta.IconBytes);
        Assert.Equal(88, meta.PackFormat);
        Assert.Equal("1.21.9–1.21.10", meta.MinecraftVersionRange);
        Assert.Equal("Folder pack", meta.Description);
        Assert.True(meta.SizeBytes > 0);
    }

    [Fact]
    public async Task InstallAsync_PersistsVersionNumberInManifest()
    {
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        var latest = new MarketplaceVersion
        {
            Id = "ver1",
            Name = "Towns and Towers 1.12",
            VersionNumber = "1.12.0",
            ProjectId = "t-and-t",
            ProjectTitle = "Towns and Towers",
            FileName = "t_and_t.zip",
            DownloadUrl = "https://example.test/t_and_t.zip",
            IconUrl = "https://cdn.modrinth.com/icon.png"
        };

        var factory = new MarketplaceTestHttpClientFactory(() =>
            new HttpClient(new MarketplaceDelegateHttpMessageHandler((_, _) =>
                MarketplaceHttpResponses.Bytes(Encoding.UTF8.GetBytes("zip")))));
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(factory, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);

        var service = new DataPackInstallService(
            new[] { new SingleVersionStub(latest) },
            installer,
            manifest);

        await service.InstallAsync(_server, World, "Modrinth", "t-and-t", "1.21.1");

        var tracked = service.GetTrackedMetadata(_server);
        Assert.True(tracked.TryGetValue("t_and_t.zip", out var entry));
        Assert.Equal("1.12.0", entry.VersionName);
        Assert.Equal("Towns and Towers", entry.ProjectTitle);
        Assert.Equal("https://cdn.modrinth.com/icon.png", entry.IconUrl);
    }

    [Fact]
    public async Task SyncAndEnrichManifestAsync_IdentifiesUntrackedZipViaModrinthSha1()
    {
        byte[] zipBytes = Encoding.UTF8.GetBytes("fake-datapack-archive-content");
        string zipPath = Path.Combine(World, "datapacks", "t_and_t-datapack-1.21.1.zip");
        await File.WriteAllBytesAsync(zipPath, zipBytes);
        string sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(zipBytes)).ToLowerInvariant();

        string versionFilesJson = $$"""
        {
          "{{sha1}}": {
            "id": "v999",
            "project_id": "proj-tt",
            "name": "Towns and Towers 1.12",
            "version_number": "1.12.0",
            "game_versions": ["1.21.1"],
            "loaders": ["datapack"],
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/proj-tt/versions/v999/t_and_t-datapack-1.21.1.zip",
                "filename": "t_and_t-datapack-1.21.1.zip",
                "primary": true,
                "hashes": { "sha1": "{{sha1}}" }
              }
            ]
          }
        }
        """;
        const string projectJson = """
        {
          "id": "proj-tt",
          "slug": "towns-and-towers",
          "title": "Towns and Towers",
          "icon_url": "https://cdn.modrinth.com/data/proj-tt/icon.png",
          "project_type": "datapack"
        }
        """;

        var http = new HttpClient(new MarketplaceDelegateHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/version_files")) return MarketplaceHttpResponses.Json(versionFilesJson);
            if (url.Contains("/project/proj-tt")) return MarketplaceHttpResponses.Json(projectJson);
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }));

        var modrinth = new ModrinthService(http);
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        var factory = new MarketplaceTestHttpClientFactory(() => http);
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(factory, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);

        var service = new DataPackInstallService(new[] { modrinth }, installer, manifest);

        bool changed = await service.SyncAndEnrichManifestAsync(_server, World, modrinth);

        Assert.True(changed);
        var tracked = service.GetTrackedMetadata(_server);
        var entry = tracked["t_and_t-datapack-1.21.1.zip"];
        Assert.Equal("Modrinth", entry.Provider);
        Assert.Equal("Towns and Towers", entry.ProjectTitle);
        Assert.Equal("1.12.0", entry.VersionName);
        Assert.Equal("1.21.1", entry.MinecraftVersion);
        Assert.Equal("https://cdn.modrinth.com/data/proj-tt/icon.png", entry.IconUrl);
    }

    [Theory]
    [InlineData("1.16.5", 6)]
    [InlineData("1.18.2", 9)]
    [InlineData("1.19.3", 10)]
    [InlineData("1.19.4", 12)]
    [InlineData("1.20.1", 15)]
    [InlineData("1.20.4", 26)]
    [InlineData("1.20.6", 41)]
    [InlineData("1.21.1", 48)]
    [InlineData("1.21.4", 61)]
    [InlineData("1.21.11", 94)]
    public void GetDataPackFormatForMinecraftVersion_MatchesMinecraftWikiTable(string mcVersion, int expectedFormat)
    {
        Assert.Equal(expectedFormat, DataPackMetadataReader.GetDataPackFormatForMinecraftVersion(mcVersion));
    }

    [Theory]
    [InlineData("""{"pack":{"pack_format":15,"supported_formats":{"min_inclusive":15,"max_inclusive":48},"description":{"text":"Obj","extra":[{"text":" Desc"}]}}}""", 15, 48, "Obj Desc", "1.21.1")]
    [InlineData("""{"pack":{"pack_format":15,"supported_formats":[15,18,26,48],"description":["A","B"]}}""", 15, 48, "AB", "1.21.1")]
    [InlineData("""{"pack":{"min_format":[88,0],"max_format":[94,1],"description":"Modern"}}""", 88, 94, "Modern", "1.21.10")]
    [InlineData("""{"pack":{"pack_format":15,"description":"Base"},"overlays":{"entries":[{"formats":[48,61],"directory":"v21"}]}}""", 15, 61, "Base", "1.21.1")]
    public void DataPackMetadataReader_ParsesAllRealWorldFormatsSupportedRangesAndOverlays(
        string mcmetaJson,
        int expectedMin,
        int expectedMax,
        string expectedDesc,
        string targetMcVersion)
    {
        string zipPath = CreateZipWithEntries(World, "formats.zip", ("pack.mcmeta", mcmetaJson), ("data/ns/function/f.mcfunction", "say hi"));
        var meta = DataPackMetadataReader.Read(zipPath, isFolder: false);

        Assert.True(meta.IsArchiveValid);
        Assert.True(meta.HasRootPackMcmeta);
        Assert.Equal(expectedMin, meta.MinPackFormat);
        Assert.Equal(expectedMax, meta.MaxPackFormat);
        Assert.Equal(expectedDesc, meta.Description);
        Assert.False(DataPackMetadataReader.CheckCompatibility(meta, targetMcVersion).IsIncompatible);
    }

    [Fact]
    public void CheckCompatibility_DetectsNestedFolderResourcePackCorruptAndVersionMismatch()
    {
        string nested = CreateZipWithEntries(World, "nested.zip", ("my-pack/pack.mcmeta", """{"pack":{"pack_format":48}}"""));
        Assert.Equal("Nested Folder", DataPackMetadataReader.CheckCompatibility(DataPackMetadataReader.Read(nested, false), "1.21.1").BadgeLabel);

        string rp = CreateZipWithEntries(World, "rp.zip", ("assets/minecraft/textures/a.png", "png"));
        Assert.Equal("Resource Pack", DataPackMetadataReader.CheckCompatibility(DataPackMetadataReader.Read(rp, false), "1.21.1").BadgeLabel);

        string corrupt = Path.Combine(World, "corrupt.zip");
        File.WriteAllText(corrupt, "not a zip");
        Assert.Equal("Corrupt Archive", DataPackMetadataReader.CheckCompatibility(DataPackMetadataReader.Read(corrupt, false), "1.21.1").BadgeLabel);

        string outdated = CreateZipWithEntries(World, "old.zip", ("pack.mcmeta", """{"pack":{"pack_format":10}}"""));
        var mismatch = DataPackMetadataReader.CheckCompatibility(DataPackMetadataReader.Read(outdated, false), "1.21.1");
        Assert.True(mismatch.IsIncompatible);
        Assert.Equal("Version Incompatible", mismatch.BadgeLabel);

        // Unknown/future MC version fails open without false positives.
        Assert.False(DataPackMetadataReader.CheckCompatibility(DataPackMetadataReader.Read(outdated, false), "1.99.0").IsIncompatible);
    }

    [Fact]
    public void ReadInnerIdentity_ExtractsPackIdNamespacesAndBundledDependencies_AndMatchesAcrossFilenames()
    {
        string packV1 = CreateZipWithEntries(
            World,
            "terralith-1.20.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":48},"id":"terralith_pack","dependencies":[{"id":"lithostitched"},{"id":"opt_lib","optional":true}]}"""),
            ("data/minecraft/tags/worldgen/biome/x.json", "{}"),
            ("data/terralith/worldgen/biome/canyon.json", "{}"));

        string packV2 = CreateZipWithEntries(
            World,
            "totally-renamed-update.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":48},"id":"terralith_pack"}"""),
            ("data/terralith/worldgen/biome/canyon.json", "{}"));

        string dualFabricPack = CreateZipWithEntries(
            World,
            "dual-mod-datapack.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":48}}"""),
            ("fabric.mod.json", """{"schemaVersion":1,"id":"custom_dual_mod","name":"Dual Pack","depends":{"fabric-api":"*","helperlib":">=1.0"}}"""),
            ("data/custom_dual/function/a.mcfunction", "say hi"));

        var id1 = DataPackMetadataReader.ReadInnerIdentity(packV1, isFolder: false);
        var id2 = DataPackMetadataReader.ReadInnerIdentity(packV2, isFolder: false);
        var idDual = DataPackMetadataReader.ReadInnerIdentity(dualFabricPack, isFolder: false);

        Assert.Equal("terralith_pack", id1.PackId);
        Assert.Equal(new[] { "terralith" }, id1.Namespaces);
        Assert.Equal(new[] { "lithostitched" }, id1.RequiredDependencies);
        Assert.Equal(new[] { "opt_lib" }, id1.OptionalDependencies);

        Assert.True(DataPackMetadataReader.AreSamePackIdentity(id1, id2, out _));
        Assert.False(DataPackMetadataReader.AreSamePackIdentity(id1, idDual, out _));

        Assert.Equal("custom_dual_mod", idDual.BundledModId);
        Assert.Contains("helperlib", idDual.RequiredDependencies);
    }

    private static string CreateZipWithEntries(string dir, string name, params (string Path, string Content)[] entries)
    {
        string zipPath = Path.Combine(dir, name);
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (entryPath, content) in entries)
        {
            var e = archive.CreateEntry(entryPath);
            using var writer = new StreamWriter(e.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(content);
        }
        return zipPath;
    }

    private sealed class SingleVersionStub(MarketplaceVersion latest) : IAddonProvider
    {
        public string Name => "Modrinth";
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader) => Task.FromResult<MarketplaceVersion?>(latest);
        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates) => Task.FromResult<MarketplaceVersion?>(latest);
        public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId) => Task.FromResult<MarketplaceVersion?>(null);
        public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId) => Task.FromResult<MarketplaceProjectInfo?>(null);
    }
}
