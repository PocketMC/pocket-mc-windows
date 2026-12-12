using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Application.Services.Instances;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.Marketplace;

namespace PocketMC.Infrastructure.Tests.Marketplace;

public sealed class DataPackDependencyResolutionTests : IDisposable
{
    private readonly string _server = Path.Combine(Path.GetTempPath(), "pmc-dpdep-" + Guid.NewGuid().ToString("N"));
    private string World => Path.Combine(_server, "world");
    private readonly AddonManifestService _dpManifest = new(null, "datapack_manifest.json");
    private readonly AddonManifestService _addonManifest = new(null, "addon_manifest.json");

    public DataPackDependencyResolutionTests()
    {
        Directory.CreateDirectory(Path.Combine(World, "datapacks"));
        Directory.CreateDirectory(Path.Combine(World, "datapacks.disabled"));
    }

    public void Dispose() => Directory.Delete(_server, true);

    private sealed class FakeAddonProvider : IAddonProvider
    {
        public string Name => "Modrinth";
        public Dictionary<string, MarketplaceProjectInfo> Projects { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MarketplaceVersion> LatestByLoader { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MarketplaceVersion> VersionsById { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string ProjectId, IReadOnlyList<string> Loaders)> LoaderQueries { get; } = new();

        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader)
            => GetLatestVersionAsync(projectId, mcVersion, new[] { loader });

        public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
        {
            LoaderQueries.Add((projectId, loaderCandidates));
            string loaderKey = loaderCandidates.Count > 0 ? string.Join(",", loaderCandidates) : "";
            if (LatestByLoader.TryGetValue($"{projectId}|{loaderKey}", out var v))
            {
                return Task.FromResult<MarketplaceVersion?>(v);
            }
            if (LatestByLoader.TryGetValue(projectId, out v))
            {
                return Task.FromResult<MarketplaceVersion?>(v);
            }
            return Task.FromResult<MarketplaceVersion?>(null);
        }

        public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId)
            => Task.FromResult(VersionsById.GetValueOrDefault(versionId));

        public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId)
            => Task.FromResult(Projects.GetValueOrDefault(projectId));
    }

    private DataPackInstallService CreateService(
        IAddonProvider provider,
        Func<HttpRequestMessage, HttpResponseMessage>? responder = null)
    {
        responder ??= _ => MarketplaceHttpResponses.Bytes(Encoding.UTF8.GetBytes("zip-bytes"));
        var factory = new MarketplaceTestHttpClientFactory(() =>
            new HttpClient(new MarketplaceDelegateHttpMessageHandler((req, _) => responder(req))));
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(factory, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);
        return new DataPackInstallService(new[] { provider }, installer, _dpManifest, _addonManifest);
    }

    private static MarketplaceVersion DpVersion(string id, string projectId, string title, string fileName, params MarketplaceDependency[] deps) => new()
    {
        Id = id,
        Name = id,
        ProjectId = projectId,
        ProjectTitle = title,
        FileName = fileName,
        DownloadUrl = "https://example.test/" + fileName,
        MatchedMinecraftVersion = "1.21",
        ProjectType = "datapack",
        Dependencies = deps.ToList()
    };

    [Fact]
    public async Task ResolveDependencies_ResolvesTransitiveAndHandlesCyclesAndPromotion()
    {
        var provider = new FakeAddonProvider();
        provider.Projects["lib-a"] = new MarketplaceProjectInfo { Id = "lib-a", Title = "Library A", ProjectType = "datapack" };
        provider.Projects["opt-b"] = new MarketplaceProjectInfo { Id = "opt-b", Title = "Optional B", ProjectType = "datapack" };

        provider.LatestByLoader["root-pack|datapack"] = DpVersion("v1", "root-pack", "Root Pack", "root.zip",
            new MarketplaceDependency { ProjectId = "opt-b", Type = DependencyType.Optional },
            new MarketplaceDependency { ProjectId = "lib-a", Type = DependencyType.Required });

        provider.LatestByLoader["lib-a|datapack"] = DpVersion("v2", "lib-a", "Library A", "lib-a.zip",
            new MarketplaceDependency { ProjectId = "root-pack", Type = DependencyType.Required },
            new MarketplaceDependency { ProjectId = "opt-b", Type = DependencyType.Required });

        provider.LatestByLoader["opt-b|datapack"] = DpVersion("v3", "opt-b", "Optional B", "opt-b.zip");

        var resolved = await CreateService(provider).ResolveDependenciesAsync(_server, World, "Modrinth", "root-pack", "1.21");

        Assert.Equal(3, resolved.Count);
        Assert.All(resolved, r => Assert.Equal("Data Pack", r.SelectedLoader));
        Assert.All(resolved, r => Assert.True(r.IsSelected));

        // opt-b started Optional on root-pack, then got promoted to Required via lib-a.
        var optB = Assert.Single(resolved, r => r.ProjectId == "opt-b");
        Assert.Equal(DependencyType.Required, optB.Type);
        Assert.False(optB.IsCheckboxEnabled);
    }

    [Fact]
    public async Task ResolveDependencies_CompanionResourcePack_UsesEmptyLoadersAndPreservesSha1()
    {
        var provider = new FakeAddonProvider();
        provider.Projects["rp-1"] = new MarketplaceProjectInfo { Id = "rp-1", Title = "Companion RP", ProjectType = "resourcepack" };

        provider.LatestByLoader["dp-1|datapack"] = DpVersion("v1", "dp-1", "Cool Pack", "cool.zip",
            new MarketplaceDependency { ProjectId = "rp-1", Type = DependencyType.Required });

        provider.LatestByLoader["rp-1|"] = new MarketplaceVersion
        {
            Id = "rp-v1",
            Name = "RP 1.0",
            ProjectId = "rp-1",
            ProjectTitle = "Companion RP",
            FileName = "companion-rp.zip",
            DownloadUrl = "https://cdn.modrinth.com/data/rp-1/versions/rp-v1/companion-rp.zip",
            Hash = new string('a', 128),
            HashType = "sha512",
            Sha1Hash = "0123456789abcdef0123456789abcdef01234567",
            ProjectType = "resourcepack"
        };

        var resolved = await CreateService(provider).ResolveDependenciesAsync(
            _server, World, "Modrinth", "dp-1", "1.21",
            currentResourcePackUrl: "https://cdn.modrinth.com/data/old-rp/versions/1/old.zip");

        Assert.Equal(2, resolved.Count);
        var rp = Assert.Single(resolved, r => r.ProjectId == "rp-1");
        Assert.Equal("resourcepack", rp.ProjectType);
        Assert.Equal("Resource Pack", rp.SelectedLoader);
        Assert.Equal("0123456789abcdef0123456789abcdef01234567", rp.Sha1Hash);
        Assert.True(rp.IsSelected);
        Assert.True(rp.IsCheckboxEnabled);
        Assert.Contains("replace", rp.Warning, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(provider.LoaderQueries, q => q.ProjectId == "rp-1" && q.Loaders.Count == 0);
    }

    [Fact]
    public async Task ResolveDependencies_DualFormatModWithDatapackZip_ResolvesAsDataPack_WhilePureJarErrorsWhenRequired()
    {
        var provider = new FakeAddonProvider();
        provider.Projects["dual-mod"] = new MarketplaceProjectInfo { Id = "dual-mod", Title = "Dual Format", ProjectType = "mod" };
        provider.Projects["pure-mod"] = new MarketplaceProjectInfo { Id = "pure-mod", Title = "Fabric API", ProjectType = "mod" };

        provider.LatestByLoader["dp-1|datapack"] = DpVersion("v1", "dp-1", "Pack", "pack.zip",
            new MarketplaceDependency { ProjectId = "dual-mod", Type = DependencyType.Required },
            new MarketplaceDependency { ProjectId = "pure-mod", Type = DependencyType.Required });

        provider.LatestByLoader["dual-mod|datapack"] = DpVersion("dm-dp", "dual-mod", "Dual Format", "dual-datapack.zip");
        // pure-mod only returns a .jar (or null when filtered for datapack)
        provider.LatestByLoader["pure-mod|datapack"] = new MarketplaceVersion
        {
            Id = "pm-1",
            ProjectId = "pure-mod",
            ProjectTitle = "Fabric API",
            FileName = "fabric-api.jar",
            ProjectType = "mod"
        };

        var resolved = await CreateService(provider).ResolveDependenciesAsync(_server, World, "Modrinth", "dp-1", "1.21");

        var dual = Assert.Single(resolved, r => r.ProjectId == "dual-mod");
        Assert.Equal("datapack", dual.ProjectType);
        Assert.True(dual.IsSelected);
        Assert.Null(dual.Error);

        var pure = Assert.Single(resolved, r => r.ProjectId == "pure-mod");
        Assert.False(pure.IsSelected);
        Assert.False(pure.IsCheckboxEnabled);
        Assert.Null(pure.Error);
        Assert.NotNull(pure.Warning);
        Assert.Contains("datapacks/", pure.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResolveDependencies_InstalledModDependency_IsRecognizedFromAddonManifest()
    {
        Directory.CreateDirectory(Path.Combine(_server, "mods"));
        await File.WriteAllTextAsync(Path.Combine(_server, "mods", "polymer.jar"), "jar");
        await _addonManifest.RegisterInstallAsync(_server, "Modrinth", "polymer", "v1", "polymer.jar");

        var provider = new FakeAddonProvider();
        provider.Projects["polymer"] = new MarketplaceProjectInfo { Id = "polymer", Title = "Polymer", ProjectType = "mod" };
        provider.LatestByLoader["dp-1|datapack"] = DpVersion("v1", "dp-1", "Pack", "pack.zip",
            new MarketplaceDependency { ProjectId = "polymer", Type = DependencyType.Required });

        var resolved = await CreateService(provider).ResolveDependenciesAsync(_server, World, "Modrinth", "dp-1", "1.21");

        var modDep = Assert.Single(resolved, r => r.ProjectId == "polymer");
        Assert.True(modDep.IsAlreadyInstalled);
        Assert.Null(modDep.Error);
        Assert.False(modDep.IsSelected);
    }

    [Fact]
    public async Task ResolveDependencies_IncompatibleOnlyBlocksWhenInstalledAndEnabled()
    {
        await File.WriteAllTextAsync(Path.Combine(World, "datapacks", "conflict.zip"), "zip");
        await _dpManifest.RegisterInstallAsync(_server, "Modrinth", "conflict-pack", "v1", "conflict.zip");

        var provider = new FakeAddonProvider();
        provider.Projects["conflict-pack"] = new MarketplaceProjectInfo { Id = "conflict-pack", Title = "Conflict Pack", ProjectType = "datapack" };
        provider.LatestByLoader["dp-1|datapack"] = DpVersion("v1", "dp-1", "Pack", "pack.zip",
            new MarketplaceDependency { ProjectId = "conflict-pack", Type = DependencyType.Incompatible },
            new MarketplaceDependency { ProjectId = "not-installed-conflict", Type = DependencyType.Incompatible });

        var resolved = await CreateService(provider).ResolveDependenciesAsync(_server, World, "Modrinth", "dp-1", "1.21");

        var conflict = Assert.Single(resolved, r => r.ProjectId == "conflict-pack");
        Assert.Equal(DependencyType.Incompatible, conflict.Type);
        Assert.NotNull(conflict.Error);
        Assert.DoesNotContain(resolved, r => r.ProjectId == "not-installed-conflict");
    }

    [Fact]
    public async Task InstallResolvedVersion_OverwriteDisabledSameName_PreservesDisabledState()
    {
        await File.WriteAllTextAsync(Path.Combine(World, "datapacks.disabled", "pack.zip"), "old");
        await _dpManifest.RegisterInstallAsync(_server, "Modrinth", "proj", "v1", "pack.zip");

        var provider = new FakeAddonProvider();
        var latest = DpVersion("v2", "proj", "Pack", "pack.zip");
        string installed = await CreateService(provider, _ => MarketplaceHttpResponses.Bytes(Encoding.UTF8.GetBytes("new-zip")))
            .InstallResolvedVersionAsync(_server, World, "Modrinth", latest, "1.21", allowOverwrite: true);

        Assert.Equal("pack.zip", installed);
        var entry = Assert.Single(DataPackLibrary.List(World));
        Assert.False(entry.IsEnabled);
        Assert.Equal("new-zip", await File.ReadAllTextAsync(Path.Combine(World, "datapacks.disabled", "pack.zip")));
    }

    [Fact]
    public async Task ModrinthService_PopulatesProjectTypeAndSha1AlongsideSha512()
    {
        const string projectJson = """
        {
          "id": "rp123",
          "slug": "rp-slug",
          "title": "Companion RP",
          "project_type": "resourcepack",
          "client_side": "required",
          "server_side": "optional"
        }
        """;
        const string versionJson = """
        [
          {
            "id": "ver1",
            "project_id": "rp123",
            "name": "1.0.0",
            "version_type": "release",
            "loaders": ["minecraft"],
            "game_versions": ["1.21"],
            "dependencies": [],
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/rp123/versions/ver1/rp.zip",
                "filename": "rp.zip",
                "primary": true,
                "hashes": {
                  "sha512": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                  "sha1": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                }
              }
            ]
          }
        ]
        """;

        var http = new HttpClient(new MarketplaceDelegateHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/project/rp-slug/version") || url.Contains("/project/rp123/version")) return MarketplaceHttpResponses.Json(versionJson);
            if (url.Contains("/project/rp123")) return MarketplaceHttpResponses.Json(projectJson);
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }));

        IAddonProvider modrinth = new ModrinthService(http);
        var ver = await modrinth.GetLatestVersionAsync("rp123", "1.21", Array.Empty<string>());

        Assert.NotNull(ver);
        Assert.Equal("resourcepack", ver.ProjectType);
        Assert.Equal("sha512", ver.HashType);
        Assert.Equal("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", ver.Sha1Hash);
    }

    [Theory]
    [InlineData(6945, "datapack")]
    [InlineData(12, "resourcepack")]
    [InlineData(6, "mod")]
    [InlineData(5, "plugin")]
    public async Task CurseForgeService_MapsClassIdToProjectType(int classId, string expectedProjectType)
    {
        var appState = new PocketMC.Application.Services.Shell.ApplicationState();
        appState.ApplySettings(new AppSettings { CurseForgeApiKey = "valid-key" });

        string projectJson = $$"""
        {
          "data": {
            "id": 999,
            "name": "Sample Pack",
            "slug": "sample-pack",
            "classId": {{classId}}
          }
        }
        """;

        var http = new HttpClient(new MarketplaceDelegateHttpMessageHandler((_, _) =>
            MarketplaceHttpResponses.Json(projectJson)));

        var service = new CurseForgeService(
            appState,
            http,
            new Moq.Mock<PocketMC.Application.Interfaces.Mods.ICurseForgeApiKeyDialogService>().Object);

        var info = await service.GetProjectInfoAsync("999");

        Assert.NotNull(info);
        Assert.Equal(expectedProjectType, info.ProjectType);
    }

    [Fact]
    public async Task ResolveDependencies_FabricServer_ResolvesModAndTransitiveModDependencies()
    {
        var provider = new FakeAddonProvider();
        provider.Projects["dp-modded"] = new MarketplaceProjectInfo { Id = "dp-modded", Title = "Modded Pack", ProjectType = "datapack" };
        provider.Projects["tensura-mod"] = new MarketplaceProjectInfo { Id = "tensura-mod", Title = "Tensura Mod", ProjectType = "mod" };
        provider.Projects["core-lib"] = new MarketplaceProjectInfo { Id = "core-lib", Title = "Core Lib", ProjectType = "mod" };

        provider.LatestByLoader["dp-modded|datapack"] = DpVersion("v1", "dp-modded", "Modded Pack", "modded-pack.zip",
            new MarketplaceDependency { ProjectId = "tensura-mod", Type = DependencyType.Required });

        provider.LatestByLoader["tensura-mod|fabric"] = new MarketplaceVersion
        {
            Id = "tm-1",
            Name = "1.2.0",
            ProjectId = "tensura-mod",
            ProjectTitle = "Tensura Mod",
            FileName = "tensura-fabric-1.2.0.jar",
            DownloadUrl = "https://example.test/tensura-fabric-1.2.0.jar",
            SelectedLoader = "fabric",
            MatchedMinecraftVersion = "1.21",
            ProjectType = "mod",
            Dependencies = new List<MarketplaceDependency>
            {
                new() { ProjectId = "core-lib", Type = DependencyType.Required }
            }
        };

        provider.LatestByLoader["core-lib|fabric"] = new MarketplaceVersion
        {
            Id = "cl-1",
            Name = "2.0.0",
            ProjectId = "core-lib",
            ProjectTitle = "Core Lib",
            FileName = "core-lib-fabric.jar",
            DownloadUrl = "https://example.test/core-lib-fabric.jar",
            SelectedLoader = "fabric",
            MatchedMinecraftVersion = "1.21",
            ProjectType = "mod"
        };

        var resolved = await CreateService(provider).ResolveDependenciesAsync(
            _server,
            World,
            "Modrinth",
            "dp-modded",
            "1.21",
            serverCompatibility: new EngineCompatibility("Fabric"));

        var root = Assert.Single(resolved, r => r.ProjectId == "dp-modded");
        Assert.True(root.IsRoot);
        Assert.Equal("datapacks/", root.TargetLocation);

        var modDep = Assert.Single(resolved, r => r.ProjectId == "tensura-mod");
        Assert.Equal("mod", modDep.ProjectType);
        Assert.Equal("mods/", modDep.TargetLocation);
        Assert.True(modDep.IsSelected);
        Assert.Null(modDep.Error);

        var transitive = Assert.Single(resolved, r => r.ProjectId == "core-lib");
        Assert.Equal("mod", transitive.ProjectType);
        Assert.Equal("mods/", transitive.TargetLocation);
        Assert.True(transitive.IsSelected);
        Assert.Null(transitive.Error);
    }

    [Fact]
    public async Task ResolveDependencies_HybridMohistServer_RoutesModToModsAndPluginToPlugins()
    {
        var provider = new FakeAddonProvider();
        provider.Projects["hybrid-dp"] = new MarketplaceProjectInfo { Id = "hybrid-dp", Title = "Hybrid Pack", ProjectType = "datapack" };
        provider.Projects["req-mod"] = new MarketplaceProjectInfo { Id = "req-mod", Title = "Forge Helper", ProjectType = "mod" };
        provider.Projects["req-plugin"] = new MarketplaceProjectInfo { Id = "req-plugin", Title = "Vault Bridge", ProjectType = "plugin" };

        provider.LatestByLoader["hybrid-dp|datapack"] = DpVersion("v1", "hybrid-dp", "Hybrid Pack", "hybrid-dp.zip",
            new MarketplaceDependency { ProjectId = "req-mod", Type = DependencyType.Required },
            new MarketplaceDependency { ProjectId = "req-plugin", Type = DependencyType.Required });

        provider.LatestByLoader["req-mod|forge"] = new MarketplaceVersion
        {
            Id = "m1",
            Name = "1.0",
            ProjectId = "req-mod",
            ProjectTitle = "Forge Helper",
            FileName = "forge-helper-1.20.1.jar",
            DownloadUrl = "https://example.test/forge-helper.jar",
            SelectedLoader = "forge",
            MatchedMinecraftVersion = "1.20.1",
            ProjectType = "mod"
        };

        provider.LatestByLoader["req-plugin|spigot"] = new MarketplaceVersion
        {
            Id = "p1",
            Name = "1.0",
            ProjectId = "req-plugin",
            ProjectTitle = "Vault Bridge",
            FileName = "vault-bridge.jar",
            DownloadUrl = "https://example.test/vault-bridge.jar",
            SelectedLoader = "spigot",
            MatchedMinecraftVersion = "1.20.1",
            ProjectType = "plugin"
        };

        var resolved = await CreateService(provider).ResolveDependenciesAsync(
            _server,
            World,
            "Modrinth",
            "hybrid-dp",
            "1.20.1",
            serverCompatibility: new EngineCompatibility("Mohist"));

        var modDep = Assert.Single(resolved, r => r.ProjectId == "req-mod");
        Assert.Equal("mods/", modDep.TargetLocation);
        Assert.True(modDep.IsSelected);

        var pluginDep = Assert.Single(resolved, r => r.ProjectId == "req-plugin");
        Assert.Equal("plugins/", pluginDep.TargetLocation);
        Assert.True(pluginDep.IsSelected);
    }

    [Fact]
    public async Task ResolveDependencies_VanillaServer_ProducesCalmWarningWithoutBlockingInstall()
    {
        var provider = new FakeAddonProvider();
        provider.Projects["req-mod"] = new MarketplaceProjectInfo { Id = "req-mod", Title = "Gateways", ProjectType = "mod" };
        provider.LatestByLoader["dp-1|datapack"] = DpVersion("v1", "dp-1", "Pack", "pack.zip",
            new MarketplaceDependency { ProjectId = "req-mod", Type = DependencyType.Required });

        var resolved = await CreateService(provider).ResolveDependenciesAsync(
            _server,
            World,
            "Modrinth",
            "dp-1",
            "1.21.1",
            serverCompatibility: new EngineCompatibility("Vanilla"));

        var modDep = Assert.Single(resolved, r => r.ProjectId == "req-mod");
        Assert.False(modDep.IsSelected);
        Assert.False(modDep.IsCheckboxEnabled);
        Assert.Null(modDep.Error);
        Assert.NotNull(modDep.Warning);
        Assert.Contains("Vanilla", modDep.Warning, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InstallModOrPluginDependency_RoutesToCorrectFolderUpdatesAddonManifestAndRejectsClientOnly()
    {
        byte[] validModJar = BuildZipBytes(("fabric.mod.json", "{\"id\":\"helper\",\"environment\":\"*\"}"));
        byte[] validPluginJar = BuildZipBytes(("plugin.yml", "name: HelperPlugin\nversion: 1.0.0\nmain: test.Main\n"));
        byte[] clientJar = BuildZipBytes(("fabric.mod.json", "{\"id\":\"clientonly\",\"environment\":\"client\"}"));

        var provider = new FakeAddonProvider();
        var service = CreateService(provider, req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("clientonly")) return MarketplaceHttpResponses.Bytes(clientJar);
            if (url.Contains("helper-plugin")) return MarketplaceHttpResponses.Bytes(validPluginJar);
            return MarketplaceHttpResponses.Bytes(validModJar);
        });

        var compat = new EngineCompatibility("Mohist");

        string modFile = await service.InstallModOrPluginDependencyAsync(
            _server,
            new ResolvedDependency
            {
                Provider = "Modrinth",
                ProjectId = "helper-mod",
                ProjectTitle = "Helper Mod",
                VersionId = "v1",
                VersionName = "1.0.0",
                FileName = "helper-mod.jar",
                DownloadUrl = "https://example.test/helper-mod.jar",
                ProjectType = "mod",
                SelectedLoader = "Forge"
            },
            compat,
            "1.20.1");

        Assert.Equal("helper-mod.jar", modFile);
        Assert.True(File.Exists(Path.Combine(_server, "mods", "helper-mod.jar")));
        var manifest = await _addonManifest.LoadManifestAsync(_server);
        Assert.Contains(manifest.Entries, e => e.ProjectId == "helper-mod" && e.FileName == "helper-mod.jar");

        await service.InstallModOrPluginDependencyAsync(
            _server,
            new ResolvedDependency
            {
                Provider = "Modrinth",
                ProjectId = "helper-plugin",
                ProjectTitle = "Helper Plugin",
                VersionId = "p1",
                VersionName = "1.0.0",
                FileName = "helper-plugin.jar",
                DownloadUrl = "https://example.test/helper-plugin.jar",
                ProjectType = "plugin",
                SelectedLoader = "Spigot"
            },
            compat,
            "1.20.1");

        Assert.True(File.Exists(Path.Combine(_server, "plugins", "helper-plugin.jar")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallModOrPluginDependencyAsync(
            _server,
            new ResolvedDependency
            {
                Provider = "Modrinth",
                ProjectId = "client-mod",
                ProjectTitle = "Client Only",
                VersionId = "c1",
                FileName = "clientonly.jar",
                DownloadUrl = "https://example.test/clientonly.jar",
                ProjectType = "mod",
                SelectedLoader = "Fabric"
            },
            new EngineCompatibility("Fabric"),
            "1.21"));

        Assert.False(File.Exists(Path.Combine(_server, "mods", "clientonly.jar")));
    }

    [Fact]
    public async Task InspectLocalDataPackAsync_DetectsManifestDuplicateAndResolvesModrinthDependenciesBySha1()
    {
        byte[] oldZipBytes = BuildZipBytes(("pack.mcmeta", """{"pack":{"pack_format":48}}"""), ("data/customns/function/old.mcfunction", "say old"));
        await File.WriteAllBytesAsync(Path.Combine(World, "datapacks.disabled", "legacy-pack-name.zip"), oldZipBytes);
        await _dpManifest.RegisterInstallAsync(_server, "Modrinth", "proj-local", "ver-old", "legacy-pack-name.zip", "Local Cool Pack", null, null);

        byte[] newZipBytes = BuildZipBytes(("pack.mcmeta", """{"pack":{"pack_format":48}}"""), ("data/customns/function/new.mcfunction", "say new"));
        string newLocalPath = Path.Combine(_server, "renamed-upload.zip");
        await File.WriteAllBytesAsync(newLocalPath, newZipBytes);
        string sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(newZipBytes)).ToLowerInvariant();

        string versionFilesJson = $$"""
        {
          "{{sha1}}": {
            "id": "ver-new",
            "project_id": "proj-local",
            "name": "v2.0",
            "version_number": "2.0.0",
            "loaders": ["datapack"],
            "game_versions": ["1.21.1"],
            "dependencies": [
              { "project_id": "req-dp-dep", "dependency_type": "required" }
            ],
            "files": [
              {
                "url": "https://cdn.modrinth.com/data/proj-local/versions/ver-new/renamed-upload.zip",
                "filename": "renamed-upload.zip",
                "primary": true,
                "hashes": { "sha1": "{{sha1}}" }
              }
            ]
          }
        }
        """;

        var http = new HttpClient(new MarketplaceDelegateHttpMessageHandler((req, _) =>
        {
            string url = req.RequestUri!.ToString();
            if (url.Contains("/version_files")) return MarketplaceHttpResponses.Json(versionFilesJson);
            if (url.Contains("/project/proj-local")) return MarketplaceHttpResponses.Json("""{"id":"proj-local","slug":"local-cool-pack","title":"Local Cool Pack","project_type":"datapack"}""");
            if (url.Contains("/project/req-dp-dep/version"))
            {
                return MarketplaceHttpResponses.Json("""
                [
                  {
                    "id": "dep-v1",
                    "project_id": "req-dp-dep",
                    "name": "Dep 1.0",
                    "version_type": "release",
                    "loaders": ["datapack"],
                    "game_versions": ["1.21.1"],
                    "dependencies": [],
                    "files": [{ "url": "https://cdn.modrinth.com/data/req-dp-dep/versions/dep-v1/dep.zip", "filename": "dep.zip", "primary": true }]
                  }
                ]
                """);
            }
            if (url.Contains("/project/req-dp-dep")) return MarketplaceHttpResponses.Json("""{"id":"req-dp-dep","slug":"req-dp-dep","title":"Required DP Dep","project_type":"datapack"}""");
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }));

        var modrinth = new ModrinthService(http);
        var service = CreateService(modrinth);

        var result = await service.InspectLocalDataPackAsync(
            _server,
            World,
            newLocalPath,
            "1.21.1",
            serverCompatibility: new EngineCompatibility("Paper"),
            modrinth: modrinth);

        Assert.Equal("Modrinth", result.MatchedProvider);
        Assert.NotNull(result.MatchedVersion);
        Assert.NotNull(result.DuplicateEntry);
        Assert.Equal("legacy-pack-name.zip", result.DuplicateEntry!.Name);
        var dep = Assert.Single(result.ResolvedDependencies);
        Assert.Equal("req-dp-dep", dep.ProjectId);
        Assert.True(dep.IsSelected);
    }

    [Fact]
    public async Task ResolveDependencies_MissingOptionalDataPackProducesCalmWarningInsteadOfError()
    {
        var provider = new FakeAddonProvider();
        provider.LatestByLoader["dp-root|datapack"] = DpVersion("v1", "dp-root", "Root", "root.zip",
            new MarketplaceDependency { ProjectId = "archived-optional", Type = DependencyType.Optional });

        var resolved = await CreateService(provider).ResolveDependenciesAsync(
            _server,
            World,
            "Modrinth",
            "dp-root",
            "1.21.1",
            serverCompatibility: new EngineCompatibility("Vanilla"));

        var opt = Assert.Single(resolved, r => r.ProjectId == "archived-optional");
        Assert.Null(opt.Error);
        Assert.NotNull(opt.Warning);
        Assert.False(opt.IsSelected);
    }

    private static byte[] BuildZipBytes(params (string EntryName, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                var entry = zip.CreateEntry(entryName);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }
        return ms.ToArray();
    }
}
