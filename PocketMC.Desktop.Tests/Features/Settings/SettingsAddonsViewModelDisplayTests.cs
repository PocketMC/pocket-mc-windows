using PocketMC.Desktop.Core.Interfaces;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using PocketMC.Application.Interfaces;
using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Mods;
using PocketMC.Domain.Models;
using PocketMC.Desktop.Features.Instances.Services;
using PocketMC.Desktop.Features.Settings;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketMC.Desktop.Tests.Features.Settings
{
    public class SettingsAddonsVMDisplayTests : IDisposable
    {
        private readonly string _tempDir;
        private readonly TestServiceProvider _serviceProvider;
        private readonly FakeDialogService _dialogService;

        public SettingsAddonsVMDisplayTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "PocketMC_VMTests_" + Guid.NewGuid());
            Directory.CreateDirectory(_tempDir);

            _serviceProvider = new TestServiceProvider();
            _dialogService = new FakeDialogService();

            var manifestService = new AddonManifestService();
            var stateStore = new AddonStateStore();
            var lifecycleService = new FakeLifecycleService();
            _serviceProvider.Register<AddonManifestService>(manifestService);
            _serviceProvider.Register<AddonStateStore>(stateStore);
            _serviceProvider.Register<BedrockAddonInstaller>(new BedrockAddonInstaller(NullLogger<BedrockAddonInstaller>.Instance));

            var updateService = new AddonUpdateService(
                manifestService,
                null!,
                null!,
                null!,
                null!,
                null!
            );
            _serviceProvider.Register<AddonUpdateService>(updateService);
            _serviceProvider.Register<AddonInventoryService>(
                new AddonInventoryService(
                    manifestService,
                    stateStore,
                    lifecycleService,
                    NullLogger<AddonInventoryService>.Instance));
            _serviceProvider.Register<AddonToggleService>(
                new AddonToggleService(
                    stateStore,
                    lifecycleService,
                    NullLogger<AddonToggleService>.Instance,
                    manifestService));
            _serviceProvider.Register<AddonUpdateCheckService>(
                new AddonUpdateCheckService(
                    manifestService,
                    updateService,
                    NullLogger<AddonUpdateCheckService>.Instance));
            _serviceProvider.Register<PocketMC.Infrastructure.Configuration.SettingsManager>(
                new PocketMC.Infrastructure.Configuration.SettingsManager(Path.Combine(_tempDir, "settings.json")));
        }

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }

        private void WriteJsonFile(string relativePath, string content)
        {
            string fullPath = Path.Combine(_tempDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, content);
        }

        private void CreateDummyJar(string relativePath, string fabricJson)
        {
            string fullPath = Path.Combine(_tempDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            using (var fs = new FileStream(fullPath, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("fabric.mod.json");
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.Write(fabricJson);
                }
            }
        }

        [Fact]
        public void LoadAddons_SelectsCorrectFallbackNameAndSource()
        {
            // Arrange
            // 1. Mod with local metadata
            string modName = "fabric-mod.jar";
            CreateDummyJar($"mods/{modName}", @"{
                ""id"": ""my-mod"",
                ""name"": ""My Fabric Mod"",
                ""version"": ""1.0.0""
            }");

            // 2. Mod without metadata but in manifest (uses DisplayName / ProjectTitle)
            string manifestModName = "manifest-mod.jar";
            CreateDummyJar($"mods/{manifestModName}", @"{""id"": ""manifest-mod"", ""version"": ""1.0.0""}");

            var manifest = new AddonManifest();
            manifest.Entries.Add(new AddonManifestEntry
            {
                Provider = "Modrinth",
                ProjectId = "project-123",
                VersionId = "ver-456",
                FileName = manifestModName,
                ProjectTitle = "Manifest Project Title",
                DisplayName = "Manifest Display Name"
            });
            WriteJsonFile("addon_manifest.json", System.Text.Json.JsonSerializer.Serialize(manifest));

            // 3. Mod with no metadata and not in manifest (uses cleaned filename)
            string manualModName = "manual_mod_v2.jar";
            CreateDummyJar($"mods/{manualModName}", @"{""id"": ""manual_mod_v2"", ""version"": ""1.0.0""}");

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!, // ModpackService
                _dialogService,
                null!, // IAppNavigationService
                _serviceProvider,
                () => false, // isRunningCheck
                () => { } // onAddonChanged
            );

            // Act
            vm.LoadAddonsSync();

            // Assert
            Assert.Equal(3, vm.Mods.Count);

            var mod1 = vm.Mods.First(m => m.FileName == modName);
            Assert.Equal("My Fabric Mod", mod1.DisplayName);
            Assert.Equal("Manual", mod1.SourceLabel);

            var mod2 = vm.Mods.First(m => m.FileName == manifestModName);
            Assert.Equal("manifest mod", mod2.DisplayName);
            Assert.Equal("Modrinth", mod2.SourceLabel);

            var mod3 = vm.Mods.First(m => m.FileName == manualModName);
            Assert.Equal("manual mod v2", mod3.DisplayName);
            Assert.Equal("Manual", mod3.SourceLabel);
        }

        [Fact]
        public async Task ToggleModActiveCommand_EnablesAndDisablesMod()
        {
            // Arrange
            string modName = "test-toggle.jar";
            CreateDummyJar($"mods/{modName}", @"{
                ""id"": ""my-toggle-mod"",
                ""name"": ""Toggle Mod"",
                ""version"": ""1.0.0""
            }");

            var manifest = new AddonManifest();
            manifest.Entries.Add(new AddonManifestEntry
            {
                Provider = "Modrinth",
                ProjectId = "toggle-123",
                VersionId = "ver-123",
                FileName = modName,
                ProjectTitle = "Toggle Mod",
                DisplayName = "Toggle Mod"
            });
            WriteJsonFile("addon_manifest.json", System.Text.Json.JsonSerializer.Serialize(manifest));

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            vm.LoadAddonsSync();
            var modItem = vm.Mods.First(m => m.FileName == modName);
            Assert.False(modItem.IsDisabled);

            // Act - Disable
            await vm.ToggleModActiveAsync(modItem.Path);
            vm.LoadAddonsSync();

            // Assert - Disabled
            string disabledPath = Path.Combine(_tempDir, "mods", ".disabled", "test-toggle.jar.disabled-by-pocketmc");
            Assert.True(File.Exists(disabledPath));
            Assert.False(File.Exists(Path.Combine(_tempDir, "mods", "test-toggle.jar")));

            var manifestService = _serviceProvider.GetService(typeof(AddonManifestService)) as AddonManifestService;
            var updatedManifest = await manifestService!.LoadManifestAsync(_tempDir);
            Assert.Equal("test-toggle.jar", updatedManifest.Entries[0].FileName);

            vm.LoadAddonsSync();
            var disabledItem = vm.Mods.First(m => m.FileName == "test-toggle.jar");
            Assert.True(disabledItem.IsDisabled);

            // Act - Re-enable
            await vm.ToggleModActiveAsync(disabledItem.Path);
            vm.LoadAddonsSync();

            // Assert - Re-enabled
            Assert.True(File.Exists(Path.Combine(_tempDir, "mods", "test-toggle.jar")));
            Assert.False(File.Exists(disabledPath));

            updatedManifest = await manifestService.LoadManifestAsync(_tempDir);
            Assert.Equal("test-toggle.jar", updatedManifest.Entries[0].FileName);
        }

        [Fact]
        public async Task ToggleModActiveAsync_WhenServerIsRunning_DoesNotRenameFileAndShowsWarning()
        {
            // Arrange
            string modName = "test-running.jar";
            CreateDummyJar($"mods/{modName}", @"{
                ""id"": ""my-running-mod"",
                ""name"": ""Running Mod"",
                ""version"": ""1.0.0""
            }");

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => true, // isRunningCheck = true
                () => { }
            );

            vm.LoadAddonsSync();
            var modItem = vm.Mods.First(m => m.FileName == modName);

            _dialogService.ShowMessageCalled = false;

            // Act - Try disabling while server is running
            await vm.ToggleModActiveAsync(modItem.Path);

            // Assert
            Assert.True(File.Exists(Path.Combine(_tempDir, "mods", "test-running.jar")));
            Assert.False(File.Exists(Path.Combine(_tempDir, "mods", ".disabled", "test-running.jar.disabled-by-pocketmc")));
            Assert.True(_dialogService.ShowMessageCalled);
            Assert.Equal("Server is Running", _dialogService.LastMessageTitle);
        }

        [Fact]
        public void LoadAddons_MapsSideSupportCorrectlyFromJarAndManifest()
        {
            // 1. Mod with environment server in fabric.mod.json
            string serverMod = "server-mod.jar";
            CreateDummyJar($"mods/{serverMod}", @"{
                ""id"": ""server-mod"",
                ""name"": ""Server Mod"",
                ""version"": ""1.0.0"",
                ""environment"": ""server""
            }");

            // 2. Mod with no environment (default ClientAndServer)
            string hybridMod = "hybrid-mod.jar";
            CreateDummyJar($"mods/{hybridMod}", @"{
                ""id"": ""hybrid-mod"",
                ""name"": ""Hybrid Mod"",
                ""version"": ""1.0.0""
            }");

            // 3. Mod with no side in jar, but side in manifest (from Modrinth metadata)
            string manifestMod = "manifest-mod.jar";
            CreateDummyJar($"mods/{manifestMod}", @"{""id"": ""manifest-mod"", ""version"": ""1.0.0""}");

            var manifest = new AddonManifest();
            manifest.Entries.Add(new AddonManifestEntry
            {
                Provider = "Modrinth",
                ProjectId = "mod-123",
                VersionId = "ver-123",
                FileName = manifestMod,
                ProjectTitle = "Manifest Mod",
                DisplayName = "Manifest Mod",
                ClientSide = "unsupported",
                ServerSide = "required" // client_side unsupported, server_side required => ServerOnly
            });

            // 4. Mod with server_side optional (OptionalOnServer) in manifest
            string optionalMod = "optional-mod.jar";
            CreateDummyJar($"mods/{optionalMod}", @"{""id"": ""optional-mod"", ""version"": ""1.0.0""}");
            manifest.Entries.Add(new AddonManifestEntry
            {
                Provider = "Modrinth",
                ProjectId = "mod-456",
                VersionId = "ver-456",
                FileName = optionalMod,
                ProjectTitle = "Optional Mod",
                DisplayName = "Optional Mod",
                ClientSide = "required",
                ServerSide = "optional" // server_side optional => OptionalOnServer
            });

            WriteJsonFile("addon_manifest.json", System.Text.Json.JsonSerializer.Serialize(manifest));

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            // Act
            vm.LoadAddonsSync();

            // Assert
            Assert.Equal(4, vm.Mods.Count);

            var item1 = vm.Mods.First(m => m.FileName == serverMod);
            Assert.Equal(ModSideSupport.ServerOnly, item1.SideSupport);
            Assert.False(item1.IsClientOnly);
            Assert.Equal("Server-only", item1.SideLabel);
            Assert.False(item1.ShowSideBadge);

            var item2 = vm.Mods.First(m => m.FileName == hybridMod);
            Assert.Equal(ModSideSupport.ClientAndServer, item2.SideSupport);
            Assert.False(item2.IsClientOnly);
            Assert.Equal("Client + Server", item2.SideLabel);
            Assert.False(item2.ShowSideBadge);

            var item3 = vm.Mods.First(m => m.FileName == manifestMod);
            Assert.Equal(ModSideSupport.ServerOnly, item3.SideSupport);
            Assert.False(item3.IsClientOnly);
            Assert.Equal("Server-only", item3.SideLabel);
            Assert.False(item3.ShowSideBadge);

            var item4 = vm.Mods.First(m => m.FileName == optionalMod);
            Assert.Equal(ModSideSupport.OptionalOnServer, item4.SideSupport);
            Assert.False(item4.IsClientOnly);
            Assert.Equal("Optional on server", item4.SideLabel);
            Assert.False(item4.ShowSideBadge);
        }

        [Fact]
        public void LoadAddons_WhenIncompatibleAddonExists_ShowsIncompatibleWarning()
        {
            // Mod with client-only environment
            string clientMod = "client-mod.jar";
            CreateDummyJar($"mods/{clientMod}", @"{
                ""id"": ""client-mod"",
                ""name"": ""Client Mod"",
                ""version"": ""1.0.0"",
                ""environment"": ""client""
            }");

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            // Act
            vm.LoadAddonsSync();

            // Assert
            Assert.True(vm.ShowIncompatibleWarning);
            Assert.Contains("1 of your installed add-ons appears to be incompatible", vm.IncompatibleWarningMessage);
            Assert.Single(vm.Mods);
            var mod = vm.Mods[0];
            Assert.True(mod.IsIncompatible);
            Assert.True(mod.IsClientOnly);
            Assert.Equal("Client Only", mod.IncompatibleBadgeLabel);
            Assert.True(mod.ShowIncompatibleBadge);
            Assert.Equal("Client-only mod.", mod.IncompatibilityReason);
        }

        [Fact]
        public async Task RemoveIncompatibleAddonsAsync_DeletesIncompatibleFiles_AndReloads()
        {
            // 1 Compatible mod
            string goodMod = "good-mod.jar";
            CreateDummyJar($"mods/{goodMod}", @"{
                ""id"": ""good-mod"",
                ""name"": ""Good Mod"",
                ""version"": ""1.0.0""
            }");

            // 1 Client-only incompatible mod
            string clientMod = "client-mod.jar";
            CreateDummyJar($"mods/{clientMod}", @"{
                ""id"": ""client-mod"",
                ""name"": ""Client Mod"",
                ""version"": ""1.0.0"",
                ""environment"": ""client""
            }");

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            vm.LoadAddonsSync();
            Assert.Equal(2, vm.Mods.Count);
            Assert.True(vm.ShowIncompatibleWarning);

            // Act
            await vm.RemoveIncompatibleAddonsAsync();
            vm.LoadAddonsSync();

            // Assert
            Assert.Single(vm.Mods);
            Assert.Equal(goodMod, vm.Mods[0].FileName);
            Assert.False(vm.ShowIncompatibleWarning);
            Assert.True(File.Exists(Path.Combine(_tempDir, "mods", goodMod)));
            Assert.False(File.Exists(Path.Combine(_tempDir, "mods", clientMod)));
        }

        [Fact]
        public void DismissIncompatibleWarning_HidesWarning()
        {
            string clientMod = "client-mod.jar";
            CreateDummyJar($"mods/{clientMod}", @"{
                ""id"": ""client-mod"",
                ""name"": ""Client Mod"",
                ""version"": ""1.0.0"",
                ""environment"": ""client""
            }");

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            vm.LoadAddonsSync();
            Assert.True(vm.ShowIncompatibleWarning);

            // Act
            vm.DismissIncompatibleWarningCommand.Execute(null);

            // Assert
            Assert.False(vm.ShowIncompatibleWarning);
        }

        [Fact]
        public void DontAskAgainIncompatible_WhenTrueOnInstance_DoesNotShowWarning()
        {
            string clientMod = "client-mod.jar";
            CreateDummyJar($"mods/{clientMod}", @"{
                ""id"": ""client-mod"",
                ""name"": ""Client Mod"",
                ""version"": ""1.0.0"",
                ""environment"": ""client""
            }");

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4",
                DontAskAgainRemoveIncompatibleAddons = true // Instance-level setting
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            vm.LoadAddonsSync();

            // Assert
            Assert.False(vm.ShowIncompatibleWarning);
            Assert.True(vm.DontAskAgainIncompatible);
        }

        [Fact]
        public void LoadAddons_WhenLoaderIncompatible_ShowsLoaderIncompatibleBadge()
        {
            // Forge mod on Fabric server
            string forgeMod = "forge-mod.jar";
            string fullPath = Path.Combine(_tempDir, "mods", forgeMod);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            using (var fs = new FileStream(fullPath, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("META-INF/mods.toml");
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.Write("[[mods]]\nmodId=\"forge-mod\"\nversion=\"1.0.0\"\ndisplayName=\"Forge Mod\"");
                }
            }

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            // Act
            vm.LoadAddonsSync();

            // Assert
            Assert.True(vm.ShowIncompatibleWarning);
            Assert.Single(vm.Mods);
            var mod = vm.Mods[0];
            Assert.True(mod.IsIncompatible);
            Assert.Equal("Loader Incompatible", mod.IncompatibleBadgeLabel);
            Assert.True(mod.ShowIncompatibleBadge);
            Assert.Contains("Forge", mod.IncompatibilityReason);
        }

        [Fact]
        public async Task AddPluginCommand_WhenForgeModSelectedOnPaperServer_ShowsIncompatibleAddonDialog()
        {
            // Forge mod
            string forgeMod = "forge-mod.jar";
            string uploadPath = Path.Combine(_tempDir, "upload_" + forgeMod);
            using (var fs = new FileStream(uploadPath, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("META-INF/mods.toml");
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.Write("[[mods]]\nmodId=\"forge-mod\"\nversion=\"1.0.0\"\ndisplayName=\"Forge Mod\"");
                }
            }

            _dialogService.FilesToReturn = new[] { uploadPath };
            _dialogService.DialogResultToReturn = DialogResult.Yes;

            var metadata = new InstanceMetadata
            {
                ServerType = "Paper",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            // Act
            vm.AddPluginCommand.Execute(null);
            await Task.Delay(100);

            // Assert
            Assert.Contains(_dialogService.ShownDialogs, d => d.Title == "Incompatible Add-on" && d.Message.Contains("Forge mod, not a server plugin"));
        }

        [Fact]
        public async Task AddModCommand_WhenBukkitPluginSelectedOnFabricServer_ShowsInvalidModDialog()
        {
            // Bukkit plugin
            string pluginJar = "bukkit-plugin.jar";
            string uploadPath = Path.Combine(_tempDir, "upload_" + pluginJar);
            using (var fs = new FileStream(uploadPath, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("plugin.yml");
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.Write("name: TestPlugin\nversion: 1.0.0\nmain: com.example.TestPlugin\n");
                }
            }

            _dialogService.FilesToReturn = new[] { uploadPath };
            _dialogService.DialogResultToReturn = DialogResult.Yes;

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            // Act
            vm.AddModCommand.Execute(null);
            await Task.Delay(100);

            // Assert
            Assert.Contains(_dialogService.ShownDialogs, d => d.Title == "Invalid Mod" && d.Message.Contains("Bukkit/Paper plugin, not a Fabric mod"));
        }

        [Fact]
        public async Task AddModCommand_WhenSimultaneousUpload_ShowsSpecificDialogForEachFile()
        {
            // 1. Forge mod (loader mismatch on Fabric)
            string forgeMod = Path.Combine(_tempDir, "forge-mod.jar");
            using (var fs = new FileStream(forgeMod, FileMode.Create))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("META-INF/mods.toml");
                using (var writer = new StreamWriter(entry.Open()))
                {
                    writer.Write("[[mods]]\nmodId=\"forge-mod\"\nversion=\"1.0.0\"\ndisplayName=\"Forge Mod\"");
                }
            }

            // 2. Corrupt jar
            string corruptJar = Path.Combine(_tempDir, "corrupt.jar");
            File.WriteAllText(corruptJar, "Not a valid zip content");

            _dialogService.FilesToReturn = new[] { forgeMod, corruptJar };
            _dialogService.DialogResultToReturn = DialogResult.Yes;

            var metadata = new InstanceMetadata
            {
                ServerType = "Fabric",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            // Act
            vm.AddModCommand.Execute(null);
            await Task.Delay(100);

            // Assert
            Assert.Contains(_dialogService.ShownDialogs, d => d.Title == "Incompatible Mod Loader");
            Assert.Contains(_dialogService.ShownDialogs, d => d.Title == "Corrupt JAR Archive");
        }

        [Fact]
        public void OpenFolderCommand_ForBedrockBehaviorPack_OpensPackDirectory()
        {
            string packDir = Path.Combine(_tempDir, "behavior_packs", "MyTestBP");
            Directory.CreateDirectory(packDir);
            File.WriteAllText(Path.Combine(packDir, "manifest.json"), """
            {
              "format_version": 2,
              "header": {
                "name": "MyTestBP",
                "description": "Test BP",
                "uuid": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
                "version": [1, 0, 0],
                "min_engine_version": [1, 20, 0]
              },
              "modules": [{ "type": "data", "uuid": "11111111-1111-1111-1111-111111111111", "version": [1, 0, 0] }]
            }
            """);

            var metadata = new InstanceMetadata
            {
                ServerType = "Bedrock",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            string? openedFolder = null;
            vm.CustomFolderOpener = p => openedFolder = p;

            vm.LoadAddonsSync();
            Assert.NotEmpty(vm.BehaviorPacks);

            var pack = vm.BehaviorPacks.First(p => p.Name == "MyTestBP");
            vm.OpenFolderCommand.Execute(pack);
            Assert.Equal(packDir, openedFolder);

            openedFolder = null;
            vm.OpenFolderCommand.Execute(pack.DirectoryPath);
            Assert.Equal(packDir, openedFolder);
        }

        [Fact]
        public void OpenFolderCommand_ForBedrockResourcePack_OpensPackDirectory()
        {
            string packDir = Path.Combine(_tempDir, "resource_packs", "MyTestRP");
            Directory.CreateDirectory(packDir);
            File.WriteAllText(Path.Combine(packDir, "manifest.json"), """
            {
              "format_version": 2,
              "header": {
                "name": "MyTestRP",
                "description": "Test RP",
                "uuid": "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
                "version": [1, 0, 0],
                "min_engine_version": [1, 20, 0]
              },
              "modules": [{ "type": "resources", "uuid": "22222222-2222-2222-2222-222222222222", "version": [1, 0, 0] }]
            }
            """);

            var metadata = new InstanceMetadata
            {
                ServerType = "Bedrock",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            string? openedFolder = null;
            vm.CustomFolderOpener = p => openedFolder = p;

            vm.LoadAddonsSync();
            Assert.NotEmpty(vm.ResourcePacks);

            var pack = vm.ResourcePacks.First(p => p.Name == "MyTestRP");
            vm.OpenFolderCommand.Execute(pack);
            Assert.Equal(packDir, openedFolder);

            openedFolder = null;
            vm.OpenFolderCommand.Execute(pack.DirectoryPath);
            Assert.Equal(packDir, openedFolder);
        }

        [Fact]
        public void OpenFolderCommand_ForBedrockFallback_OpensActiveCategoryDirectory()
        {
            string bpDir = Path.Combine(_tempDir, "behavior_packs");
            string rpDir = Path.Combine(_tempDir, "resource_packs");
            Directory.CreateDirectory(bpDir);
            Directory.CreateDirectory(rpDir);

            var metadata = new InstanceMetadata
            {
                ServerType = "Bedrock",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            string? openedFolder = null;
            vm.CustomFolderOpener = p => openedFolder = p;

            vm.SelectedBedrockTab = 0;
            vm.OpenFolderCommand.Execute(null);
            Assert.Equal(bpDir, openedFolder);

            openedFolder = null;
            vm.SelectedBedrockTab = 1;
            vm.OpenFolderCommand.Execute(null);
            Assert.Equal(rpDir, openedFolder);
        }

        [Fact]
        public void OpenFolderCommand_ForPocketminePluginWithDataFolder_OpensPluginDataDirectory()
        {
            string pluginsDir = Path.Combine(_tempDir, "plugins");
            Directory.CreateDirectory(pluginsDir);
            File.WriteAllText(Path.Combine(pluginsDir, "EconomyAPI.phar"), "dummy phar content");
            string dataDir = Path.Combine(pluginsDir, "EconomyAPI");
            Directory.CreateDirectory(dataDir);

            var metadata = new InstanceMetadata
            {
                ServerType = "Pocketmine",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            string? openedFolder = null;
            vm.CustomFolderOpener = p => openedFolder = p;

            vm.LoadAddonsSync();
            Assert.NotEmpty(vm.Plugins);

            var plugin = vm.Plugins.First(p => p.Name == "EconomyAPI");
            vm.OpenFolderCommand.Execute(plugin);
            Assert.Equal(dataDir, openedFolder);

            openedFolder = null;
            vm.OpenFolderCommand.Execute(plugin.Path);
            Assert.Equal(dataDir, openedFolder);
        }

        [Fact]
        public void OpenFolderCommand_ForPocketminePluginWithoutDataFolder_OpensPluginsDirectory()
        {
            string pluginsDir = Path.Combine(_tempDir, "plugins");
            Directory.CreateDirectory(pluginsDir);
            File.WriteAllText(Path.Combine(pluginsDir, "NoDataPlugin.phar"), "dummy phar content");

            var metadata = new InstanceMetadata
            {
                ServerType = "Pocketmine",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            string? openedFolder = null;
            vm.CustomFolderOpener = p => openedFolder = p;

            vm.LoadAddonsSync();
            Assert.NotEmpty(vm.Plugins);

            var plugin = vm.Plugins.First(p => p.Name == "NoDataPlugin");
            vm.OpenFolderCommand.Execute(plugin);
            Assert.Equal(pluginsDir, openedFolder);

            openedFolder = null;
            vm.OpenFolderCommand.Execute(plugin.Path);
            Assert.Equal(pluginsDir, openedFolder);
        }

        [Fact]
        public void OpenFolderCommand_ForPocketmineDirectoryPlugin_OpensPluginDirectory()
        {
            string pluginsDir = Path.Combine(_tempDir, "plugins");
            string sourcePluginDir = Path.Combine(pluginsDir, "MySourcePlugin");
            Directory.CreateDirectory(sourcePluginDir);
            File.WriteAllText(Path.Combine(sourcePluginDir, "plugin.yml"), "name: MySourcePlugin\nversion: 1.0.0\nmain: MainClass\napi: 5.0.0");

            var metadata = new InstanceMetadata
            {
                ServerType = "Pocketmine",
                MinecraftVersion = "1.20.4"
            };

            var vm = new SettingsAddonsVM(
                metadata,
                _tempDir,
                null!,
                _dialogService,
                null!,
                _serviceProvider,
                () => false,
                () => { }
            );

            string? openedFolder = null;
            vm.CustomFolderOpener = p => openedFolder = p;

            vm.LoadAddonsSync();
            Assert.NotEmpty(vm.Plugins);

            var plugin = vm.Plugins.First(p => p.Name == "MySourcePlugin");
            Assert.Equal(sourcePluginDir, plugin.Path);

            vm.OpenFolderCommand.Execute(plugin);
            Assert.Equal(sourcePluginDir, openedFolder);

            openedFolder = null;
            vm.OpenFolderCommand.Execute(plugin.Path);
            Assert.Equal(sourcePluginDir, openedFolder);
        }

        [Fact]
        public async Task ToggleModActiveCommand_UpdatesSingleModInPlace_WithoutCollectionResetOrIsLoadingFlash()
        {
            CreateDummyJar("mods/alpha.jar", """{"id":"alpha","name":"Alpha Mod","version":"1.0.0"}""");
            CreateDummyJar("mods/beta.jar", """{"id":"beta","name":"Beta Mod","version":"1.0.0"}""");

            var metadata = new InstanceMetadata { ServerType = "Fabric", MinecraftVersion = "1.21.1" };
            var vm = new SettingsAddonsVM(metadata, _tempDir, null!, _dialogService, null!, _serviceProvider, () => false, () => { });
            vm.LoadAddonsSync();

            Assert.Equal(2, vm.Mods.Count);
            var alpha = vm.Mods.First(m => m.FileName == "alpha.jar");
            var beta = vm.Mods.First(m => m.FileName == "beta.jar");

            var modCollectionChanges = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            vm.Mods.CollectionChanged += (_, e) => modCollectionChanges.Add(e.Action);
            bool sawIsLoadingTrue = false;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SettingsAddonsVM.IsLoading) && vm.IsLoading)
                    sawIsLoadingTrue = true;
            };

            // Disable Alpha directly through ToggleModActiveCommand (no LoadAddonsSync needed)
            vm.ToggleModActiveCommand.Execute(alpha);
            await WaitUntilAsync(() => alpha.IsDisabled);

            Assert.False(sawIsLoadingTrue);
            Assert.Empty(modCollectionChanges);
            Assert.Same(alpha, vm.Mods.First(m => m.FileName == "alpha.jar"));
            Assert.Same(beta, vm.Mods.First(m => m.FileName == "beta.jar"));
            Assert.False(alpha.IsEnabled);
            Assert.True(beta.IsEnabled);
            Assert.True(File.Exists(alpha.Path));
            Assert.Contains(".disabled", alpha.Path, StringComparison.OrdinalIgnoreCase);

            // Re-enable Alpha consecutively via command without reloading collection
            vm.ToggleModActiveCommand.Execute(alpha);
            await WaitUntilAsync(() => !alpha.IsDisabled);

            Assert.False(sawIsLoadingTrue);
            Assert.Empty(modCollectionChanges);
            Assert.True(alpha.IsEnabled);
            Assert.True(File.Exists(alpha.Path));
            Assert.DoesNotContain(".disabled", alpha.Path, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ToggleBedrockPackCommand_UpdatesInPlaceWithoutMovingSiblingContainers()
        {
            string worldsDir = Path.Combine(_tempDir, "worlds", "Bedrock level");
            string bp1Dir = Path.Combine(_tempDir, "behavior_packs", "bp1");
            string bp2Dir = Path.Combine(_tempDir, "behavior_packs", "bp2");
            string rp1Dir = Path.Combine(_tempDir, "resource_packs", "rp1");
            string rp2Dir = Path.Combine(_tempDir, "resource_packs", "rp2");
            Directory.CreateDirectory(worldsDir);
            Directory.CreateDirectory(bp1Dir);
            Directory.CreateDirectory(bp2Dir);
            Directory.CreateDirectory(rp1Dir);
            Directory.CreateDirectory(rp2Dir);

            File.WriteAllText(Path.Combine(_tempDir, "server.properties"), "level-name=Bedrock level\n");
            string bp1Id = "11111111-1111-1111-1111-111111111111";
            string bp2Id = "22222222-2222-2222-2222-222222222222";
            string rp1Id = "33333333-3333-3333-3333-333333333333";
            string rp2Id = "44444444-4444-4444-4444-444444444444";

            File.WriteAllText(Path.Combine(bp1Dir, "manifest.json"), $$"""{"format_version":2,"header":{"name":"BP 1","uuid":"{{bp1Id}}","version":[1,0,0]},"modules":[{"type":"data","uuid":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa","version":[1,0,0]}]}""");
            File.WriteAllText(Path.Combine(bp2Dir, "manifest.json"), $$"""{"format_version":2,"header":{"name":"BP 2","uuid":"{{bp2Id}}","version":[1,0,0]},"modules":[{"type":"data","uuid":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb","version":[1,0,0]}]}""");
            File.WriteAllText(Path.Combine(rp1Dir, "manifest.json"), $$"""{"format_version":2,"header":{"name":"RP 1","uuid":"{{rp1Id}}","version":[1,0,0]},"modules":[{"type":"resources","uuid":"cccccccc-cccc-cccc-cccc-cccccccccccc","version":[1,0,0]}]}""");
            File.WriteAllText(Path.Combine(rp2Dir, "manifest.json"), $$"""{"format_version":2,"header":{"name":"RP 2","uuid":"{{rp2Id}}","version":[1,0,0]},"modules":[{"type":"resources","uuid":"dddddddd-dddd-dddd-dddd-dddddddddddd","version":[1,0,0]}]}""");

            File.WriteAllText(Path.Combine(worldsDir, "world_behavior_packs.json"), $$"""[{"pack_id":"{{bp1Id}}","version":[1,0,0]},{"pack_id":"{{bp2Id}}","version":[1,0,0]}]""");
            File.WriteAllText(Path.Combine(worldsDir, "world_resource_packs.json"), $$"""[{"pack_id":"{{rp1Id}}","version":[1,0,0]},{"pack_id":"{{rp2Id}}","version":[1,0,0]}]""");

            var metadata = new InstanceMetadata { ServerType = "Bedrock", MinecraftVersion = "1.21.0" };
            var vm = new SettingsAddonsVM(metadata, _tempDir, null!, _dialogService, null!, _serviceProvider, () => false, () => { });
            vm.LoadAddonsSync();

            Assert.Equal(2, vm.BehaviorPacks.Count);
            Assert.Equal(2, vm.ResourcePacks.Count);

            var bpChanges = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            var rpChanges = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
            vm.BehaviorPacks.CollectionChanged += (_, e) => bpChanges.Add(e.Action);
            vm.ResourcePacks.CollectionChanged += (_, e) => rpChanges.Add(e.Action);

            var bp1 = vm.BehaviorPacks.First(p => p.Uuid == bp1Id);
            var bp2 = vm.BehaviorPacks.First(p => p.Uuid == bp2Id);
            vm.ToggleBedrockPackCommand.Execute(bp1);
            await WaitUntilAsync(() => !bp1.IsEnabled);

            Assert.Empty(bpChanges);
            Assert.False(bp1.IsEnabled);
            Assert.True(bp2.IsEnabled);
            Assert.Equal(1, bp2.LoadOrder);

            var rp1 = vm.ResourcePacks.First(p => p.Uuid == rp1Id);
            var rp2 = vm.ResourcePacks.First(p => p.Uuid == rp2Id);
            vm.ToggleBedrockPackCommand.Execute(rp1);
            await WaitUntilAsync(() => !rp1.IsEnabled);

            Assert.Empty(rpChanges);
            Assert.False(rp1.IsEnabled);
            Assert.True(rp2.IsEnabled);
            Assert.Equal(1, rp2.LoadOrder);
        }

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
        {
            var start = Environment.TickCount64;
            while (!condition())
            {
                if (Environment.TickCount64 - start > timeoutMs)
                    throw new TimeoutException("Timed out waiting for async toggle state update.");
                await Task.Delay(15);
            }
        }
    }

    public class TestServiceProvider : IServiceProvider
    {
        private readonly System.Collections.Generic.Dictionary<Type, object> _services = new();

        public void Register<T>(T instance) where T : class
        {
            _services[typeof(T)] = instance;
        }

        public object? GetService(Type serviceType)
        {
            return _services.TryGetValue(serviceType, out var value) ? value : null;
        }
    }

    public class FakeDialogService : IDialogService
    {
        public bool ShowMessageCalled { get; set; }
        public string? LastMessageTitle { get; set; }
        public string? LastMessageContent { get; set; }
        public System.Collections.Generic.List<(string Title, string Message, DialogType Type)> ShownDialogs { get; } = new();
        public DialogResult DialogResultToReturn { get; set; } = DialogResult.Yes;
        public string[] FilesToReturn { get; set; } = Array.Empty<string>();

        public Task<DialogResult> ShowDialogAsync(string title, string message, DialogType type = DialogType.Information, bool showCancel = false, string? primaryButtonText = null, string? secondaryButtonText = null, string? cancelButtonText = null, string? linkText = null, string? linkUrl = null)
        {
            ShownDialogs.Add((title, message, type));
            return Task.FromResult(DialogResultToReturn);
        }

        public void ShowMessage(string title, string message, DialogType type = DialogType.Information)
        {
            ShowMessageCalled = true;
            LastMessageTitle = title;
            LastMessageContent = message;
            ShownDialogs.Add((title, message, type));
        }

        public Task<string?> OpenFolderDialogAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> OpenFileDialogAsync(string title, string filter = "All Files (*.*)|*.*") => Task.FromResult<string?>(null);
        public Task<(string? Username, string? Password)> PromptCredentialsAsync(string title, string message, bool askUsername, bool askPassword) => Task.FromResult<(string? Username, string? Password)>((null, null));
        public Task<string[]> OpenFilesDialogAsync(string title, string filter = "All Files (*.*)|*.*") => Task.FromResult(FilesToReturn);
        public Task ShowProgressDialogAsync(string title, string message, Func<IProgress<double>, Task> action) => action(new Progress<double>());
        public Task ShowProgressDialogAsync(string title, string message, Func<IProgress<ProgressDialogUpdate>, Task> action) => action(new Progress<ProgressDialogUpdate>());
    }

    public class FakeLifecycleService : IServerLifecycleService
    {
        public event Action<Guid, ServerState>? OnInstanceStateChanged { add { } remove { } }
        public event Action<Guid, int>? OnRestartCountdownTick { add { } remove { } }

        public Task StartAsync(InstanceMetadata meta) => Task.CompletedTask;
        public Task StopAsync(Guid instanceId) => Task.CompletedTask;
        public void Kill(Guid instanceId) { }
        public void KillAll() { }
        public bool IsRunning(Guid instanceId) => false;
        public bool IsWaitingToRestart(Guid instanceId) => false;
        public void AbortRestartDelay(Guid instanceId) { }
        public Task RestartAsync(Guid instanceId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public IServerProcess? GetProcess(Guid instanceId) => null;
        public DateTime? GetSessionStartTime(Guid instanceId) => null;
        public Task ReleaseInstanceAsync(Guid instanceId) => Task.CompletedTask;
    }
}
