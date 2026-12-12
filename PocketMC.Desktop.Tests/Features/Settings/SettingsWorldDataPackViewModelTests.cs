using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Tests.TestSupport.Utilities;

namespace PocketMC.Desktop.Tests.Features.Settings;

public sealed class SettingsWorldDataPackViewModelTests : IDisposable
{
    private readonly string _serverDir = Path.Combine(Path.GetTempPath(), "pmc-swvm-" + Guid.NewGuid().ToString("N"));
    private string WorldDir => Path.Combine(_serverDir, "world");

    public SettingsWorldDataPackViewModelTests()
    {
        Directory.CreateDirectory(Path.Combine(WorldDir, "datapacks"));
        Directory.CreateDirectory(Path.Combine(WorldDir, "datapacks.disabled"));
        File.WriteAllText(Path.Combine(_serverDir, "server.properties"), "level-name=world\n");
    }

    public void Dispose() => Directory.Delete(_serverDir, true);

    private SettingsWorldVM CreateVm(
        Func<bool>? isRunningCheck = null,
        IDialogService? dialogService = null,
        IAddonProvider[]? providers = null,
        HttpMessageHandler? downloadHandler = null,
        Action? markDirty = null,
        Action<string, string>? syncProp = null)
    {
        var metadata = new InstanceMetadata
        {
            Name = "Test",
            ServerType = "Paper",
            MinecraftVersion = "1.21.1"
        };
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        var httpFactoryMock = new Mock<IHttpClientFactory>();
        if (downloadHandler != null)
        {
            httpFactoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(downloadHandler));
        }
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(httpFactoryMock.Object, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);
        var providerList = providers ?? Array.Empty<IAddonProvider>();
        var dataPacks = new DataPackInstallService(providerList, installer, manifest);
        var resourcePackService = new ServerResourcePackService(providerList);

        var services = new ServiceCollection()
            .AddSingleton(dataPacks)
            .AddSingleton(resourcePackService)
            .BuildServiceProvider();

        var appState = new ApplicationState();
        var pathService = new InstancePathService(appState);
        var registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);
        var instanceManager = new InstanceManager(
            registry,
            pathService,
            appState,
            new Mock<IAssetProvider>().Object,
            NullLogger<InstanceManager>.Instance,
            new ServiceCollection().BuildServiceProvider());
        var configService = new ServerConfigurationService(instanceManager, new Mock<IGeyserDetector>().Object);

        return new SettingsWorldVM(
            _serverDir,
            new WorldManager(NullLogger<WorldManager>.Instance),
            configService,
            metadata,
            dialogService ?? new Mock<IDialogService>().Object,
            new Mock<IAppDispatcher>().Object,
            new Mock<IAppNavigationService>().Object,
            services,
            "1.21.1",
            ServerSettingsProfile.FromMetadata(metadata, isGeyserInstalled: false),
            isRunningCheck ?? (() => false),
            markDirty ?? (() => { }),
            syncProp);
    }

    [Fact]
    public void SortOptions_MatchAddonsConvention()
    {
        var vm = CreateVm();

        Assert.Equal(new[] { "Name", "Last Modified", "Size", "Source" }, vm.DataPackSortOptions);
        Assert.Equal("Name", vm.SelectedDataPackSortOption);
    }

    [Fact]
    public async Task LoadDataPacksAsync_PopulatesMetadataAndSupportsAddonsSortAndSearch()
    {
        string aPath = Path.Combine(WorldDir, "datapacks", "alpha-pack.zip");
        string bPath = Path.Combine(WorldDir, "datapacks.disabled", "beta-pack.zip");
        await File.WriteAllBytesAsync(aPath, new byte[2048]);
        await File.WriteAllBytesAsync(bPath, new byte[4096]);
        File.SetLastWriteTimeUtc(aPath, DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(bPath, DateTime.UtcNow.AddDays(-1));

        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(
            _serverDir,
            "Modrinth",
            "p-beta",
            "v2",
            "beta-pack.zip",
            "Beta Pack",
            null,
            null,
            minecraftVersion: "1.21.1",
            versionName: "2.4.0");

        var vm = CreateVm();
        await vm.LoadDataPacksAsync();

        Assert.Equal(2, vm.DataPacks.Count);

        var beta = Assert.Single(vm.DataPacks, p => p.FileName == "beta-pack.zip");
        Assert.Equal("Beta Pack", beta.DisplayName);
        Assert.Equal("2.4.0", beta.Version);
        Assert.Equal("1.21.1", beta.MinecraftVersion);
        Assert.Equal("Modrinth", beta.SourceLabel);
        Assert.False(beta.IsEnabled);
        Assert.NotNull(beta.Icon);

        var alpha = Assert.Single(vm.DataPacks, p => p.FileName == "alpha-pack.zip");
        Assert.Equal("alpha-pack", alpha.DisplayName);
        Assert.Equal("Manual", alpha.SourceLabel);
        Assert.True(alpha.IsEnabled);
        Assert.NotNull(alpha.Icon);

        // Sort by Size (descending): beta (4KB) then alpha (2KB)
        vm.SelectedDataPackSortOption = "Size";
        Assert.Equal(new[] { "beta-pack.zip", "alpha-pack.zip" }, vm.DataPacks.Select(p => p.FileName));

        // Sort by Last Modified (descending): beta (newer) then alpha (older)
        vm.SelectedDataPackSortOption = "Last Modified";
        Assert.Equal(new[] { "beta-pack.zip", "alpha-pack.zip" }, vm.DataPacks.Select(p => p.FileName));

        // Sort by Source: Manual ("alpha-pack") then Modrinth ("beta-pack")
        vm.SelectedDataPackSortOption = "Source";
        Assert.Equal(new[] { "alpha-pack.zip", "beta-pack.zip" }, vm.DataPacks.Select(p => p.FileName));

        // Search by Version metadata
        vm.DataPackSearchText = "2.4.0";
        Assert.Single(vm.DataPacks);
        Assert.Equal("beta-pack.zip", vm.DataPacks[0].FileName);
    }

    [Fact]
    public async Task RefreshRunningState_DisablesTogglingWhenServerRunning()
    {
        await File.WriteAllBytesAsync(Path.Combine(WorldDir, "datapacks", "pack.zip"), new byte[128]);
        bool running = false;
        var vm = CreateVm(() => running);
        await vm.LoadDataPacksAsync();

        Assert.True(Assert.Single(vm.DataPacks).CanToggle);
        Assert.False(vm.ShowServerRunningDataPackMessage);

        running = true;
        vm.RefreshRunningState();

        Assert.False(Assert.Single(vm.DataPacks).CanToggle);
        Assert.True(vm.ShowServerRunningDataPackMessage);
    }

    [Fact]
    public void ServerSettingsXaml_DataPacksListUsesToggleSwitchAndMoreOptionsMenu()
    {
        string xaml = File.ReadAllText(TestSourceFileResolver.Resolve(
            "PocketMC.Desktop",
            "Features",
            "Settings",
            "ServerSettingsPage.xaml"));

        int start = xaml.IndexOf("<!-- SUB-PAGE 2: DATA PACKS (Java) -->", StringComparison.Ordinal);
        int end = xaml.IndexOf("<!-- Empty Data Packs State -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        string section = xaml[start..end];

        Assert.Contains("DataPacksSearchTextBox", section);
        Assert.Contains("<ui:ToggleSwitch IsChecked=\"{Binding IsEnabled, Mode=OneWay}\"", section);
        Assert.Contains("MoreVertical20", section);
        Assert.Contains("Header=\"{loc:Tr 'Open Folder'}\"", section);
        Assert.Contains("Header=\"{loc:Tr 'Delete'}\"", section);
        Assert.Contains("<Image Source=\"{Binding Icon}\"", section);
        Assert.Contains("ShowIncompatibleBadge", section);
    }

    [Fact]
    public async Task ImportLocalDataPackFilesAsync_ValidatesCompatibilityAndOverwrite()
    {
        string compatibleZip = CreateZip("valid.zip", """{"pack":{"pack_format":48,"description":"ok"}}""");
        string outdatedZip = CreateZip("old.zip", """{"pack":{"pack_format":10,"description":"old"}}""");

        var dialogMock = CreateDialogMock();
        dialogMock.Setup(d => d.ShowDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                DialogType.Warning,
                It.IsAny<bool>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()))
            .ReturnsAsync(DialogResult.No);

        var vm = CreateVm(dialogService: dialogMock.Object);
        await vm.ImportLocalDataPackFilesAsync(new[] { compatibleZip, outdatedZip });

        // Compatible pack imported without warning; outdated pack declined and skipped.
        var imported = Assert.Single(vm.DataPacks);
        Assert.Equal("valid.zip", imported.FileName);
        Assert.False(imported.ShowIncompatibleBadge);

        // Now test installed incompatibility detection when an outdated pack is on disk.
        File.Copy(outdatedZip, Path.Combine(WorldDir, "datapacks", "old.zip"));
        await vm.LoadDataPacksAsync();
        var oldItem = Assert.Single(vm.DataPacks, p => p.FileName == "old.zip");
        Assert.True(oldItem.ShowIncompatibleBadge);
        Assert.Contains("Version Incompatible", oldItem.IncompatibleToolTip);
    }

    [Fact]
    public async Task ImportLocalDataPackFilesAsync_DetectsInnerMetadataDuplicateAcrossFilenamesAndShowsInnerDependencies()
    {
        string existingDisabled = CreateZipWithEntries(
            Path.Combine(WorldDir, "datapacks.disabled"),
            "cool-pack-1.20.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":48},"id":"cool_pack_id"}"""),
            ("data/coolns/function/a.mcfunction", "say old"));

        Assert.True(File.Exists(existingDisabled));

        string newUpload = CreateZipWithEntries(
            _serverDir,
            "renamed-cool-pack-1.21.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":48},"id":"cool_pack_id","dependencies":[{"id":"shared_core_dp"}]}"""),
            ("data/coolns/function/a.mcfunction", "say new"));

        var dialogMock = CreateDialogMock();
        dialogMock.Setup(d => d.ShowDialogAsync(
                "Data Pack Already Exists",
                It.Is<string>(msg => msg.Contains("cool-pack-1.20.zip", StringComparison.OrdinalIgnoreCase)),
                DialogType.Warning,
                It.IsAny<bool>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()))
            .ReturnsAsync(DialogResult.Yes);

        var vm = CreateVm(dialogService: dialogMock.Object);
        await vm.ImportLocalDataPackFilesAsync(new[] { newUpload });

        Assert.False(File.Exists(existingDisabled));
        var installed = Assert.Single(vm.DataPacks);
        Assert.Equal("renamed-cool-pack-1.21.zip", installed.FileName);
        dialogMock.Verify(d => d.ShowMessage(
            "Data Pack Dependencies",
            It.Is<string>(msg => msg.Contains("[Required] shared_core_dp", StringComparison.OrdinalIgnoreCase)),
            DialogType.Information), Times.Once);
    }

    [Fact]
    public async Task ImportLocalDataPackFilesAsync_MultipleFiles_ReportsPerFileProgressAndFinalizes()
    {
        string pack1 = CreateZip("pack-one.zip", """{"pack":{"pack_format":48,"description":"one"}}""");
        string pack2 = CreateZip("pack-two.zip", """{"pack":{"pack_format":48,"description":"two"}}""");

        var updates = new List<ProgressDialogUpdate>();
        var dialogMock = CreateDialogMock(updates);
        var vm = CreateVm(dialogService: dialogMock.Object);

        await vm.ImportLocalDataPackFilesAsync(new[] { pack1, pack2 });

        Assert.Equal(2, vm.DataPacks.Count);
        dialogMock.Verify(d => d.ShowProgressDialogAsync(
            "Importing Data Packs",
            "Preparing to import data packs...",
            It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()), Times.Once);

        Assert.Contains(updates, u => u.Message?.Contains("(1/2)", StringComparison.Ordinal) == true && u.Message.Contains("pack-one.zip", StringComparison.Ordinal));
        Assert.Contains(updates, u => u.Message?.Contains("(2/2)", StringComparison.Ordinal) == true && u.Message.Contains("pack-two.zip", StringComparison.Ordinal));
        Assert.Contains(updates, u => Math.Abs(u.Percentage - 100.0) < 0.01 && u.Message?.Contains("Finalizing", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task ToggleCommand_UpdatesSingleDataPackInPlace_WithoutClearingSiblingItems()
    {
        await File.WriteAllBytesAsync(Path.Combine(WorldDir, "datapacks", "alpha.zip"), new byte[64]);
        await File.WriteAllBytesAsync(Path.Combine(WorldDir, "datapacks", "beta.zip"), new byte[64]);

        var vm = CreateVm();
        await vm.LoadDataPacksAsync();
        Assert.Equal(2, vm.DataPacks.Count);

        var alpha = vm.DataPacks[0];
        var beta = vm.DataPacks[1];
        Assert.True(alpha.IsEnabled);
        Assert.True(beta.IsEnabled);

        var collectionChanges = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        vm.DataPacks.CollectionChanged += (_, e) => collectionChanges.Add(e.Action);

        // Disable alpha -> should mutate only alpha in place with zero collection resets.
        alpha.ToggleCommand!.Execute(null);
        Assert.Empty(collectionChanges);
        Assert.Same(alpha, vm.DataPacks[0]);
        Assert.Same(beta, vm.DataPacks[1]);
        Assert.False(alpha.IsEnabled);
        Assert.True(beta.IsEnabled);
        Assert.True(File.Exists(Path.Combine(WorldDir, "datapacks.disabled", "alpha.zip")));
        Assert.Equal(Path.Combine(WorldDir, "datapacks.disabled", "alpha.zip"), alpha.Entry.Path);

        // Toggle alpha a second time -> must read updated Entry rather than stale captured closure.
        alpha.ToggleCommand!.Execute(null);
        Assert.Empty(collectionChanges);
        Assert.True(alpha.IsEnabled);
        Assert.True(File.Exists(Path.Combine(WorldDir, "datapacks", "alpha.zip")));
        Assert.Equal(Path.Combine(WorldDir, "datapacks", "alpha.zip"), alpha.Entry.Path);
    }

    [Fact]
    public async Task ToggleCommand_WhenServerRunning_ReNotifiesIsEnabledToSnapToggleBack()
    {
        await File.WriteAllBytesAsync(Path.Combine(WorldDir, "datapacks", "alpha.zip"), new byte[64]);
        bool running = false;
        var dialogMock = new Mock<IDialogService>();
        var vm = CreateVm(() => running, dialogMock.Object);
        await vm.LoadDataPacksAsync();

        var alpha = Assert.Single(vm.DataPacks);
        var raisedProps = new List<string?>();
        alpha.PropertyChanged += (_, e) => raisedProps.Add(e.PropertyName);

        running = true;
        alpha.ToggleCommand!.Execute(null);

        Assert.True(alpha.IsEnabled);
        Assert.Contains(nameof(DataPackItemViewModel.IsEnabled), raisedProps);
        dialogMock.Verify(d => d.ShowMessage(It.IsAny<string>(), It.IsAny<string>(), DialogType.Error), Times.Once);
    }

    [Fact]
    public async Task LoadDataPacksAsync_DoesNotCheckUpdatesPassivelyOnLoad()
    {
        CreateZipIn(Path.Combine(WorldDir, "datapacks"), "alpha.zip", """{"pack":{"pack_format":48,"description":"ok"}}""");
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(_serverDir, "Modrinth", "p-alpha", "v1", "alpha.zip", "Alpha", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");

        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns("Modrinth");

        var vm = CreateVm(providers: new[] { providerMock.Object });
        await vm.LoadDataPacksAsync();

        providerMock.Verify(p => p.GetLatestVersionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()), Times.Never);
    }

    [Fact]
    public async Task CheckSingleDataPackUpdateAsync_PromptsAndInstallsUpdateViaCheckDialogFlow()
    {
        CreateZipIn(Path.Combine(WorldDir, "datapacks"), "alpha.zip", """{"pack":{"pack_format":48,"description":"v1"}}""");
        string newSource = CreateZip("alpha-v2-src.zip", """{"pack":{"pack_format":48,"description":"v2"}}""");
        byte[] newBytes = await File.ReadAllBytesAsync(newSource);

        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(_serverDir, "Modrinth", "p-alpha", "v1", "alpha.zip", "Alpha", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");

        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns("Modrinth");
        providerMock.Setup(p => p.GetLatestVersionAsync("p-alpha", "1.21.1", It.IsAny<IReadOnlyList<string>>()))
            .ReturnsAsync(new MarketplaceVersion
            {
                Id = "v2",
                Name = "2.0.0",
                VersionNumber = "2.0.0",
                ProjectId = "p-alpha",
                ProjectTitle = "Alpha",
                FileName = "alpha-2.0.0.zip",
                DownloadUrl = "https://cdn.modrinth.com/data/p-alpha/versions/v2/alpha-2.0.0.zip"
            });

        var dialogMock = CreateDialogMock();
        dialogMock.Setup(d => d.ShowDialogAsync(
                "Update Available",
                It.Is<string>(m => m.Contains("Installed: 1.0.0") && m.Contains("Latest: 2.0.0")),
                DialogType.Question,
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(DialogResult.Yes);

        var vm = CreateVm(
            dialogService: dialogMock.Object,
            providers: new[] { providerMock.Object },
            downloadHandler: new StubBytesHttpHandler(newBytes));

        await vm.LoadDataPacksAsync();
        var item = Assert.Single(vm.DataPacks);

        bool ranCheckDialog = false;
        vm.CustomUpdateCheckDialogRunner = async rows =>
        {
            ranCheckDialog = true;
            var row = Assert.Single(rows);
            bool found = await row.CheckAction();
            return new UpdateCheckDialogOutcome(ProceedToUpdate: found, UpdatesFound: found, IsCancelled: false);
        };

        await vm.CheckSingleDataPackUpdateAsync(item);

        Assert.True(ranCheckDialog);
        Assert.False(File.Exists(Path.Combine(WorldDir, "datapacks", "alpha.zip")));
        Assert.True(File.Exists(Path.Combine(WorldDir, "datapacks", "alpha-2.0.0.zip")));
        dialogMock.Verify(d => d.ShowMessage("Update Installed", It.IsAny<string>(), DialogType.Information), Times.Once);
    }

    [Fact]
    public async Task UpdateAllDataPacksAsync_ChecksEnabledTrackedPacksAndAppliesBatchDialog()
    {
        CreateZipIn(Path.Combine(WorldDir, "datapacks"), "tracked.zip", """{"pack":{"pack_format":48,"description":"v1"}}""");
        CreateZipIn(Path.Combine(WorldDir, "datapacks"), "manual.zip", """{"pack":{"pack_format":48,"description":"manual"}}""");
        CreateZipIn(Path.Combine(WorldDir, "datapacks.disabled"), "disabled.zip", """{"pack":{"pack_format":48,"description":"off"}}""");

        string newSource = CreateZip("tracked-v2-src.zip", """{"pack":{"pack_format":48,"description":"v2"}}""");
        byte[] newBytes = await File.ReadAllBytesAsync(newSource);

        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        await manifest.RegisterInstallAsync(_serverDir, "CurseForge", "cf-1", "v1", "tracked.zip", "Tracked CF", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");
        await manifest.RegisterInstallAsync(_serverDir, "Modrinth", "mr-off", "v1", "disabled.zip", "Disabled MR", null, null, minecraftVersion: "1.21.1", versionName: "1.0.0");

        var cfMock = new Mock<IAddonProvider>();
        cfMock.SetupGet(p => p.Name).Returns("CurseForge");
        cfMock.Setup(p => p.GetLatestVersionAsync("cf-1", "1.21.1", It.IsAny<IReadOnlyList<string>>()))
            .ReturnsAsync(new MarketplaceVersion
            {
                Id = "v2",
                Name = "2.1.0",
                VersionNumber = "2.1.0",
                ProjectId = "cf-1",
                ProjectTitle = "Tracked CF",
                FileName = "tracked-2.1.0.zip",
                DownloadUrl = "https://mediafilez.forgecdn.net/files/1/2/tracked-2.1.0.zip"
            });

        var vm = CreateVm(
            providers: new[] { cfMock.Object },
            downloadHandler: new StubBytesHttpHandler(newBytes));

        await vm.LoadDataPacksAsync();
        Assert.True(vm.UpdateAllDataPacksCommand.CanExecute(null));

        IReadOnlyList<AddonUpdateRowViewModel>? shownBatchRows = null;
        vm.CustomBatchUpdateDialogRunner = async (rows, installAction) =>
        {
            shownBatchRows = rows;
            foreach (var r in rows)
            {
                await installAction(r, new Progress<DownloadProgress>(), CancellationToken.None);
            }
            return true;
        };

        await vm.UpdateAllDataPacksAsync();

        Assert.NotNull(shownBatchRows);
        var batchRow = Assert.Single(shownBatchRows!);
        Assert.Equal("Tracked CF", batchRow.DisplayName);
        Assert.Equal("1.0.0", batchRow.InstalledVersion);
        Assert.Equal("2.1.0", batchRow.LatestVersion);
        Assert.Equal("CurseForge", batchRow.Provider);
        Assert.True(File.Exists(Path.Combine(WorldDir, "datapacks", "tracked-2.1.0.zip")));
        Assert.False(File.Exists(Path.Combine(WorldDir, "datapacks", "tracked.zip")));
    }

    [Fact]
    public void AutoUpdateDataPacks_WhenToggled_MarksSettingsDirty()
    {
        bool dirty = false;
        var vm = CreateVm(markDirty: () => dirty = true);
        vm.AutoUpdateDataPacks = true;
        Assert.True(dirty);
        Assert.True(vm.AutoUpdateDataPacks);
    }

    [Fact]
    public async Task ResourcePack_ToggleUpdateDeleteAndRequireProperty_WorkCleanly()
    {
        var synced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool running = false;
        var providerMock = new Mock<IAddonProvider>();
        providerMock.SetupGet(p => p.Name).Returns("Modrinth");
        providerMock.Setup(p => p.GetLatestVersionAsync("rp-1", "1.21.1", It.IsAny<IReadOnlyList<string>>()))
            .ReturnsAsync(new MarketplaceVersion
            {
                Id = "v2",
                Name = "2.0.0",
                VersionNumber = "2.0.0",
                ProjectId = "rp-1",
                ProjectTitle = "Nice Pack",
                FileName = "nice-2.0.zip",
                DownloadUrl = "https://cdn.modrinth.com/data/rp-1/versions/v2/nice-2.0.zip",
                Sha1Hash = "sha-v2"
            });

        var dialogMock = CreateDialogMock();
        dialogMock.Setup(d => d.ShowDialogAsync(
                "Update Available",
                It.Is<string>(m => m.Contains("Installed: 1.0.0") && m.Contains("Latest: 2.0.0")),
                DialogType.Question,
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(DialogResult.Yes);
        dialogMock.Setup(d => d.ShowDialogAsync(
                "Confirm Delete",
                It.IsAny<string>(),
                DialogType.Warning,
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(DialogResult.Yes);

        bool dirty = false;
        var vm = CreateVm(
            isRunningCheck: () => running,
            dialogService: dialogMock.Object,
            providers: new[] { providerMock.Object },
            markDirty: () => dirty = true,
            syncProp: (k, v) => synced[k] = v);

        // RequireResourcePack updates server.properties + synced property
        vm.RequireResourcePack = true;
        Assert.Equal("true", synced["require-resource-pack"]);
        Assert.Equal("true", ServerPropertiesParser.Read(Path.Combine(_serverDir, "server.properties"))["require-resource-pack"]);

        // AutoUpdateResourcePack marks dirty
        vm.AutoUpdateResourcePack = true;
        Assert.True(dirty);

        await vm.ApplyResourcePackSelectionAsync(new ResourcePackSelection(
            DownloadUrl: "https://cdn.modrinth.com/data/rp-1/versions/v1/nice-1.0.zip",
            Sha1Hash: "sha-v1",
            FileName: "nice-1.0.zip",
            DisplayName: "Nice Pack",
            Provider: "Modrinth",
            ProjectId: "rp-1",
            VersionId: "v1",
            VersionName: "1.0.0",
            MinecraftVersion: "1.21.1"));

        Assert.True(vm.HasResourcePack);
        Assert.True(vm.IsResourcePackEnabled);
        Assert.False(vm.IsResourcePackDisabled);

        // Disable keeps card visible as disabled and clears server.properties
        await vm.ToggleResourcePackAsync();
        Assert.True(vm.HasResourcePack);
        Assert.False(vm.IsResourcePackEnabled);
        Assert.True(vm.IsResourcePackDisabled);
        Assert.Equal("", synced["resource-pack"]);
        Assert.False(vm.CheckResourcePackUpdateCommand.CanExecute(null));

        // Re-enable restores URL + enables check for updates
        await vm.ToggleResourcePackAsync();
        Assert.True(vm.IsResourcePackEnabled);
        Assert.Equal("https://cdn.modrinth.com/data/rp-1/versions/v1/nice-1.0.zip", synced["resource-pack"]);
        Assert.True(vm.CheckResourcePackUpdateCommand.CanExecute(null));

        // Running server blocks toggle and re-notifies IsResourcePackEnabled
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        running = true;
        await vm.ToggleResourcePackAsync();
        Assert.True(vm.IsResourcePackEnabled);
        Assert.Contains(nameof(SettingsWorldVM.IsResourcePackEnabled), raised);

        // Check for updates & apply
        running = false;
        vm.CustomUpdateCheckDialogRunner = async rows =>
        {
            var row = Assert.Single(rows);
            bool found = await row.CheckAction();
            return new UpdateCheckDialogOutcome(ProceedToUpdate: found, UpdatesFound: found, IsCancelled: false);
        };

        await vm.CheckResourcePackUpdateAsync();
        Assert.Equal("https://cdn.modrinth.com/data/rp-1/versions/v2/nice-2.0.zip", synced["resource-pack"]);
        Assert.Equal("sha-v2", synced["resource-pack-sha1"]);
        Assert.Equal("2.0.0", vm.ResourcePackVersion);

        // Delete removes pack completely
        await vm.DeleteResourcePackAsync();
        Assert.False(vm.HasResourcePack);
        Assert.Equal("", synced["resource-pack"]);
    }

    [Fact]
    public async Task ImportLocalResourcePackFileAsync_HandlesModrinthMatchReplaceWrongTypeAndUnmatched()
    {
        string rpZip = CreateZipWithEntries(
            _serverDir,
            "local-rp.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":34,"description":"RP"}}"""),
            ("assets/minecraft/textures/block/stone.png", "img"));

        string dpZip = CreateZipWithEntries(
            _serverDir,
            "actually-dp.zip",
            ("pack.mcmeta", """{"pack":{"pack_format":48,"description":"DP"}}"""),
            ("data/test/function/foo.mcfunction", "say hi"));

        string sha1;
        using (var sha = System.Security.Cryptography.SHA1.Create())
        {
            sha1 = Convert.ToHexString(sha.ComputeHash(await File.ReadAllBytesAsync(rpZip))).ToLowerInvariant();
        }

        var synced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dialogMock = CreateDialogMock();
        dialogMock.Setup(d => d.ShowDialogAsync(
                "Replace Resource Pack?",
                It.IsAny<string>(),
                DialogType.Warning,
                It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()))
            .ReturnsAsync(DialogResult.Yes);

        var matchedModrinth = new ModrinthService(new HttpClient(new StubLocalRpModrinthHandler(sha1)));
        var vm = CreateVm(dialogService: dialogMock.Object, syncProp: (k, v) => synced[k] = v);

        // 1. Modrinth-matched local resource pack configures server.properties + metadata
        await vm.ImportLocalResourcePackFileAsync(rpZip, matchedModrinth);
        Assert.True(vm.HasResourcePack);
        Assert.Equal("Matched Local RP", vm.ResourcePackTitle);
        Assert.Equal("1.0.0", vm.ResourcePackVersion);
        Assert.Equal($"https://cdn.modrinth.com/data/rp-local/versions/v1/local-rp.zip", synced["resource-pack"]);
        dialogMock.Verify(d => d.ShowMessage("Resource Pack Matched", It.IsAny<string>(), DialogType.Information), Times.Once);

        // 2. Second import prompts Replace Resource Pack?
        await vm.ImportLocalResourcePackFileAsync(rpZip, matchedModrinth);
        dialogMock.Verify(d => d.ShowDialogAsync("Replace Resource Pack?", It.IsAny<string>(), DialogType.Warning,
            It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<string?>()), Times.Once);

        // 3. Importing a Data Pack (.zip with data/ and no assets/) warns Wrong Pack Type
        await vm.ImportLocalResourcePackFileAsync(dpZip, matchedModrinth);
        dialogMock.Verify(d => d.ShowMessage("Wrong Pack Type", It.IsAny<string>(), DialogType.Warning), Times.Once);

        // 4. Unmatched local .zip warns Could Not Identify on Modrinth without wiping configured pack
        var emptyModrinth = new ModrinthService(new HttpClient(new StubLocalRpModrinthHandler(null)));
        await vm.ImportLocalResourcePackFileAsync(rpZip, emptyModrinth);
        dialogMock.Verify(d => d.ShowMessage("Could Not Identify on Modrinth", It.IsAny<string>(), DialogType.Information), Times.Once);
    }

    private sealed class StubLocalRpModrinthHandler(string? sha1ToMatch) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri?.AbsoluteUri ?? "";
            if (url.Contains("version_files", StringComparison.OrdinalIgnoreCase))
            {
                string json = string.IsNullOrEmpty(sha1ToMatch)
                    ? "{}"
                    : $$"""
                      {
                        "{{sha1ToMatch}}": {
                          "id": "v1",
                          "project_id": "rp-local",
                          "name": "1.0.0",
                          "version_number": "1.0.0",
                          "game_versions": ["1.21.1"],
                          "files": [
                            {
                              "url": "https://cdn.modrinth.com/data/rp-local/versions/v1/local-rp.zip",
                              "filename": "local-rp.zip",
                              "primary": true,
                              "hashes": { "sha1": "{{sha1ToMatch}}" }
                            }
                          ]
                        }
                      }
                      """;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
                });
            }

            if (url.Contains("/project/rp-local", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"rp-local","title":"Matched Local RP","slug":"matched-local-rp"}""", System.Text.Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    private string CreateZipIn(string dir, string name, string mcmetaJson) =>
        CreateZipWithEntries(dir, name, ("pack.mcmeta", mcmetaJson));

    private sealed class StubBytesHttpHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        }
    }

    private static Mock<IDialogService> CreateDialogMock(List<ProgressDialogUpdate>? capturedUpdates = null)
    {
        var dialogMock = new Mock<IDialogService>();
        dialogMock.Setup(d => d.ShowProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()))
            .Returns<string, string, Func<IProgress<ProgressDialogUpdate>, Task>>(async (_, _, action) =>
            {
                var progress = new ImmediateProgress(capturedUpdates);
                await action(progress);
            });
        return dialogMock;
    }

    private sealed class ImmediateProgress(List<ProgressDialogUpdate>? capturedUpdates) : IProgress<ProgressDialogUpdate>
    {
        public void Report(ProgressDialogUpdate value) => capturedUpdates?.Add(value);
    }

    private string CreateZip(string name, string mcmetaJson) =>
        CreateZipWithEntries(_serverDir, name, ("pack.mcmeta", mcmetaJson));

    private static string CreateZipWithEntries(string dir, string name, params (string EntryName, string Content)[] entries)
    {
        string path = Path.Combine(dir, name);
        using var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (entryName, content) in entries)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return path;
    }
}
