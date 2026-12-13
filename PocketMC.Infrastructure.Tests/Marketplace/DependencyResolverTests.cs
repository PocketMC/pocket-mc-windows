using PocketMC.Infrastructure.Marketplace;
using PocketMC.Domain.Models;
using PocketMC.Domain.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PocketMC.Domain.Models;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Marketplace
{
    public class DependencyResolverTests
    {
        private class MockProvider : IAddonProvider
        {
            public string Name => "Mock";
            public Dictionary<string, MarketplaceVersion> Versions = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, MarketplaceVersion> VersionsById = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, MarketplaceProjectInfo> ProjectInfos = new(StringComparer.OrdinalIgnoreCase);

            public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader)
            {
                return Task.FromResult(Versions.GetValueOrDefault(projectId));
            }

            public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
            {
                return Task.FromResult(Versions.GetValueOrDefault(projectId));
            }

            public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId)
            {
                if (VersionsById.TryGetValue(versionId, out var v)) return Task.FromResult<MarketplaceVersion?>(v);
                return Task.FromResult<MarketplaceVersion?>(null);
            }

            public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId)
            {
                if (ProjectInfos.TryGetValue(projectId, out var p)) return Task.FromResult<MarketplaceProjectInfo?>(p);
                return Task.FromResult<MarketplaceProjectInfo?>(null);
            }
        }

        [Fact]
        public async Task ResolveAsync_ShouldResolveTransitiveDependencies()
        {
            // Arrange
            var provider = new MockProvider();
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                ProjectTitle = "Mod A",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "B", Type = DependencyType.Required }
                }
            };
            provider.Versions["B"] = new MarketplaceVersion
            {
                ProjectId = "B",
                ProjectTitle = "Mod B",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "C", Type = DependencyType.Optional }
                }
            };
            provider.Versions["C"] = new MarketplaceVersion
            {
                ProjectId = "C",
                ProjectTitle = "Mod C"
            };

            var manifestService = new AddonManifestService(); // Use real service, it just checks files
            var resolver = new DependencyResolverService(manifestService);

            // Act
            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            // Assert
            Assert.Equal(3, results.Count);
            Assert.Contains(results, r => r.ProjectId == "A" && r.Type == DependencyType.Required);
            Assert.Contains(results, r => r.ProjectId == "B" && r.Type == DependencyType.Required);
            Assert.Contains(results, r => r.ProjectId == "C" && r.Type == DependencyType.Optional);
            Assert.All(results, r => Assert.True(r.IsSelected)); // Optional should be selected by default
        }

        [Fact]
        public async Task ResolveAsync_ShouldHandleCycles()
        {
            // Arrange
            var provider = new MockProvider();
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "B", Type = DependencyType.Required }
                }
            };
            provider.Versions["B"] = new MarketplaceVersion
            {
                ProjectId = "B",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "A", Type = DependencyType.Required }
                }
            };

            var resolver = new DependencyResolverService(new AddonManifestService());

            // Act
            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            // Assert
            Assert.Equal(2, results.Count);
            Assert.Contains(results, r => r.ProjectId == "A");
            Assert.Contains(results, r => r.ProjectId == "B");
        }
        [Fact]
        public async Task ResolveAsync_ShouldNormalizeIdsAndHandleDuplicates()
        {
            // Arrange
            var provider = new MockProvider();
            // A depends on "b-slug" (slug)
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "b-slug", Type = DependencyType.Required }
                }
            };
            // "b-slug" actually has ProjectId "B-CANONICAL-ID"
            provider.Versions["b-slug"] = new MarketplaceVersion
            {
                ProjectId = "B-CANONICAL-ID",
                ProjectTitle = "Mod B"
            };
            // Also add the canonical one in case it's looked up directly
            provider.Versions["B-CANONICAL-ID"] = provider.Versions["b-slug"];

            var resolver = new DependencyResolverService(new AddonManifestService());

            // Act
            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            // Assert
            Assert.Equal(2, results.Count);
            Assert.Contains(results, r => r.ProjectId == "A");
            Assert.Contains(results, r => r.ProjectId == "B-CANONICAL-ID");
            Assert.DoesNotContain(results, r => r.ProjectId == "b-slug");
        }
        [Fact]
        public async Task ResolveAsync_ShouldWorkWhenSlugMatchesId()
        {
            // Arrange
            var provider = new MockProvider();
            // Slug is "A", ProjectId is also "A"
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                ProjectTitle = "Mod A",
                Dependencies = new List<MarketplaceDependency>()
            };

            var resolver = new DependencyResolverService(new AddonManifestService());

            // Act
            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            // Assert
            Assert.Single(results);
            Assert.Equal("A", results[0].ProjectId);
        }

        [Fact]
        public async Task ResolveAsync_ShouldResolveDependencyVersionIdViaGetVersionByIdAsync()
        {
            var provider = new MockProvider();
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                ProjectTitle = "Mod A",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "B", VersionId = "B-VER-123", Type = DependencyType.Required }
                }
            };
            provider.VersionsById["B-VER-123"] = new MarketplaceVersion
            {
                Id = "B-VER-123",
                ProjectId = "B",
                ProjectTitle = "Mod B Special File",
                FileName = "special-b.jar"
            };

            var resolver = new DependencyResolverService(new AddonManifestService());

            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            Assert.Equal(2, results.Count);
            var bDep = results.FirstOrDefault(r => r.ProjectId == "B");
            Assert.NotNull(bDep);
            Assert.Equal("B-VER-123", bDep.VersionId);
            Assert.Equal("Mod B Special File", bDep.ProjectTitle);
            Assert.Equal("special-b.jar", bDep.FileName);
        }

        [Fact]
        public async Task ResolveAsync_ShouldFallbackToLatestCompatibleIfVersionIdFetchFails()
        {
            var provider = new MockProvider();
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                ProjectTitle = "Mod A",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "B", VersionId = "B-VER-NONEXISTENT", Type = DependencyType.Required }
                }
            };
            provider.Versions["B"] = new MarketplaceVersion
            {
                Id = "B-LATEST",
                ProjectId = "B",
                ProjectTitle = "Mod B Latest"
            };

            var resolver = new DependencyResolverService(new AddonManifestService());

            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            Assert.Equal(2, results.Count);
            var bDep = results.FirstOrDefault(r => r.ProjectId == "B");
            Assert.NotNull(bDep);
            Assert.Equal("B-LATEST", bDep.VersionId);
            Assert.Equal("Mod B Latest", bDep.ProjectTitle);
        }

        [Fact]
        public async Task ResolveAsync_FailedDependency_FetchesProjectTitleFromGetProjectInfoAsync()
        {
            var provider = new MockProvider();
            provider.Versions["A"] = new MarketplaceVersion
            {
                ProjectId = "A",
                Dependencies = new List<MarketplaceDependency>
                {
                    new MarketplaceDependency { ProjectId = "B", Type = DependencyType.Required }
                }
            };
            provider.ProjectInfos["B"] = new MarketplaceProjectInfo
            {
                Id = "B",
                Title = "Mod B Readable Name"
            };

            var resolver = new DependencyResolverService(new AddonManifestService());

            var results = await resolver.ResolveAsync(provider, "dummy_dir", "A", "1.20.1", "fabric", new EngineCompatibility("Fabric"));

            Assert.Equal(2, results.Count);
            var bDep = results.FirstOrDefault(r => r.ProjectId == "B");
            Assert.NotNull(bDep);
            Assert.Equal("Mod B Readable Name", bDep.ProjectTitle);
            Assert.NotNull(bDep.Error);
        }

        [Fact]
        public async Task ResolveAsync_EmptyLoaderAndVersion_ResolvesSuccessfully()
        {
            var provider = new MockProvider();
            provider.Versions["modpack-1"] = new MarketplaceVersion
            {
                ProjectId = "modpack-1",
                ProjectTitle = "Cool Modpack",
                DownloadUrl = "https://example.com/pack.mrpack",
                FileName = "pack.mrpack",
                SelectedLoader = "fabric",
                MatchedMinecraftVersion = "1.20.1"
            };

            var resolver = new DependencyResolverService(new AddonManifestService());

            var results = await resolver.ResolveAsync(provider, "dummy_dir", "modpack-1", "", "", new EngineCompatibility("Vanilla"));

            Assert.Single(results);
            var root = results[0];
            Assert.Equal("modpack-1", root.ProjectId);
            Assert.Null(root.Error);
            Assert.Equal("https://example.com/pack.mrpack", root.DownloadUrl);
        }

        [Fact]
        public async Task ResolveAsync_NotFoundWithEmptyVersion_FormatsErrorMessageCleanly()
        {
            var provider = new MockProvider();
            var resolver = new DependencyResolverService(new AddonManifestService());

            var results = await resolver.ResolveAsync(provider, "dummy_dir", "missing-pack", "", "", new EngineCompatibility("Vanilla"));

            Assert.Single(results);
            var root = results[0];
            Assert.NotNull(root.Error);
            Assert.Equal("No compatible Any version found.", root.Error);
        }

        [Fact]
        public async Task ResolveDependenciesForVersionAsync_ResolvesMissingDepsWithoutReaddingRoot()
        {
            var provider = new MockProvider();
            provider.Versions["dep-b"] = new MarketplaceVersion
            {
                ProjectId = "dep-b",
                ProjectTitle = "Dep B",
                FileName = "dep-b.jar",
                DownloadUrl = "https://example.com/dep-b.jar",
                ProjectType = "mod"
            };
            provider.Versions["opt-c"] = new MarketplaceVersion
            {
                ProjectId = "opt-c",
                ProjectTitle = "Opt C",
                FileName = "opt-c.jar",
                DownloadUrl = "https://example.com/opt-c.jar",
                ProjectType = "plugin"
            };

            var rootVersion = new MarketplaceVersion
            {
                Id = "v1",
                ProjectId = "root-a",
                ProjectTitle = "Root A",
                FileName = "root-a.jar",
                SelectedLoader = "forge",
                MatchedMinecraftVersion = "1.20.1",
                Dependencies = new List<MarketplaceDependency>
                {
                    new() { ProjectId = "dep-b", Type = DependencyType.Required },
                    new() { ProjectId = "opt-c", Type = DependencyType.Optional }
                }
            };

            var resolver = new DependencyResolverService(new AddonManifestService());
            var compat = new EngineCompatibility("Mohist");

            var results = await resolver.ResolveDependenciesForVersionAsync(provider, "dummy_dir", rootVersion, "1.20.1", "forge", compat);

            Assert.DoesNotContain(results, r => r.ProjectId == "root-a");
            var modDep = Assert.Single(results, r => r.ProjectId == "dep-b");
            Assert.Equal("mods/", modDep.TargetLocation);
            Assert.True(modDep.IsSelected);

            var pluginDep = Assert.Single(results, r => r.ProjectId == "opt-c");
            Assert.Equal("plugins/", pluginDep.TargetLocation);
        }

        [Fact]
        public async Task ResolveAsync_PaperChildDependency_PreservesPaperLoaderCandidates()
        {
            var requestedLoaders = new List<IReadOnlyList<string>>();
            var provider = new LoaderCapturingProvider(requestedLoaders);
            provider.Versions["root-plugin"] = new MarketplaceVersion
            {
                Id = "v-root",
                ProjectId = "root-plugin",
                ProjectTitle = "VeinMiner Enchantment",
                FileName = "veinminer-enchantment.jar",
                DownloadUrl = "https://example.com/veinminer-enchantment.jar",
                SelectedLoader = "paper",
                ProjectType = "mod",
                Dependencies = new List<MarketplaceDependency>
                {
                    new() { ProjectId = "paper-only-dep", Type = DependencyType.Required }
                }
            };
            provider.Versions["paper-only-dep"] = new MarketplaceVersion
            {
                Id = "v-dep",
                ProjectId = "paper-only-dep",
                ProjectTitle = "VeinMiner",
                FileName = "veinminer-paper.jar",
                DownloadUrl = "https://example.com/veinminer-paper.jar",
                SelectedLoader = "paper",
                ProjectType = "mod"
            };

            var resolver = new DependencyResolverService(new AddonManifestService());
            var paperCompat = new EngineCompatibility("Paper");

            var results = await resolver.ResolveAsync(provider, "dummy_dir", "root-plugin", "1.21.1", paperCompat.LoaderName, paperCompat);

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.Null(r.Error));
            Assert.Equal(2, requestedLoaders.Count);
            Assert.Contains("paper", requestedLoaders[1]);
        }

        [Fact]
        public void IsPluginResolvedItem_HybridMohistRoutesSpigotLoaderToPluginsEvenWhenProjectTypeIsMod()
        {
            var mohist = new EngineCompatibility("Mohist");

            Assert.True(DependencyResolverService.IsPluginResolvedItem("mod", "spigot", mohist));
            Assert.True(DependencyResolverService.IsPluginResolvedItem("mod", "paper", mohist));
            Assert.True(DependencyResolverService.IsPluginResolvedItem("mod", "bukkit", mohist));
            Assert.False(DependencyResolverService.IsPluginResolvedItem("mod", "forge", mohist));
            Assert.True(DependencyResolverService.IsPluginResolvedItem("plugin", null, mohist));
        }

        private sealed class LoaderCapturingProvider(List<IReadOnlyList<string>> calls) : IAddonProvider
        {
            public string Name => "Mock";
            public Dictionary<string, MarketplaceVersion> Versions { get; } = new(StringComparer.OrdinalIgnoreCase);

            public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, string loader) =>
                GetLatestVersionAsync(projectId, mcVersion, new[] { loader });

            public Task<MarketplaceVersion?> GetLatestVersionAsync(string projectId, string mcVersion, IReadOnlyList<string> loaderCandidates)
            {
                calls.Add(loaderCandidates);
                if (Versions.TryGetValue(projectId, out var v) &&
                    (string.IsNullOrEmpty(v.SelectedLoader) || loaderCandidates.Contains(v.SelectedLoader, StringComparer.OrdinalIgnoreCase)))
                {
                    return Task.FromResult<MarketplaceVersion?>(v);
                }
                return Task.FromResult<MarketplaceVersion?>(null);
            }

            public Task<MarketplaceVersion?> GetVersionByIdAsync(string versionId) => Task.FromResult<MarketplaceVersion?>(null);
            public Task<MarketplaceProjectInfo?> GetProjectInfoAsync(string projectId) => Task.FromResult<MarketplaceProjectInfo?>(null);
        }
    }
}


