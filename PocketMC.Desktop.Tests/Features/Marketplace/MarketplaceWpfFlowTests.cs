using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Mods;
using PocketMC.Application.Services.Shell;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Instances.Services;
using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Mods;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Infrastructure;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Infrastructure.Mods;
using Xunit;

namespace PocketMC.Desktop.Tests.Features.Marketplace;

internal static class SharedWpfStaHost
{
    private static readonly Lazy<Dispatcher> DispatcherLazy = new(CreateStaDispatcher);

    private static Dispatcher CreateStaDispatcher()
    {
        var ready = new ManualResetEventSlim(false);
        Dispatcher? dispatcher = null;

        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

            if (System.Windows.Application.Current == null)
            {
                _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            }

            var resources = System.Windows.Application.Current!.Resources;
            if (!resources.Contains("BoolToVis"))
            {
                resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Dark });
                resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                resources["BoolToVis"] = new BooleanToVisibilityConverter();
            }

            ready.Set();
            Dispatcher.Run();
        });

        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    public static Task RunAsync(Func<Task> action)
    {
        var dispatcher = DispatcherLazy.Value;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }));
        return tcs.Task;
    }
}

public sealed class MarketplaceWpfFlowTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "pmc-wpf-flow-" + Guid.NewGuid().ToString("N"));

    public MarketplaceWpfFlowTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, true); } catch { }
    }

    private static async Task PumpUntilAsync(Func<bool> condition, int timeoutMs = 6000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeoutMs)
            {
                throw new TimeoutException("Timed out waiting for WPF UI condition.");
            }
            await Task.Delay(25);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    [Fact]
    public Task ProgressDialogWindow_ExecutesMultiStepImportProgressAndClosesCleanly() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            var closed = new TaskCompletionSource<bool>();
            var observedMessages = new List<string>();

            var dialog = new ProgressDialogWindow(
                "Importing Data Packs",
                "Preparing to import data packs...",
                async (progress, _) =>
                {
                    progress.Report(new ProgressDialogUpdate { Percentage = 0, Message = "Importing (1/2): pack-one.zip..." });
                    observedMessages.Add("1/2");
                    await Task.Delay(40);
                    progress.Report(new ProgressDialogUpdate { Percentage = 50, Message = "Importing (2/2): pack-two.zip..." });
                    observedMessages.Add("2/2");
                    await Task.Delay(40);
                    progress.Report(new ProgressDialogUpdate { Percentage = 100, Message = "Finalizing data pack import..." });
                    observedMessages.Add("100");
                },
                null)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };
            dialog.Closed += (_, _) => closed.TrySetResult(true);
            dialog.Show();

            await Task.WhenAny(closed.Task, Task.Delay(6000));
            Assert.True(closed.Task.IsCompletedSuccessfully, "ProgressDialogWindow should close after completing.");
            Assert.Null(dialog.Error);
            Assert.Equal(new[] { "1/2", "2/2", "100" }, observedMessages);
        });

    [Fact]
    public Task DependencyConfirmationWindow_ReservesScrollbarGutterAndConfirmsSelection() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            var deps = Enumerable.Range(1, 10)
                .Select(i => new ResolvedDependency
                {
                    ProjectId = $"dp-{i}",
                    ProjectTitle = $"Sample Pack {i}",
                    VersionName = $"1.0.{i}",
                    FileName = $"pack-{i}.zip",
                    SelectedLoader = "Data Pack",
                    MatchedMinecraftVersion = "1.21.1",
                    Provider = "Modrinth",
                    ProjectType = "datapack",
                    TargetLocation = "datapacks/",
                    DownloadUrl = $"https://example.test/pack-{i}.zip",
                    Type = i == 1 ? DependencyType.Required : DependencyType.Optional,
                    IsRoot = i == 1,
                    IsSelected = i <= 3,
                    IsCheckboxEnabled = i > 1
                })
                .ToList();

            var vm = new DependencyConfirmationViewModel(deps);
            var win = new DependencyConfirmationWindow(vm)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            var closed = false;
            win.Closed += (_, _) => closed = true;
            win.Show();
            win.UpdateLayout();

            ScrollViewer? sv = null;
            ItemsControl? itemsControl = null;
            await PumpUntilAsync(() =>
            {
                win.UpdateLayout();
                sv = FindVisualChild<ScrollViewer>(win);
                itemsControl = FindVisualChild<ItemsControl>(win);
                return sv != null && itemsControl != null && sv.ComputedVerticalScrollBarVisibility == Visibility.Visible;
            });

            Assert.NotNull(sv);
            Assert.NotNull(itemsControl);
            Assert.Equal(Visibility.Visible, sv!.ComputedVerticalScrollBarVisibility);
            Assert.Equal(14, itemsControl!.Margin.Right);

            deps[4].IsSelected = true;
            Assert.Equal(4, vm.SelectedCount);
            Assert.True(vm.CanInstall);

            vm.ConfirmCommand.Execute(null);
            await PumpUntilAsync(() => closed);
            Assert.True(vm.Result);
        });

    [Fact]
    public Task AddonInstallDialogWindow_ExecutesInstallActionUpdatesProgressAndCompletes() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            var rows = new[]
            {
                new AddonInstallRowViewModel
                {
                    ResolvedItem = new ResolvedDependency
                    {
                        ProjectId = "dp-1",
                        ProjectTitle = "Pack One",
                        FileName = "pack-one.zip"
                    }
                },
                new AddonInstallRowViewModel
                {
                    ResolvedItem = new ResolvedDependency
                    {
                        ProjectId = "mod-2",
                        ProjectTitle = "Waystones",
                        FileName = "waystones.jar"
                    }
                }
            };

            var completed = new TaskCompletionSource<bool>();
            var dialog = new AddonInstallDialogWindow
            {
                Title = "Installing Data Packs",
                CompletionItemLabel = "item(s)",
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };
            dialog.SetItems(rows);
            dialog.InstallAction = async (row, progress, _) =>
            {
                progress.Report(new DownloadProgress { BytesRead = 50, TotalBytes = 100 });
                await Task.Delay(30);
                progress.Report(new DownloadProgress { BytesRead = 100, TotalBytes = 100 });
            };
            dialog.OnAllInstallsCompleted = () => completed.TrySetResult(true);
            dialog.Show();

            await Task.WhenAny(completed.Task, Task.Delay(6000));
            Assert.True(completed.Task.IsCompletedSuccessfully, "AddonInstallDialogWindow did not finish within timeout.");
            Assert.True(dialog.AnyInstalled);
            Assert.Equal(2, dialog.InstalledCount);
            Assert.Equal(0, dialog.FailedCount);
            Assert.All(rows, r => Assert.Equal(100, r.ProgressValue));
            dialog.Close();
        });

    [Fact]
    public async Task SettingsWorldVM_BatchLocalImport_MarksCoImportedDependencyAsInstalledAndReportsProgress()
    {
        string serverDir = Path.Combine(_tempRoot, "srv-batch");
        string worldDir = Path.Combine(serverDir, "world");
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks.disabled"));
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=world\n");

        string packAPath = CreateZip(Path.Combine(_tempRoot, "pack-a.zip"), """{"pack":{"pack_format":48,"description":"Pack A"}}""");
        string packBPath = CreateZip(Path.Combine(_tempRoot, "pack-b.zip"), """{"pack":{"pack_format":48,"description":"Pack B"}}""");

        string shaA = ComputeSha1(packAPath);
        string shaB = ComputeSha1(packBPath);

        var httpClient = new HttpClient(new StubHandler(async request =>
        {
            string path = request.RequestUri?.AbsolutePath ?? "";
            if (path.EndsWith("/version_files", StringComparison.Ordinal))
            {
                string body = await request.Content!.ReadAsStringAsync();
                if (body.Contains(shaA, StringComparison.OrdinalIgnoreCase))
                {
                    return JsonResp($$"""
                    {
                      "{{shaA}}": {
                        "id": "ver-a",
                        "project_id": "proj-a",
                        "name": "Pack A 1.0",
                        "version_number": "1.0.0",
                        "loaders": ["datapack"],
                        "game_versions": ["1.21.1"],
                        "dependencies": [
                          { "project_id": "proj-b", "dependency_type": "required" }
                        ],
                        "files": [{ "url": "https://cdn.example/a.zip", "filename": "pack-a.zip", "primary": true, "hashes": { "sha1": "{{shaA}}" } }]
                      }
                    }
                    """);
                }
                if (body.Contains(shaB, StringComparison.OrdinalIgnoreCase))
                {
                    return JsonResp($$"""
                    {
                      "{{shaB}}": {
                        "id": "ver-b",
                        "project_id": "proj-b",
                        "name": "Pack B 1.0",
                        "version_number": "1.0.0",
                        "loaders": ["datapack"],
                        "game_versions": ["1.21.1"],
                        "dependencies": [],
                        "files": [{ "url": "https://cdn.example/b.zip", "filename": "pack-b.zip", "primary": true, "hashes": { "sha1": "{{shaB}}" } }]
                      }
                    }
                    """);
                }
            }
            if (path.EndsWith("/project/proj-a", StringComparison.Ordinal))
            {
                return JsonResp("""{"id":"proj-a","slug":"pack-a","title":"Pack A","project_type":"datapack"}""");
            }
            if (path.EndsWith("/project/proj-b", StringComparison.Ordinal) || path.EndsWith("/project/pack-b", StringComparison.Ordinal))
            {
                return JsonResp("""{"id":"proj-b","slug":"pack-b","title":"Pack B","project_type":"datapack"}""");
            }
            if (path.EndsWith("/project/proj-b/version", StringComparison.Ordinal) || path.EndsWith("/project/pack-b/version", StringComparison.Ordinal))
            {
                return JsonResp($$"""
                [
                  {
                    "id": "ver-b",
                    "project_id": "proj-b",
                    "name": "Pack B 1.0",
                    "version_number": "1.0.0",
                    "loaders": ["datapack"],
                    "game_versions": ["1.21.1"],
                    "dependencies": [],
                    "files": [{ "url": "https://cdn.example/b.zip", "filename": "pack-b.zip", "primary": true, "hashes": { "sha1": "{{shaB}}" } }]
                  }
                ]
                """);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var modrinth = new ModrinthService(httpClient);
        var dpManifest = new AddonManifestService(null, "datapack_manifest.json");
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(new Mock<IHttpClientFactory>().Object, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);
        var dataPacks = new DataPackInstallService(new IAddonProvider[] { modrinth }, installer, dpManifest);

        var services = new ServiceCollection()
            .AddSingleton(modrinth)
            .AddSingleton(dataPacks)
            .BuildServiceProvider();

        var updates = new List<ProgressDialogUpdate>();
        var dialogMock = new Mock<IDialogService>();
        dialogMock.Setup(d => d.ShowProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()))
            .Returns<string, string, Func<IProgress<ProgressDialogUpdate>, Task>>(async (_, _, act) =>
            {
                await act(new ProgressCapture(updates));
            });

        var appState = new ApplicationState();
        var pathService = new InstancePathService(appState);
        var registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);
        var instanceManager = new InstanceManager(registry, pathService, appState, new Mock<IAssetProvider>().Object, NullLogger<InstanceManager>.Instance, services);
        var configService = new ServerConfigurationService(instanceManager, new Mock<IGeyserDetector>().Object);
        var metadata = new InstanceMetadata { Name = "BatchTest", ServerType = "Paper", MinecraftVersion = "1.21.1" };

        var vm = new SettingsWorldVM(
            serverDir,
            new WorldManager(NullLogger<WorldManager>.Instance),
            configService,
            metadata,
            dialogMock.Object,
            new Mock<IAppDispatcher>().Object,
            new Mock<IAppNavigationService>().Object,
            services,
            "1.21.1",
            ServerSettingsProfile.FromMetadata(metadata, isGeyserInstalled: false),
            () => false,
            () => { });

        await vm.ImportLocalDataPackFilesAsync(new[] { packAPath, packBPath });

        Assert.Equal(2, vm.DataPacks.Count);
        Assert.Contains(updates, u => u.Message?.Contains("(1/2)", StringComparison.Ordinal) == true);
        Assert.Contains(updates, u => u.Message?.Contains("(2/2)", StringComparison.Ordinal) == true);
        Assert.Contains(updates, u => Math.Abs(u.Percentage - 100.0) < 0.01);
        dialogMock.Verify(d => d.ShowMessage(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DialogType>()), Times.Never);
    }

    [Fact]
    public Task SettingsWorldVM_LocalImportWithMissingDependency_DrivesRealConfirmationAndInstallWindows() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, "srv-wpf-dp");
            string worldDir = Path.Combine(serverDir, "world");
            Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
            Directory.CreateDirectory(Path.Combine(worldDir, "datapacks.disabled"));
            File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=world\n");

            string rootZipPath = CreateZip(Path.Combine(_tempRoot, "root-dp.zip"), """{"pack":{"pack_format":48,"description":"Root DP"}}""");
            string depZipPath = CreateZip(Path.Combine(_tempRoot, "dep-dp-source.zip"), """{"pack":{"pack_format":48,"description":"Dep DP"}}""");
            byte[] depBytes = await File.ReadAllBytesAsync(depZipPath);

            string shaRoot = ComputeSha1(rootZipPath);
            string shaDep = ComputeSha1(depZipPath);

            var handler = new StubHandler(async request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (path.EndsWith("/version_files", StringComparison.Ordinal))
                {
                    return JsonResp($$"""
                    {
                      "{{shaRoot}}": {
                        "id": "ver-root",
                        "project_id": "proj-root",
                        "name": "Root DP 1.0",
                        "version_number": "1.0.0",
                        "loaders": ["datapack"],
                        "game_versions": ["1.21.1"],
                        "dependencies": [{ "project_id": "proj-dep", "dependency_type": "required" }],
                        "files": [{ "url": "https://cdn.example/root-dp.zip", "filename": "root-dp.zip", "primary": true, "hashes": { "sha1": "{{shaRoot}}" } }]
                      }
                    }
                    """);
                }
                if (path.EndsWith("/project/proj-root", StringComparison.Ordinal))
                {
                    return JsonResp("""{"id":"proj-root","slug":"root-dp","title":"Root DP","project_type":"datapack"}""");
                }
                if (path.EndsWith("/project/proj-dep", StringComparison.Ordinal) || path.EndsWith("/project/dep-dp", StringComparison.Ordinal))
                {
                    return JsonResp("""{"id":"proj-dep","slug":"dep-dp","title":"Dep DP","project_type":"datapack"}""");
                }
                if (path.EndsWith("/project/proj-dep/version", StringComparison.Ordinal) || path.EndsWith("/project/dep-dp/version", StringComparison.Ordinal))
                {
                    return JsonResp($$"""
                    [
                      {
                        "id": "ver-dep",
                        "project_id": "proj-dep",
                        "name": "Dep DP 1.0",
                        "version_number": "1.0.0",
                        "loaders": ["datapack"],
                        "game_versions": ["1.21.1"],
                        "dependencies": [],
                        "files": [{ "url": "https://cdn.example/dep-dp.zip", "filename": "dep-dp.zip", "primary": true, "hashes": { "sha1": "{{shaDep}}" } }]
                      }
                    ]
                    """);
                }
                if (path.EndsWith("/dep-dp.zip", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(depBytes) };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var httpFactory = new Mock<IHttpClientFactory>();
            httpFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));

            var modrinth = new ModrinthService(new HttpClient(handler, disposeHandler: false));
            var dpManifest = new AddonManifestService(null, "datapack_manifest.json");
            var downloader = new DownloaderService(httpFactory.Object, NullLogger<DownloaderService>.Instance);
            var installer = new MarketplaceFileInstaller(downloader, NullLogger<MarketplaceFileInstaller>.Instance);
            var dataPacks = new DataPackInstallService(new IAddonProvider[] { modrinth }, installer, dpManifest);
            var services = new ServiceCollection().AddSingleton(modrinth).AddSingleton(dataPacks).BuildServiceProvider();

            var updates = new List<ProgressDialogUpdate>();
            var dialogMock = new Mock<IDialogService>();
            dialogMock.Setup(d => d.ShowProgressDialogAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()))
                .Returns<string, string, Func<IProgress<ProgressDialogUpdate>, Task>>(async (title, msg, act) =>
                {
                    var progressWin = new ProgressDialogWindow(title, msg, async (prog, _) =>
                    {
                        await act(new ForwardingProgress(prog, updates));
                    }, null)
                    {
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000
                    };
                    progressWin.ShowDialog();
                    if (progressWin.Error != null) throw progressWin.Error;
                });

            var appState = new ApplicationState();
            var pathService = new InstancePathService(appState);
            var registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);
            var instanceManager = new InstanceManager(registry, pathService, appState, new Mock<IAssetProvider>().Object, NullLogger<InstanceManager>.Instance, services);
            var configService = new ServerConfigurationService(instanceManager, new Mock<IGeyserDetector>().Object);
            var metadata = new InstanceMetadata { Name = "WpfDpTest", ServerType = "Paper", MinecraftVersion = "1.21.1" };
            var wpfDispatcher = new WpfDispatcherAdapter();

            var vm = new SettingsWorldVM(
                serverDir,
                new WorldManager(NullLogger<WorldManager>.Instance),
                configService,
                metadata,
                dialogMock.Object,
                wpfDispatcher,
                new Mock<IAppNavigationService>().Object,
                services,
                "1.21.1",
                ServerSettingsProfile.FromMetadata(metadata, isGeyserInstalled: false),
                () => false,
                () => { });

            bool sawConfirmationWindow = false;
            bool sawInstallDialog = false;
            using var watcher = StartModalDialogAutomation(
                onConfirmation: cw =>
                {
                    sawConfirmationWindow = true;
                    cw.WindowState = WindowState.Minimized;
                    var confVm = (DependencyConfirmationViewModel)cw.DataContext;
                    Assert.Contains(confVm.Dependencies, d => d.ProjectTitle == "Dep DP" && d.IsSelected);
                    confVm.ConfirmCommand.Execute(null);
                },
                onInstall: iw =>
                {
                    sawInstallDialog = true;
                    iw.WindowState = WindowState.Minimized;
                    if (iw.InstalledCount >= 1 && !iw.IsActive)
                    {
                        // Wait until OnAllInstallsCompleted fires
                    }
                    if (iw.BtnCancel.Content?.ToString() == "Close")
                    {
                        iw.Close();
                    }
                });

            await vm.ImportLocalDataPackFilesAsync(new[] { rootZipPath });

            Assert.True(sawConfirmationWindow, "DependencyConfirmationWindow should appear for local data pack with Modrinth dependencies.");
            Assert.True(sawInstallDialog, "AddonInstallDialogWindow should run after confirming.");
            Assert.True(File.Exists(Path.Combine(worldDir, "datapacks", "root-dp.zip")));
            Assert.True(File.Exists(Path.Combine(worldDir, "datapacks", "dep-dp.zip")));
            Assert.Contains(updates, u => u.Message?.Contains("(1/1)", StringComparison.Ordinal) == true);
        });

    [Fact]
    public Task SettingsAddonsVM_LocalModImportWithMissingDependency_DrivesRealProgressConfirmationAndInstallWindows() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, "srv-wpf-mod");
            Directory.CreateDirectory(Path.Combine(serverDir, "mods"));

            string rootJarPath = CreateFabricJar(Path.Combine(_tempRoot, "root-mod.jar"), "rootmod", "Root Mod");
            string depJarPath = CreateFabricJar(Path.Combine(_tempRoot, "dep-lib-source.jar"), "deplib", "Dep Lib");
            byte[] depJarBytes = await File.ReadAllBytesAsync(depJarPath);

            string shaRoot = ComputeSha1(rootJarPath);
            string shaDep = ComputeSha1(depJarPath);

            var handler = new StubHandler(async request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (path.EndsWith("/version_files", StringComparison.Ordinal))
                {
                    return JsonResp($$"""
                    {
                      "{{shaRoot}}": {
                        "id": "ver-mod-root",
                        "project_id": "proj-mod-root",
                        "name": "Root Mod 1.0",
                        "version_number": "1.0.0",
                        "loaders": ["fabric"],
                        "game_versions": ["1.21.1"],
                        "dependencies": [{ "project_id": "proj-dep-lib", "dependency_type": "required" }],
                        "files": [{ "url": "https://cdn.example/root-mod.jar", "filename": "root-mod.jar", "primary": true, "hashes": { "sha1": "{{shaRoot}}" } }]
                      }
                    }
                    """);
                }
                if (path.EndsWith("/project/proj-mod-root", StringComparison.Ordinal))
                {
                    return JsonResp("""{"id":"proj-mod-root","slug":"root-mod","title":"Root Mod","project_type":"mod"}""");
                }
                if (path.EndsWith("/project/proj-dep-lib", StringComparison.Ordinal) || path.EndsWith("/project/dep-lib", StringComparison.Ordinal))
                {
                    return JsonResp("""{"id":"proj-dep-lib","slug":"dep-lib","title":"Dep Lib","project_type":"mod"}""");
                }
                if (path.EndsWith("/project/proj-dep-lib/version", StringComparison.Ordinal) || path.EndsWith("/project/dep-lib/version", StringComparison.Ordinal))
                {
                    return JsonResp($$"""
                    [
                      {
                        "id": "ver-dep-lib",
                        "project_id": "proj-dep-lib",
                        "name": "Dep Lib 1.0",
                        "version_number": "1.0.0",
                        "loaders": ["fabric"],
                        "game_versions": ["1.21.1"],
                        "dependencies": [],
                        "files": [{ "url": "https://cdn.example/dep-lib.jar", "filename": "dep-lib.jar", "primary": true, "hashes": { "sha1": "{{shaDep}}" } }]
                      }
                    ]
                    """);
                }
                if (path.EndsWith("/dep-lib.jar", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(depJarBytes) };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var httpFactory = new Mock<IHttpClientFactory>();
            httpFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));

            var modrinth = new ModrinthService(new HttpClient(handler, disposeHandler: false));
            var manifest = new AddonManifestService();
            var stateStore = new AddonStateStore();
            var downloader = new DownloaderService(httpFactory.Object, NullLogger<DownloaderService>.Instance);
            var installer = new MarketplaceFileInstaller(downloader, NullLogger<MarketplaceFileInstaller>.Instance);
            var resolver = new DependencyResolverService(manifest, NullLogger<DependencyResolverService>.Instance);
            var updateService = new AddonUpdateService(manifest, modrinth, null!, httpFactory.Object, downloader, installer);
            var lifecycle = new Mock<IServerLifecycleService>().Object;

            var sp = new ServiceCollection()
                .AddSingleton(modrinth)
                .AddSingleton<IAddonProvider>(modrinth)
                .AddSingleton(manifest)
                .AddSingleton(stateStore)
                .AddSingleton(installer)
                .AddSingleton(resolver)
                .AddSingleton(new BedrockAddonInstaller(NullLogger<BedrockAddonInstaller>.Instance))
                .AddSingleton(updateService)
                .AddSingleton(new AddonInventoryService(manifest, stateStore, lifecycle, NullLogger<AddonInventoryService>.Instance))
                .AddSingleton(new AddonToggleService(stateStore, lifecycle, NullLogger<AddonToggleService>.Instance, manifest))
                .AddSingleton(new AddonUpdateCheckService(manifest, updateService, NullLogger<AddonUpdateCheckService>.Instance))
                .AddSingleton(new PocketMC.Infrastructure.Configuration.SettingsManager(Path.Combine(_tempRoot, "settings.json")))
                .BuildServiceProvider();

            var updates = new List<ProgressDialogUpdate>();
            var dialogMock = new Mock<IDialogService>();
            dialogMock.Setup(d => d.OpenFilesDialogAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new[] { rootJarPath });
            dialogMock.Setup(d => d.ShowProgressDialogAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()))
                .Returns<string, string, Func<IProgress<ProgressDialogUpdate>, Task>>(async (title, msg, act) =>
                {
                    var progressWin = new ProgressDialogWindow(title, msg, async (prog, _) =>
                    {
                        await act(new ForwardingProgress(prog, updates));
                    }, null)
                    {
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -20000,
                        Top = -20000
                    };
                    progressWin.ShowDialog();
                    if (progressWin.Error != null) throw progressWin.Error;
                });

            var metadata = new InstanceMetadata { Name = "WpfModTest", ServerType = "Fabric", MinecraftVersion = "1.21.1" };
            var vm = new SettingsAddonsVM(
                metadata,
                serverDir,
                null!,
                dialogMock.Object,
                new Mock<IAppNavigationService>().Object,
                sp,
                () => false,
                () => { });

            bool sawConfirmationWindow = false;
            bool sawInstallDialog = false;
            using var watcher = StartModalDialogAutomation(
                onConfirmation: cw =>
                {
                    sawConfirmationWindow = true;
                    var confVm = (DependencyConfirmationViewModel)cw.DataContext;
                    Assert.Contains(confVm.Dependencies, d => d.ProjectTitle == "Dep Lib" && d.IsSelected);
                    confVm.ConfirmCommand.Execute(null);
                },
                onInstall: iw =>
                {
                    sawInstallDialog = true;
                    if (iw.BtnCancel.Content?.ToString() == "Close")
                    {
                        iw.Close();
                    }
                });

            var tcs = new TaskCompletionSource();
            vm.AddModCommand.Execute(null);
            await PumpUntilAsync(() => sawInstallDialog && File.Exists(Path.Combine(serverDir, "mods", "dep-lib.jar")) && (vm.Mods.Count >= 2), timeoutMs: 10000);

            Assert.True(sawConfirmationWindow, "DependencyConfirmationWindow should appear for local mod with Modrinth dependencies.");
            Assert.True(sawInstallDialog, "AddonInstallDialogWindow should run after confirming.");
            Assert.True(File.Exists(Path.Combine(serverDir, "mods", "root-mod.jar")));
            Assert.True(File.Exists(Path.Combine(serverDir, "mods", "dep-lib.jar")));
            Assert.Contains(updates, u => u.Message?.Contains("(1/1)", StringComparison.Ordinal) == true);
            _ = tcs;
        });

    [Fact]
    public Task SettingsWorldVM_TwoDataPacksWithSharedAndConflictingDeps_MergesSingleDialogPromotesRequiredAndFlagsConflict() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, "srv-race-dp");
            string worldDir = Path.Combine(serverDir, "world");
            Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
            Directory.CreateDirectory(Path.Combine(worldDir, "datapacks.disabled"));
            File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=world\n");

            string p1 = CreateZip(Path.Combine(_tempRoot, "pack1.zip"), """{"pack":{"pack_format":48,"description":"P1"}}""");
            string p2 = CreateZip(Path.Combine(_tempRoot, "pack2.zip"), """{"pack":{"pack_format":48,"description":"P2"}}""");
            string sha1 = ComputeSha1(p1);
            string sha2 = ComputeSha1(p2);

            var handler = new StubHandler(async request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (path.EndsWith("/version_files", StringComparison.Ordinal))
                {
                    string body = await request.Content!.ReadAsStringAsync();
                    if (body.Contains(sha1, StringComparison.OrdinalIgnoreCase))
                    {
                        return JsonResp($$"""
                        {
                          "{{sha1}}": {
                            "id": "v1", "project_id": "proj-1", "name": "P1", "version_number": "1.0",
                            "loaders": ["datapack"], "game_versions": ["1.21.1"],
                            "dependencies": [
                              { "project_id": "proj-shared", "dependency_type": "optional" },
                              { "project_id": "proj-2", "dependency_type": "incompatible" }
                            ],
                            "files": [{ "url": "https://cdn.example/p1.zip", "filename": "pack1.zip", "primary": true, "hashes": { "sha1": "{{sha1}}" } }]
                          }
                        }
                        """);
                    }
                    if (body.Contains(sha2, StringComparison.OrdinalIgnoreCase))
                    {
                        return JsonResp($$"""
                        {
                          "{{sha2}}": {
                            "id": "v2", "project_id": "proj-2", "name": "P2", "version_number": "1.0",
                            "loaders": ["datapack"], "game_versions": ["1.21.1"],
                            "dependencies": [
                              { "project_id": "proj-shared", "dependency_type": "required" }
                            ],
                            "files": [{ "url": "https://cdn.example/p2.zip", "filename": "pack2.zip", "primary": true, "hashes": { "sha1": "{{sha2}}" } }]
                          }
                        }
                        """);
                    }
                }
                if (path.EndsWith("/project/proj-1", StringComparison.Ordinal)) return JsonResp("""{"id":"proj-1","slug":"p1","title":"Pack 1","project_type":"datapack"}""");
                if (path.EndsWith("/project/proj-2", StringComparison.Ordinal)) return JsonResp("""{"id":"proj-2","slug":"p2","title":"Pack 2","project_type":"datapack"}""");
                if (path.EndsWith("/project/proj-shared", StringComparison.Ordinal) || path.EndsWith("/project/shared", StringComparison.Ordinal))
                    return JsonResp("""{"id":"proj-shared","slug":"shared","title":"Shared Lib","project_type":"datapack"}""");
                if (path.EndsWith("/project/proj-shared/version", StringComparison.Ordinal) || path.EndsWith("/project/shared/version", StringComparison.Ordinal))
                    return JsonResp("""[{"id":"v-s","project_id":"proj-shared","name":"Shared 1.0","version_number":"1.0","loaders":["datapack"],"game_versions":["1.21.1"],"dependencies":[],"files":[{"url":"https://cdn.example/shared.zip","filename":"shared.zip","primary":true}]}]""");
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var modrinth = new ModrinthService(new HttpClient(handler, disposeHandler: false));
            var dpManifest = new AddonManifestService(null, "datapack_manifest.json");
            var installer = new MarketplaceFileInstaller(new DownloaderService(new Mock<IHttpClientFactory>().Object, NullLogger<DownloaderService>.Instance), NullLogger<MarketplaceFileInstaller>.Instance);
            var dataPacks = new DataPackInstallService(new IAddonProvider[] { modrinth }, installer, dpManifest);
            var services = new ServiceCollection().AddSingleton(modrinth).AddSingleton(dataPacks).BuildServiceProvider();

            var dialogMock = new Mock<IDialogService>();
            dialogMock.Setup(d => d.ShowProgressDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()))
                .Returns<string, string, Func<IProgress<ProgressDialogUpdate>, Task>>((_, _, act) => act(new Progress<ProgressDialogUpdate>()));

            var appState = new ApplicationState();
            var pathService = new InstancePathService(appState);
            var registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);
            var instanceManager = new InstanceManager(registry, pathService, appState, new Mock<IAssetProvider>().Object, NullLogger<InstanceManager>.Instance, services);
            var configService = new ServerConfigurationService(instanceManager, new Mock<IGeyserDetector>().Object);
            var metadata = new InstanceMetadata { Name = "RaceTest", ServerType = "Paper", MinecraftVersion = "1.21.1" };

            var vm = new SettingsWorldVM(
                serverDir, new WorldManager(NullLogger<WorldManager>.Instance), configService, metadata,
                dialogMock.Object, new WpfDispatcherAdapter(), new Mock<IAppNavigationService>().Object, services,
                "1.21.1", ServerSettingsProfile.FromMetadata(metadata, isGeyserInstalled: false), () => false, () => { });

            int confirmationWindowOpenCount = 0;
            DependencyConfirmationViewModel? capturedVm = null;
            using var watcher = StartModalDialogAutomation(
                onConfirmation: cw =>
                {
                    confirmationWindowOpenCount++;
                    capturedVm = (DependencyConfirmationViewModel)cw.DataContext;
                    cw.Close();
                },
                onInstall: _ => { });

            await vm.ImportLocalDataPackFilesAsync(new[] { p1, p2 });

            Assert.Equal(1, confirmationWindowOpenCount);
            Assert.NotNull(capturedVm);
            var shared = Assert.Single(capturedVm!.Dependencies, d => d.ProjectId == "proj-shared");
            Assert.Equal(DependencyType.Required, shared.Type);
            Assert.True(shared.IsSelected);

            var conflict = Assert.Single(capturedVm.Dependencies, d => d.ProjectId == "proj-2");
            Assert.Equal(DependencyType.Incompatible, conflict.Type);
            Assert.True(capturedVm.HasIncompatible);
            Assert.False(capturedVm.CanInstall);
        });

    [Fact]
    public async Task SettingsWorldVM_ConcurrentLoadDataPacks_CancelsStaleLoadWithoutOverwritingLatest()
    {
        string serverDir = Path.Combine(_tempRoot, "srv-concurrent-load");
        string worldDir = Path.Combine(serverDir, "world");
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
        Directory.CreateDirectory(Path.Combine(worldDir, "datapacks.disabled"));
        File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=world\n");

        string p1 = CreateZip(Path.Combine(worldDir, "datapacks", "first.zip"), """{"pack":{"pack_format":48,"description":"First"}}""");
        string sha1 = ComputeSha1(p1);
        var firstLookupStarted = new TaskCompletionSource();
        var releaseFirstLookup = new TaskCompletionSource();
        int callCount = 0;

        var handler = new StubHandler(async request =>
        {
            string path = request.RequestUri?.AbsolutePath ?? "";
            if (path.EndsWith("/version_files", StringComparison.Ordinal))
            {
                int call = Interlocked.Increment(ref callCount);
                if (call == 1)
                {
                    firstLookupStarted.TrySetResult();
                    await releaseFirstLookup.Task;
                }
                return JsonResp("{}");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var modrinth = new ModrinthService(new HttpClient(handler, disposeHandler: false));
        var dpManifest = new AddonManifestService(null, "datapack_manifest.json");
        var installer = new MarketplaceFileInstaller(new DownloaderService(new Mock<IHttpClientFactory>().Object, NullLogger<DownloaderService>.Instance), NullLogger<MarketplaceFileInstaller>.Instance);
        var dataPacks = new DataPackInstallService(new IAddonProvider[] { modrinth }, installer, dpManifest);
        var services = new ServiceCollection().AddSingleton(modrinth).AddSingleton(dataPacks).BuildServiceProvider();

        var appState = new ApplicationState();
        var pathService = new InstancePathService(appState);
        var registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);
        var instanceManager = new InstanceManager(registry, pathService, appState, new Mock<IAssetProvider>().Object, NullLogger<InstanceManager>.Instance, services);
        var configService = new ServerConfigurationService(instanceManager, new Mock<IGeyserDetector>().Object);
        var metadata = new InstanceMetadata { Name = "ConcurrentLoadTest", ServerType = "Paper", MinecraftVersion = "1.21.1" };

        var vm = new SettingsWorldVM(
            serverDir, new WorldManager(NullLogger<WorldManager>.Instance), configService, metadata,
            new Mock<IDialogService>().Object, new Mock<IAppDispatcher>().Object, new Mock<IAppNavigationService>().Object, services,
            "1.21.1", ServerSettingsProfile.FromMetadata(metadata, isGeyserInstalled: false), () => false, () => { });

        Task load1 = vm.LoadDataPacksAsync();
        await firstLookupStarted.Task;

        // Drop a second pack and trigger a newer load while load1 is still in-flight
        CreateZip(Path.Combine(worldDir, "datapacks", "second.zip"), """{"pack":{"pack_format":48,"description":"Second"}}""");
        Task load2 = vm.LoadDataPacksAsync();
        releaseFirstLookup.TrySetResult();

        await Task.WhenAll(load1, load2);
        Assert.Equal(2, vm.DataPacks.Count);
        Assert.Contains(vm.DataPacks, d => d.FileName == "first.zip");
        Assert.Contains(vm.DataPacks, d => d.FileName == "second.zip");
    }

    [Fact]
    public Task SettingsAddonsVM_TwoModsSharingOptionalThenRequiredDep_PromotesToRequiredInSingleDialog() =>
        SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, "srv-race-mods");
            Directory.CreateDirectory(Path.Combine(serverDir, "mods"));

            string m1 = CreateFabricJar(Path.Combine(_tempRoot, "mod1.jar"), "mod1", "Mod One");
            string m2 = CreateFabricJar(Path.Combine(_tempRoot, "mod2.jar"), "mod2", "Mod Two");
            string depJar = CreateFabricJar(Path.Combine(_tempRoot, "shared-dep-src.jar"), "sharedlib", "Shared Lib");
            byte[] depBytes = await File.ReadAllBytesAsync(depJar);
            string sha1 = ComputeSha1(m1);
            string sha2 = ComputeSha1(m2);
            string shaDep = ComputeSha1(depJar);

            var handler = new StubHandler(async request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? "";
                if (path.EndsWith("/version_files", StringComparison.Ordinal))
                {
                    string body = await request.Content!.ReadAsStringAsync();
                    if (body.Contains(sha1, StringComparison.OrdinalIgnoreCase))
                        return JsonResp($$$"""{"{{{sha1}}}":{"id":"vm1","project_id":"p-m1","name":"Mod1","version_number":"1.0","loaders":["fabric"],"game_versions":["1.21.1"],"dependencies":[{"project_id":"p-shared","dependency_type":"optional"}],"files":[{"url":"https://cdn.example/m1.jar","filename":"mod1.jar","primary":true,"hashes":{"sha1":"{{{sha1}}}"}}]}}""");
                    if (body.Contains(sha2, StringComparison.OrdinalIgnoreCase))
                        return JsonResp($$$"""{"{{{sha2}}}":{"id":"vm2","project_id":"p-m2","name":"Mod2","version_number":"1.0","loaders":["fabric"],"game_versions":["1.21.1"],"dependencies":[{"project_id":"p-shared","dependency_type":"required"}],"files":[{"url":"https://cdn.example/m2.jar","filename":"mod2.jar","primary":true,"hashes":{"sha1":"{{{sha2}}}"}}]}}""");
                }
                if (path.EndsWith("/project/p-m1", StringComparison.Ordinal)) return JsonResp("""{"id":"p-m1","slug":"m1","title":"Mod One","project_type":"mod"}""");
                if (path.EndsWith("/project/p-m2", StringComparison.Ordinal)) return JsonResp("""{"id":"p-m2","slug":"m2","title":"Mod Two","project_type":"mod"}""");
                if (path.EndsWith("/project/p-shared", StringComparison.Ordinal) || path.EndsWith("/project/sharedlib", StringComparison.Ordinal))
                    return JsonResp("""{"id":"p-shared","slug":"sharedlib","title":"Shared Lib","project_type":"mod"}""");
                if (path.EndsWith("/project/p-shared/version", StringComparison.Ordinal) || path.EndsWith("/project/sharedlib/version", StringComparison.Ordinal))
                    return JsonResp($$$"""[{"id":"vs","project_id":"p-shared","name":"Shared 1.0","version_number":"1.0","loaders":["fabric"],"game_versions":["1.21.1"],"dependencies":[],"files":[{"url":"https://cdn.example/sharedlib.jar","filename":"sharedlib.jar","primary":true,"hashes":{"sha1":"{{{shaDep}}}"}}]}]""");
                if (path.EndsWith("/sharedlib.jar", StringComparison.Ordinal))
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(depBytes) };
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var httpFactory = new Mock<IHttpClientFactory>();
            httpFactory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
            var modrinth = new ModrinthService(new HttpClient(handler, disposeHandler: false));
            var manifest = new AddonManifestService();
            var stateStore = new AddonStateStore();
            var downloader = new DownloaderService(httpFactory.Object, NullLogger<DownloaderService>.Instance);
            var installer = new MarketplaceFileInstaller(downloader, NullLogger<MarketplaceFileInstaller>.Instance);
            var resolver = new DependencyResolverService(manifest, NullLogger<DependencyResolverService>.Instance);
            var updateService = new AddonUpdateService(manifest, modrinth, null!, httpFactory.Object, downloader, installer);
            var lifecycle = new Mock<IServerLifecycleService>().Object;

            var sp = new ServiceCollection()
                .AddSingleton(modrinth).AddSingleton<IAddonProvider>(modrinth).AddSingleton(manifest).AddSingleton(stateStore)
                .AddSingleton(installer).AddSingleton(resolver).AddSingleton(new BedrockAddonInstaller(NullLogger<BedrockAddonInstaller>.Instance))
                .AddSingleton(updateService)
                .AddSingleton(new AddonInventoryService(manifest, stateStore, lifecycle, NullLogger<AddonInventoryService>.Instance))
                .AddSingleton(new AddonToggleService(stateStore, lifecycle, NullLogger<AddonToggleService>.Instance, manifest))
                .AddSingleton(new AddonUpdateCheckService(manifest, updateService, NullLogger<AddonUpdateCheckService>.Instance))
                .AddSingleton(new PocketMC.Infrastructure.Configuration.SettingsManager(Path.Combine(_tempRoot, "settings.json")))
                .BuildServiceProvider();

            var dialogMock = new Mock<IDialogService>();
            dialogMock.Setup(d => d.OpenFilesDialogAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync(new[] { m1, m2 });
            dialogMock.Setup(d => d.ShowProgressDialogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Func<IProgress<ProgressDialogUpdate>, Task>>()))
                .Returns<string, string, Func<IProgress<ProgressDialogUpdate>, Task>>((_, _, act) => act(new Progress<ProgressDialogUpdate>()));

            var metadata = new InstanceMetadata { Name = "RaceModTest", ServerType = "Fabric", MinecraftVersion = "1.21.1" };
            var vm = new SettingsAddonsVM(metadata, serverDir, null!, dialogMock.Object, new Mock<IAppNavigationService>().Object, sp, () => false, () => { });

            int confCount = 0;
            DependencyConfirmationViewModel? capturedConf = null;
            bool installDone = false;
            using var watcher = StartModalDialogAutomation(
                onConfirmation: cw =>
                {
                    confCount++;
                    capturedConf = (DependencyConfirmationViewModel)cw.DataContext;
                    capturedConf.ConfirmCommand.Execute(null);
                },
                onInstall: iw =>
                {
                    if (iw.BtnCancel.Content?.ToString() == "Close")
                    {
                        installDone = true;
                        iw.Close();
                    }
                });

            vm.AddModCommand.Execute(null);
            await PumpUntilAsync(() => installDone && File.Exists(Path.Combine(serverDir, "mods", "sharedlib.jar")), timeoutMs: 10000);

            Assert.Equal(1, confCount);
            Assert.NotNull(capturedConf);
            var depItem = Assert.Single(capturedConf!.Dependencies, d => d.ProjectId == "p-shared");
            Assert.Equal(DependencyType.Required, depItem.Type);
            Assert.True(File.Exists(Path.Combine(serverDir, "mods", "sharedlib.jar")));
        });

    private static IDisposable StartModalDialogAutomation(
        Action<DependencyConfirmationWindow> onConfirmation,
        Action<AddonInstallDialogWindow> onInstall)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        timer.Tick += (_, _) =>
        {
            if (System.Windows.Application.Current == null) return;
            foreach (Window win in System.Windows.Application.Current.Windows.OfType<Window>().ToList())
            {
                if (!win.IsVisible) continue;
                win.Left = -20000;
                win.Top = -20000;
                if (win is DependencyConfirmationWindow cw && cw.IsLoaded)
                {
                    onConfirmation(cw);
                }
                else if (win is AddonInstallDialogWindow iw && iw.IsLoaded)
                {
                    onInstall(iw);
                }
            }
        };
        timer.Start();
        return new TimerDisposable(timer);
    }

    private sealed class TimerDisposable(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }

    private sealed class WpfDispatcherAdapter : IAppDispatcher
    {
        public void Invoke(Action action) => action();
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
        public Task InvokeAsync(Func<Task> action) => action();
    }

    private sealed class ForwardingProgress(IProgress<ProgressDialogUpdate> inner, List<ProgressDialogUpdate> list) : IProgress<ProgressDialogUpdate>
    {
        public void Report(ProgressDialogUpdate value)
        {
            list.Add(value);
            inner.Report(value);
        }
    }

    private static string CreateFabricJar(string path, string modId, string name)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("fabric.mod.json");
        using var writer = new StreamWriter(entry.Open());
        writer.Write($$"""{"schemaVersion":1,"id":"{{modId}}","version":"1.0.0","name":"{{name}}","environment":"*"}""");
        return path;
    }

    private static string CreateZip(string path, string mcmetaJson)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("pack.mcmeta");
        using var writer = new StreamWriter(entry.Open());
        writer.Write(mcmetaJson);
        return path;
    }

    private static string ComputeSha1(string filePath)
    {
        using var sha1 = SHA1.Create();
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(sha1.ComputeHash(stream)).ToLowerInvariant();
    }

    private static HttpResponseMessage JsonResp(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class ProgressCapture(List<ProgressDialogUpdate> list) : IProgress<ProgressDialogUpdate>
    {
        public void Report(ProgressDialogUpdate value) => list.Add(value);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }
}
