using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Moq;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Mods;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Infrastructure.Tests.Marketplace;

public sealed class ServerResourcePackServiceTests : IDisposable
{
    private readonly string _serverDir = Path.Combine(Path.GetTempPath(), "pmc-rp-" + Guid.NewGuid().ToString("N"));

    public ServerResourcePackServiceTests() => Directory.CreateDirectory(_serverDir);

    public void Dispose()
    {
        try { Directory.Delete(_serverDir, true); } catch { }
    }

    [Fact]
    public async Task ApplyDisableEnableRemove_LifecyclePersistsAndSyncsProperties()
    {
        var svc = new ServerResourcePackService(Array.Empty<IAddonProvider>());
        var synced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Action<string, string> sync = (k, v) => synced[k] = v;

        var selection = new ResourcePackSelection(
            DownloadUrl: "https://cdn.modrinth.com/data/proj-rp/versions/v1/pack-1.0.zip",
            Sha1Hash: "abc123",
            FileName: "pack-1.0.zip",
            DisplayName: "Fresh Textures",
            Provider: "Modrinth",
            ProjectId: "proj-rp",
            VersionId: "v1",
            VersionName: "1.0.0",
            MinecraftVersion: "1.21.1",
            IconUrl: "https://cdn.modrinth.com/data/proj-rp/icon.png");

        var applied = await svc.ApplySelectionAsync(_serverDir, selection, enabled: true, sync);
        Assert.True(applied.IsEnabled);
        Assert.True(applied.IsTracked);
        Assert.Equal("Fresh Textures", applied.DisplayName);

        var propsAfterApply = ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"));
        Assert.Equal(selection.DownloadUrl, propsAfterApply["resource-pack"]);
        Assert.Equal("abc123", propsAfterApply["resource-pack-sha1"]);
        Assert.Equal(selection.DownloadUrl, synced["resource-pack"]);

        // Disable: clears server.properties but preserves stored state & provenance
        var disabled = await svc.SetEnabledAsync(_serverDir, false, sync);
        Assert.False(disabled.IsEnabled);
        var propsAfterDisable = ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"));
        Assert.Equal("", propsAfterDisable["resource-pack"]);
        Assert.Equal("", propsAfterDisable["resource-pack-sha1"]);

        var reloadedDisabled = svc.LoadState(_serverDir);
        Assert.NotNull(reloadedDisabled);
        Assert.False(reloadedDisabled!.IsEnabled);
        Assert.Equal("Fresh Textures", reloadedDisabled.DisplayName);

        // Re-enable: restores server.properties without losing metadata
        var enabled = await svc.SetEnabledAsync(_serverDir, true, sync);
        Assert.True(enabled.IsEnabled);
        var propsAfterEnable = ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"));
        Assert.Equal(selection.DownloadUrl, propsAfterEnable["resource-pack"]);
        Assert.Equal("abc123", propsAfterEnable["resource-pack-sha1"]);

        // Delete: removes manifest + clears properties
        await svc.RemoveAsync(_serverDir, sync);
        Assert.Null(svc.LoadState(_serverDir));
        Assert.False(File.Exists(Path.Combine(_serverDir, ServerResourcePackService.ManifestFileName)));
        var propsAfterDelete = ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"));
        Assert.Equal("", propsAfterDelete["resource-pack"]);
    }

    [Fact]
    public async Task EnrichIfNeededAsync_DetectsLegacyModrinthCdnUrlAndPopulatesMetadata()
    {
        File.WriteAllText(
            Path.Combine(_serverDir, "server.properties"),
            "resource-pack=https://cdn.modrinth.com/data/proj99/versions/ver1/legacy-rp.zip\nresource-pack-sha1=deadbeef\n");

        var mrMock = new Mock<IAddonProvider>();
        mrMock.SetupGet(p => p.Name).Returns("Modrinth");
        mrMock.Setup(p => p.GetProjectInfoAsync("proj99")).ReturnsAsync(new MarketplaceProjectInfo
        {
            Id = "proj99",
            Title = "Legacy Rich Pack",
            IconUrl = "https://cdn.modrinth.com/data/proj99/icon.png"
        });
        mrMock.Setup(p => p.GetVersionByIdAsync("ver1")).ReturnsAsync(new MarketplaceVersion
        {
            Id = "ver1",
            VersionNumber = "1.2.3",
            MatchedMinecraftVersion = "1.21.1"
        });

        var svc = new ServerResourcePackService(new[] { mrMock.Object });
        var (enriched, state) = await svc.EnrichIfNeededAsync(_serverDir);

        Assert.True(enriched);
        Assert.NotNull(state);
        Assert.Equal("Modrinth", state!.Provider);
        Assert.Equal("proj99", state.ProjectId);
        Assert.Equal("ver1", state.VersionId);
        Assert.Equal("Legacy Rich Pack", state.DisplayName);
        Assert.Equal("1.2.3", state.VersionName);
        Assert.Equal("https://cdn.modrinth.com/data/proj99/icon.png", state.IconUrl);
    }

    [Theory]
    [InlineData("Modrinth")]
    [InlineData("CurseForge")]
    public async Task CheckUpdateDetailedAndApply_WorksForBothProviders(string providerName)
    {
        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns(providerName);
        providerMock.Setup(p => p.GetLatestVersionAsync("proj-rp", "1.21.1", It.IsAny<IReadOnlyList<string>>()))
            .ReturnsAsync(new MarketplaceVersion
            {
                Id = "ver-2",
                Name = "2.0.0",
                VersionNumber = "2.0.0",
                ProjectId = "proj-rp",
                ProjectTitle = "Cool Resource Pack",
                FileName = "cool-2.0.zip",
                DownloadUrl = "https://example.invalid/cool-2.0.zip",
                Sha1Hash = "newsha1",
                ReleaseType = "beta"
            });

        var svc = new ServerResourcePackService(new[] { providerMock.Object });
        await svc.ApplySelectionAsync(_serverDir, new ResourcePackSelection(
            DownloadUrl: "https://example.invalid/cool-1.0.zip",
            Sha1Hash: "oldsha1",
            FileName: "cool-1.0.zip",
            DisplayName: "Cool Resource Pack",
            Provider: providerName,
            ProjectId: "proj-rp",
            VersionId: "ver-1",
            VersionName: "1.0.0",
            MinecraftVersion: "1.21.1"));

        var check = await svc.CheckUpdateDetailedAsync(_serverDir, "1.21.1");
        Assert.Equal(AddonUpdateStatus.UpdateAvailable, check.Status);
        Assert.Equal("2.0.0", check.UpdateInfo!.LatestVersionName);
        Assert.Contains(check.UpdateInfo.Warnings, w => w.Contains("beta", StringComparison.OrdinalIgnoreCase));

        var updated = await svc.ApplyUpdateAsync(_serverDir, new AddonUpdateCheckResult
        {
            IsUpdateAvailable = true,
            LatestVersionId = check.UpdateInfo.LatestVersionId,
            LatestVersionName = check.UpdateInfo.LatestVersionName,
            LatestFileName = check.UpdateInfo.LatestFileName,
            LatestDownloadUrl = check.UpdateInfo.LatestDownloadUrl,
            ProjectTitle = check.UpdateInfo.ProjectTitle,
            Hash = check.UpdateInfo.Hash,
            HashType = check.UpdateInfo.HashType
        }, "1.21.1");

        Assert.Equal("ver-2", updated.VersionId);
        Assert.Equal("2.0.0", updated.VersionName);
        Assert.Equal("https://example.invalid/cool-2.0.zip", updated.DownloadUrl);
        var props = ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"));
        Assert.Equal("https://example.invalid/cool-2.0.zip", props["resource-pack"]);
        Assert.Equal("newsha1", props["resource-pack-sha1"]);
    }

    [Fact]
    public async Task CheckUpdateDetailed_CustomUrl_ReturnsUnknownSource()
    {
        var svc = new ServerResourcePackService(Array.Empty<IAddonProvider>());
        await svc.ApplySelectionAsync(_serverDir, new ResourcePackSelection(
            DownloadUrl: "https://custom.example.com/my-pack.zip",
            Sha1Hash: "1234",
            FileName: "my-pack.zip",
            DisplayName: "Custom Pack"));

        var result = await svc.CheckUpdateDetailedAsync(_serverDir, "1.21.1");
        Assert.Equal(AddonUpdateStatus.UnknownSource, result.Status);
    }

    [Fact]
    public async Task InspectLocalArchiveAsync_MatchesModrinthBySha1AndHandlesUnmatchedAndCorrupt()
    {
        string validZip = Path.Combine(_serverDir, "local-rp.zip");
        using (var archive = ZipFile.Open(validZip, ZipArchiveMode.Create))
        {
            var meta = archive.CreateEntry("pack.mcmeta");
            using (var writer = new StreamWriter(meta.Open()))
            {
                writer.Write("""{"pack":{"pack_format":34,"description":"Local RP"}}""");
            }
            var asset = archive.CreateEntry("assets/minecraft/textures/block/stone.png");
            using var s = asset.Open();
            s.Write(new byte[] { 1, 2, 3, 4 });
        }

        string sha1;
        using (var sha = SHA1.Create())
        {
            sha1 = Convert.ToHexString(sha.ComputeHash(await File.ReadAllBytesAsync(validZip))).ToLowerInvariant();
        }

        var mrHttp = new HttpClient(new StubModrinthHashHandler(sha1));
        var modrinth = new ModrinthService(mrHttp);
        var svc = new ServerResourcePackService(new IAddonProvider[] { modrinth });

        var matched = await svc.InspectLocalArchiveAsync(validZip, modrinth, "1.21.1");
        Assert.True(matched.LocalMetadata.IsArchiveValid);
        Assert.True(matched.LocalMetadata.HasRootPackMcmeta);
        Assert.True(matched.LocalMetadata.HasAssetsDirectory);
        Assert.Equal(sha1, matched.Sha1Hash);
        Assert.NotNull(matched.MatchedSelection);
        Assert.Equal("Modrinth", matched.MatchedSelection!.Provider);
        Assert.Equal("rp-proj-1", matched.MatchedSelection.ProjectId);
        Assert.Equal("rp-ver-1", matched.MatchedSelection.VersionId);
        Assert.Equal("1.5.0", matched.MatchedSelection.VersionName);
        Assert.Equal("Local RP Title", matched.MatchedSelection.DisplayName);
        Assert.Equal($"https://cdn.modrinth.com/data/rp-proj-1/versions/rp-ver-1/local-rp.zip", matched.MatchedSelection.DownloadUrl);

        // Unmatched on Modrinth returns valid local metadata with null MatchedSelection
        var emptyModrinth = new ModrinthService(new HttpClient(new StubModrinthHashHandler(null)));
        var unmatched = await svc.InspectLocalArchiveAsync(validZip, emptyModrinth, "1.21.1");
        Assert.True(unmatched.LocalMetadata.IsArchiveValid);
        Assert.Null(unmatched.MatchedSelection);

        // Corrupt zip returns invalid archive
        string corruptZip = Path.Combine(_serverDir, "corrupt.zip");
        await File.WriteAllTextAsync(corruptZip, "not-a-zip");
        var corrupt = await svc.InspectLocalArchiveAsync(corruptZip, modrinth, "1.21.1");
        Assert.False(corrupt.LocalMetadata.IsArchiveValid);
        Assert.Null(corrupt.MatchedSelection);
    }

    private sealed class StubModrinthHashHandler(string? matchingSha1) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.AbsoluteUri ?? "";
            if (url.Contains("version_files", StringComparison.OrdinalIgnoreCase))
            {
                string json = string.IsNullOrEmpty(matchingSha1)
                    ? "{}"
                    : $$"""
                      {
                        "{{matchingSha1}}": {
                          "id": "rp-ver-1",
                          "project_id": "rp-proj-1",
                          "name": "v1.5.0",
                          "version_number": "1.5.0",
                          "game_versions": ["1.21.1"],
                          "files": [
                            {
                              "url": "https://cdn.modrinth.com/data/rp-proj-1/versions/rp-ver-1/local-rp.zip",
                              "filename": "local-rp.zip",
                              "primary": true,
                              "hashes": { "sha1": "{{matchingSha1}}" }
                            }
                          ]
                        }
                      }
                      """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }

            if (url.Contains("/project/rp-proj-1", StringComparison.OrdinalIgnoreCase))
            {
                const string projectJson = """{"id":"rp-proj-1","title":"Local RP Title","slug":"local-rp","icon_url":"https://cdn.modrinth.com/data/rp-proj-1/icon.png"}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(projectJson, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
