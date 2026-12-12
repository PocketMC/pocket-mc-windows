using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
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
using PocketMC.Desktop.Features.Marketplace;
using PocketMC.Desktop.Features.Mods;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Tests.Features.Marketplace;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Configuration;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Infrastructure.Mods;
using Wpf.Ui.Controls;
using Xunit;

namespace PocketMC.Desktop.Tests.Features.Settings;

public sealed class AddonToggleUiFlickerWpfTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "pmc-toggle-wpf-" + Guid.NewGuid().ToString("N"));

    public AddonToggleUiFlickerWpfTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public Task DataPacksToggleSwitch_TogglingOnePack_DoesNotRecreateOrFlickSiblingToggles()
    {
        return SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, "dp-server");
            string worldDir = Path.Combine(serverDir, "world");
            Directory.CreateDirectory(Path.Combine(worldDir, "datapacks"));
            await File.WriteAllBytesAsync(Path.Combine(worldDir, "datapacks", "pack-a.zip"), new byte[64]);
            await File.WriteAllBytesAsync(Path.Combine(worldDir, "datapacks", "pack-b.zip"), new byte[64]);
            await File.WriteAllBytesAsync(Path.Combine(worldDir, "datapacks", "pack-c.zip"), new byte[64]);

            bool running = false;
            var vm = CreateWorldVm(serverDir, () => running);
            await vm.LoadDataPacksAsync();

            var (window, itemsControl) = CreateHostedToggleList(
                vm.DataPacks,
                commandBindingPath: nameof(DataPackItemViewModel.ToggleCommand),
                commandParameterSelf: false,
                containerDataContext: null);
            try
            {
                await PumpUiAsync();

                var switches = FindVisualChildren<ToggleSwitch>(itemsControl);
                Assert.Equal(3, switches.Count);
                Assert.All(switches, sw => Assert.True(sw.IsChecked));

                var siblingBEvents = 0;
                var siblingCEvents = 0;
                var siblingB = switches[1];
                var siblingC = switches[2];
                siblingB.Checked += (_, _) => siblingBEvents++;
                siblingB.Unchecked += (_, _) => siblingBEvents++;
                siblingC.Checked += (_, _) => siblingCEvents++;
                siblingC.Unchecked += (_, _) => siblingCEvents++;

                // Simulate user clicking ToggleSwitch[0] (ToggleButton toggles IsChecked synchronously before executing Command)
                SimulateToggleClick(switches[0]);
                await PumpUiAsync();

                var switchesAfter = FindVisualChildren<ToggleSwitch>(itemsControl);
                Assert.Equal(3, switchesAfter.Count);
                Assert.Same(siblingB, switchesAfter[1]);
                Assert.Same(siblingC, switchesAfter[2]);
                Assert.Equal(0, siblingBEvents);
                Assert.Equal(0, siblingCEvents);
                Assert.False(switchesAfter[0].IsChecked);
                Assert.True(switchesAfter[1].IsChecked);
                Assert.True(switchesAfter[2].IsChecked);

                // Blocked toggle while server running must snap ToggleSwitch[1] back to its true backend state.
                running = true;
                vm.RefreshRunningState();
                SimulateToggleClick(switchesAfter[1]);
                await PumpUiAsync();
                Assert.True(switchesAfter[1].IsChecked);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("Paper", "plugins")]
    [InlineData("Fabric", "mods")]
    public Task JavaAddonsToggleSwitch_TogglingOneItem_DoesNotRecreateOrFlickSiblingToggles(string serverType, string folder)
    {
        return SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, $"java-{serverType}");
            CreateDummyJar(Path.Combine(serverDir, folder, "a.jar"), serverType == "Paper");
            CreateDummyJar(Path.Combine(serverDir, folder, "b.jar"), serverType == "Paper");
            CreateDummyJar(Path.Combine(serverDir, folder, "c.jar"), serverType == "Paper");

            var metadata = new InstanceMetadata { ServerType = serverType, MinecraftVersion = "1.21.1" };
            var vm = CreateAddonsVm(serverDir, metadata, out _);
            await vm.LoadAddonsAsync();

            var items = serverType == "Paper"
                ? (System.Collections.IEnumerable)vm.Plugins
                : vm.Mods;

            var (window, itemsControl) = CreateHostedToggleList(
                items,
                commandBindingPath: "DataContext.ToggleModActiveCommand",
                commandParameterSelf: true,
                containerDataContext: vm);
            try
            {
                await PumpUiAsync();

                var switches = FindVisualChildren<ToggleSwitch>(itemsControl);
                Assert.Equal(3, switches.Count);
                Assert.All(switches, sw => Assert.True(sw.IsChecked));

                var siblingBEvents = 0;
                var siblingCEvents = 0;
                var siblingB = switches[1];
                var siblingC = switches[2];
                siblingB.Checked += (_, _) => siblingBEvents++;
                siblingB.Unchecked += (_, _) => siblingBEvents++;
                siblingC.Checked += (_, _) => siblingCEvents++;
                siblingC.Unchecked += (_, _) => siblingCEvents++;

                SimulateToggleClick(switches[0]);
                await WaitForUiConditionAsync(() => switches[0].DataContext is ToggleableAddonItemViewModel item && item.IsDisabled);
                await PumpUiAsync();

                var switchesAfter = FindVisualChildren<ToggleSwitch>(itemsControl);
                Assert.Equal(3, switchesAfter.Count);
                Assert.Same(siblingB, switchesAfter[1]);
                Assert.Same(siblingC, switchesAfter[2]);
                Assert.Equal(0, siblingBEvents);
                Assert.Equal(0, siblingCEvents);
                Assert.False(switchesAfter[0].IsChecked);
                Assert.True(switchesAfter[1].IsChecked);
                Assert.True(switchesAfter[2].IsChecked);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BedrockPackToggleSwitch_TogglingOnePack_DoesNotRecreateOrFlickSiblingToggles(bool isBehaviorPack)
    {
        return SharedWpfStaHost.RunAsync(async () =>
        {
            string serverDir = Path.Combine(_tempRoot, isBehaviorPack ? "bds-bp" : "bds-rp");
            string worldsDir = Path.Combine(serverDir, "worlds", "Bedrock level");
            string subFolder = isBehaviorPack ? "behavior_packs" : "resource_packs";
            string jsonFile = isBehaviorPack ? "world_behavior_packs.json" : "world_resource_packs.json";
            string moduleType = isBehaviorPack ? "data" : "resources";

            Directory.CreateDirectory(worldsDir);
            string[] ids =
            {
                "11111111-1111-1111-1111-111111111111",
                "22222222-2222-2222-2222-222222222222",
                "33333333-3333-3333-3333-333333333333"
            };
            for (int i = 0; i < ids.Length; i++)
            {
                string dir = Path.Combine(serverDir, subFolder, $"pack-{i + 1}");
                Directory.CreateDirectory(dir);
                File.WriteAllText(
                    Path.Combine(dir, "manifest.json"),
                    $$"""{"format_version":2,"header":{"name":"Pack {{i + 1}}","uuid":"{{ids[i]}}","version":[1,0,0]},"modules":[{"type":"{{moduleType}}","uuid":"{{Guid.NewGuid()}}","version":[1,0,0]}]}""");
            }
            File.WriteAllText(Path.Combine(serverDir, "server.properties"), "level-name=Bedrock level\n");
            File.WriteAllText(
                Path.Combine(worldsDir, jsonFile),
                $$"""[{"pack_id":"{{ids[0]}}","version":[1,0,0]},{"pack_id":"{{ids[1]}}","version":[1,0,0]},{"pack_id":"{{ids[2]}}","version":[1,0,0]}]""");

            bool running = false;
            var metadata = new InstanceMetadata { ServerType = "Bedrock", MinecraftVersion = "1.21.0" };
            var vm = CreateAddonsVm(serverDir, metadata, out _, () => running);
            await vm.LoadAddonsAsync();

            var items = isBehaviorPack
                ? (System.Collections.IEnumerable)vm.BehaviorPacks
                : vm.ResourcePacks;

            var (window, itemsControl) = CreateHostedToggleList(
                items,
                commandBindingPath: "DataContext.ToggleBedrockPackCommand",
                commandParameterSelf: true,
                containerDataContext: vm);
            try
            {
                await PumpUiAsync();

                var switches = FindVisualChildren<ToggleSwitch>(itemsControl);
                Assert.Equal(3, switches.Count);
                Assert.All(switches, sw => Assert.True(sw.IsChecked));

                var siblingBEvents = 0;
                var siblingCEvents = 0;
                var siblingB = switches[1];
                var siblingC = switches[2];
                siblingB.Checked += (_, _) => siblingBEvents++;
                siblingB.Unchecked += (_, _) => siblingBEvents++;
                siblingC.Checked += (_, _) => siblingCEvents++;
                siblingC.Unchecked += (_, _) => siblingCEvents++;

                SimulateToggleClick(switches[0]);
                await WaitForUiConditionAsync(() => switches[0].DataContext is BedrockPackItemViewModel p && !p.IsEnabled);
                await PumpUiAsync();

                var switchesAfter = FindVisualChildren<ToggleSwitch>(itemsControl);
                Assert.Equal(3, switchesAfter.Count);
                Assert.Same(siblingB, switchesAfter[1]);
                Assert.Same(siblingC, switchesAfter[2]);
                Assert.Equal(0, siblingBEvents);
                Assert.Equal(0, siblingCEvents);
                Assert.False(switchesAfter[0].IsChecked);
                Assert.True(switchesAfter[1].IsChecked);
                Assert.True(switchesAfter[2].IsChecked);

                // Blocked toggle while server is running must snap the clicked ToggleSwitch back to true.
                running = true;
                SimulateToggleClick(switchesAfter[1]);
                await PumpUiAsync();
                Assert.True(switchesAfter[1].IsChecked);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static (Window Window, ItemsControl ItemsControl) CreateHostedToggleList(
        System.Collections.IEnumerable itemsSource,
        string commandBindingPath,
        bool commandParameterSelf,
        object? containerDataContext)
    {
        var itemsControl = new ItemsControl
        {
            ItemsSource = itemsSource,
            Width = 580,
            DataContext = containerDataContext
        };

        var factory = new FrameworkElementFactory(typeof(ToggleSwitch));
        factory.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsEnabled") { Mode = BindingMode.OneWay });

        if (commandParameterSelf)
        {
            factory.SetBinding(ButtonBase.CommandProperty, new Binding(commandBindingPath)
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(ItemsControl), 1)
            });
            factory.SetBinding(ButtonBase.CommandParameterProperty, new Binding());
        }
        else
        {
            factory.SetBinding(ButtonBase.CommandProperty, new Binding(commandBindingPath));
        }

        itemsControl.ItemTemplate = new DataTemplate { VisualTree = factory };

        var window = new Window
        {
            Width = 600,
            Height = 400,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
            Content = itemsControl
        };
        window.Show();
        window.UpdateLayout();
        return (window, itemsControl);
    }

    private static void SimulateToggleClick(ToggleSwitch toggle)
    {
        toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, !(toggle.IsChecked == true));
        toggle.Command?.Execute(toggle.CommandParameter);
    }

    private static List<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var list = new List<T>();
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                list.Add(typed);
            }
            list.AddRange(FindVisualChildren<T>(child));
        }
        return list;
    }

    private static Task PumpUiAsync()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.Background,
            new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
            null);
        Dispatcher.PushFrame(frame);
        return Task.CompletedTask;
    }

    private static async Task WaitForUiConditionAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var start = Environment.TickCount64;
        while (!predicate())
        {
            if (Environment.TickCount64 - start > timeoutMs)
                throw new TimeoutException("Timed out waiting for WPF UI toggle state.");
            await PumpUiAsync();
            await Task.Delay(15);
        }
    }

    private static SettingsWorldVM CreateWorldVm(string serverDir, Func<bool> isRunningCheck)
    {
        var metadata = new InstanceMetadata { Name = "WorldTest", ServerType = "Paper", MinecraftVersion = "1.21.1" };
        var manifest = new AddonManifestService(null, "datapack_manifest.json");
        var installer = new MarketplaceFileInstaller(
            new DownloaderService(new Mock<IHttpClientFactory>().Object, NullLogger<DownloaderService>.Instance),
            NullLogger<MarketplaceFileInstaller>.Instance);
        var dataPacks = new DataPackInstallService(Array.Empty<IAddonProvider>(), installer, manifest);
        var services = new ServiceCollection().AddSingleton(dataPacks).BuildServiceProvider();

        var appState = new ApplicationState();
        var pathService = new InstancePathService(appState);
        var registry = new InstanceRegistry(pathService, NullLogger<InstanceRegistry>.Instance);
        var instanceManager = new InstanceManager(
            registry, pathService, appState, new Mock<IAssetProvider>().Object, NullLogger<InstanceManager>.Instance, new ServiceCollection().BuildServiceProvider());
        var configService = new ServerConfigurationService(instanceManager, new Mock<IGeyserDetector>().Object);

        return new SettingsWorldVM(
            serverDir,
            new WorldManager(NullLogger<WorldManager>.Instance),
            configService,
            metadata,
            new Mock<IDialogService>().Object,
            new WpfAppDispatcher(),
            new Mock<IAppNavigationService>().Object,
            services,
            "1.21.1",
            ServerSettingsProfile.FromMetadata(metadata, isGeyserInstalled: false),
            isRunningCheck,
            () => { });
    }

    private static SettingsAddonsVM CreateAddonsVm(
        string serverDir,
        InstanceMetadata metadata,
        out FakeDialogService dialogService,
        Func<bool>? isRunningCheck = null)
    {
        var services = new TestServiceProvider();
        dialogService = new FakeDialogService();
        var manifestService = new AddonManifestService();
        var stateStore = new AddonStateStore();
        var lifecycleService = new FakeLifecycleService();
        var updateService = new AddonUpdateService(manifestService, null!, null!, null!, null!, null!);

        services.Register(manifestService);
        services.Register(stateStore);
        services.Register(new BedrockAddonInstaller(NullLogger<BedrockAddonInstaller>.Instance));
        services.Register(updateService);
        services.Register(new AddonInventoryService(manifestService, stateStore, lifecycleService, NullLogger<AddonInventoryService>.Instance));
        services.Register(new AddonToggleService(stateStore, lifecycleService, NullLogger<AddonToggleService>.Instance, manifestService));
        services.Register(new AddonUpdateCheckService(manifestService, updateService, NullLogger<AddonUpdateCheckService>.Instance));
        services.Register(new SettingsManager(Path.Combine(serverDir, "settings.json")));

        return new SettingsAddonsVM(
            metadata,
            serverDir,
            null!,
            dialogService,
            null!,
            services,
            isRunningCheck ?? (() => false),
            () => { });
    }

    private static void CreateDummyJar(string fullPath, bool isPlugin)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        using var fs = new FileStream(fullPath, FileMode.Create);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        string entryName = isPlugin ? "plugin.yml" : "fabric.mod.json";
        string name = Path.GetFileNameWithoutExtension(fullPath);
        string content = isPlugin
            ? $"name: {name}\nversion: 1.0.0\nmain: com.example.{name}\napi-version: 1.21"
            : $$"""{"id":"{{name}}","name":"{{name}}","version":"1.0.0"}""";
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}
