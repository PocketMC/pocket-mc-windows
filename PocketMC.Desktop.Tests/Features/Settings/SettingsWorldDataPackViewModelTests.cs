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

    private SettingsWorldVM CreateVm(Func<bool>? isRunningCheck = null, IDialogService? dialogService = null)
    {
        var metadata = new InstanceMetadata
        {
            Name = "Test",
            ServerType = "Paper",
            MinecraftVersion = "1.21.1"
        };
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(new Mock<IHttpClientFactory>().Object, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);
        var dataPacks = new DataPackInstallService(Array.Empty<IAddonProvider>(), installer, manifest);

        var services = new ServiceCollection()
            .AddSingleton(dataPacks)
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
            () => { });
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
