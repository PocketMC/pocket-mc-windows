using PocketMC.Infrastructure.Marketplace;
using PocketMC.Infrastructure.Tests.TestSupport.Utilities;
using PocketMC.Domain.Models;
using System.Net;
using System.Net.Http;
using PocketMC.Domain.Models;
using PocketMC.Domain.Exceptions;
using PocketMC.Application.Services.Shell;
using PocketMC.Application.Interfaces.Mods;

namespace PocketMC.Infrastructure.Tests.Marketplace;

public sealed class CurseForgeServiceSecurityTests
{
    [Fact]
    public async Task FabricRequest_DoesNotReturnForgeOnlyFile()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 101,
            "modId": 200,
            "displayName": "Forge only",
            "fileName": "forge-only.jar",
            "downloadUrl": "https://cdn.example/forge-only.jar",
            "gameVersions": ["1.20.1", "Forge"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "fabric");

        Assert.Null(version);
    }

    [Fact]
    public async Task ForgeRequest_DoesNotReturnFabricOnlyFile()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 102,
            "modId": 200,
            "displayName": "Fabric only",
            "fileName": "fabric-only.jar",
            "downloadUrl": "https://cdn.example/fabric-only.jar",
            "gameVersions": ["1.20.1", "Fabric"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "forge");

        Assert.Null(version);
    }

    [Fact]
    public async Task EmptyLoader_CanChooseFirstCompatibleFile()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 103,
            "modId": 200,
            "displayName": "Latest",
            "fileName": "latest.jar",
            "downloadUrl": "https://cdn.example/latest.jar",
            "gameVersions": ["1.20.1", "Forge"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "");

        Assert.NotNull(version);
        Assert.Equal("103", version.Id);
        Assert.Equal("latest.jar", version.FileName);
    }

    [Fact]
    public async Task ReleaseFile_IsPreferredOverBetaWhenBothMatch()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 104,
            "modId": 200,
            "displayName": "Beta",
            "fileName": "beta.jar",
            "downloadUrl": "https://cdn.example/beta.jar",
            "gameVersions": ["1.20.1", "Fabric"],
            "releaseType": 2
          },
          {
            "id": 105,
            "modId": 200,
            "displayName": "Release",
            "fileName": "release.jar",
            "downloadUrl": "https://cdn.example/release.jar",
            "gameVersions": ["1.20.1", "Fabric"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "fabric");

        Assert.NotNull(version);
        Assert.Equal("105", version.Id);
        Assert.Equal("release", version.ReleaseType);
    }

    [Fact]
    public async Task ForgeRequest_DoesNotMatchNeoForgeFilename()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 106,
            "modId": 200,
            "displayName": "NeoForge Mod",
            "fileName": "mymod-neoforge-1.20.1.jar",
            "downloadUrl": "https://cdn.example/mymod-neoforge.jar",
            "gameVersions": ["1.20.1"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "forge");

        Assert.Null(version);
    }

    [Fact]
    public async Task NeoForgeRequest_DoesNotMatchForgeFilename()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 107,
            "modId": 200,
            "displayName": "Forge Mod",
            "fileName": "mymod-forge-1.20.1.jar",
            "downloadUrl": "https://cdn.example/mymod-forge.jar",
            "gameVersions": ["1.20.1"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "neoforge");

        Assert.Null(version);
    }

    [Fact]
    public async Task FabricRequest_DoesNotMatchForgeOrNeoForgeFilename()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 108,
            "modId": 200,
            "displayName": "Forge Mod",
            "fileName": "mymod-forge-1.20.1.jar",
            "downloadUrl": "https://cdn.example/mymod-forge.jar",
            "gameVersions": ["1.20.1"],
            "releaseType": 1
          },
          {
            "id": 109,
            "modId": 200,
            "displayName": "NeoForge Mod",
            "fileName": "mymod-neoforge-1.20.1.jar",
            "downloadUrl": "https://cdn.example/mymod-neoforge.jar",
            "gameVersions": ["1.20.1"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "fabric");

        Assert.Null(version);
    }

    [Fact]
    public async Task RequestedLoader_WithNoMatch_ReturnsNull()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 110,
            "modId": 200,
            "displayName": "Plain Mod",
            "fileName": "mymod-1.20.1.jar",
            "downloadUrl": "https://cdn.example/mymod.jar",
            "gameVersions": ["1.20.1"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? version = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.20.1", "quilt");

        Assert.Null(version);
    }

    private static CurseForgeService CreateService(string filesJson)
    {
        var appState = new ApplicationState();
        appState.ApplySettings(new AppSettings { CurseForgeApiKey = "test-key" });

        var client = new HttpClient(new MarketplaceDelegateHttpMessageHandler((request, _) =>
        {
            string path = request.RequestUri?.AbsolutePath ?? "";
            if (path.EndsWith("/mods/200", StringComparison.OrdinalIgnoreCase))
            {
                return MarketplaceHttpResponses.Json("""
                { "data": { "id": 200, "name": "Test Project", "slug": "test-project" } }
                """);
            }

            if (path.EndsWith("/mods/200/files", StringComparison.OrdinalIgnoreCase))
            {
                return MarketplaceHttpResponses.Json($$""" { "data": {{filesJson}} } """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }))
        {
            BaseAddress = new Uri("https://api.curseforge.com")
        };

        return new CurseForgeService(appState, client, new Moq.Mock<ICurseForgeApiKeyDialogService>().Object);
    }

    [Fact]
    public async Task SearchAsync_MissingApiKey_ThrowsCurseForgeApiKeyExceptionWithIsMissingKeyTrue()
    {
        var appState = new ApplicationState();
        appState.ApplySettings(new AppSettings { CurseForgeApiKey = null });

        var client = new HttpClient(new MarketplaceDelegateHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)))
        {
            BaseAddress = new Uri("https://api.curseforge.com")
        };
        var service = new CurseForgeService(appState, client, new Moq.Mock<ICurseForgeApiKeyDialogService>().Object);

        var ex = await Assert.ThrowsAsync<CurseForgeApiKeyException>(() =>
            service.SearchAsync("project_type:mod", "1.20.1", "fabric"));

        Assert.True(ex.IsMissingKey);
        Assert.Equal("CURSEFORGE_API_KEY_MISSING", ex.ErrorCode);
    }

    [Fact]
    public async Task SearchAsync_Forbidden403_ThrowsCurseForgeApiKeyExceptionWithIsMissingKeyFalse()
    {
        var appState = new ApplicationState();
        appState.ApplySettings(new AppSettings { CurseForgeApiKey = "invalid-key" });

        var client = new HttpClient(new MarketplaceDelegateHttpMessageHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Forbidden);
            resp.Content = new StringContent("Forbidden: API Key missing or invalid");
            return resp;
        }))
        {
            BaseAddress = new Uri("https://api.curseforge.com")
        };
        var service = new CurseForgeService(appState, client, new Moq.Mock<ICurseForgeApiKeyDialogService>().Object);

        var ex = await Assert.ThrowsAsync<CurseForgeApiKeyException>(() =>
            service.SearchAsync("project_type:modpack", "1.20.1", "fabric"));

        Assert.False(ex.IsMissingKey);
        Assert.Equal("CURSEFORGE_API_KEY_INVALID", ex.ErrorCode);
    }

    [Fact]
    public async Task SearchAsync_EmptyResults_ReturnsEmptyListWithoutDummyCards()
    {
        var appState = new ApplicationState();
        appState.ApplySettings(new AppSettings { CurseForgeApiKey = "valid-key" });

        var client = new HttpClient(new MarketplaceDelegateHttpMessageHandler((_, _) =>
            MarketplaceHttpResponses.Json("""{ "data": [] }""")))
        {
            BaseAddress = new Uri("https://api.curseforge.com")
        };
        var service = new CurseForgeService(appState, client, new Moq.Mock<ICurseForgeApiKeyDialogService>().Object);

        var hits = await service.SearchAsync("project_type:mod", "1.20.1", "fabric");

        Assert.Empty(hits);
    }

    [Fact]
    public async Task DataPackRequest_DualFormatProject_SelectsZipNotJar()
    {
        CurseForgeService service = CreateService("""
        [
          {
            "id": 301,
            "modId": 200,
            "displayName": "Mod Jar",
            "fileName": "coolmod-fabric-1.21.1.jar",
            "downloadUrl": "https://cdn.example/coolmod-fabric-1.21.1.jar",
            "gameVersions": ["1.21.1", "Fabric"],
            "releaseType": 1
          },
          {
            "id": 302,
            "modId": 200,
            "displayName": "Data Pack Zip",
            "fileName": "coolmod-datapack-1.21.1.zip",
            "downloadUrl": "https://cdn.example/coolmod-datapack-1.21.1.zip",
            "gameVersions": ["1.21.1"],
            "releaseType": 1
          }
        ]
        """);

        MarketplaceVersion? dpVersion = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.21.1", new[] { "datapack" });
        MarketplaceVersion? modVersion = await ((IAddonProvider)service)
            .GetLatestVersionAsync("200", "1.21.1", new[] { "fabric" });

        Assert.NotNull(dpVersion);
        Assert.Equal("coolmod-datapack-1.21.1.zip", dpVersion.FileName);
        Assert.NotNull(modVersion);
        Assert.Equal("coolmod-fabric-1.21.1.jar", modVersion.FileName);
    }

    [Fact]
    public async Task SearchAsync_PopulatesProjectIdAndSlug_AndFallsBackToMinorVersionForDataPacks()
    {
        var appState = new ApplicationState();
        appState.ApplySettings(new AppSettings { CurseForgeApiKey = "valid-key" });
        var requestedUris = new List<string>();

        var client = new HttpClient(new MarketplaceDelegateHttpMessageHandler((request, _) =>
        {
            string uri = request.RequestUri?.ToString() ?? "";
            requestedUris.Add(uri);
            if (uri.Contains("gameVersion=1.21.1", StringComparison.Ordinal))
            {
                return MarketplaceHttpResponses.Json("""{ "data": [] }""");
            }
            return MarketplaceHttpResponses.Json("""
            {
              "data": [
                {
                  "id": 999888,
                  "name": "Terralith CF",
                  "slug": "terralith",
                  "summary": "Biome overhaul",
                  "downloadCount": 12345
                }
              ]
            }
            """);
        }))
        {
            BaseAddress = new Uri("https://api.curseforge.com")
        };

        var service = new CurseForgeService(appState, client, new Moq.Mock<ICurseForgeApiKeyDialogService>().Object);
        var hits = await service.SearchAsync("6945", "1.21.1", "");

        var hit = Assert.Single(hits);
        Assert.Equal("999888", hit.ProjectId);
        Assert.Equal("terralith", hit.Slug);
        Assert.Equal(2, requestedUris.Count);
        Assert.Contains("gameVersion=1.21.1", requestedUris[0]);
        Assert.Contains("gameVersion=1.21", requestedUris[1]);
    }
}




