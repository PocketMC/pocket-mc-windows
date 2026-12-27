using Moq;
using PocketMC.Application.Interfaces.Instances;
using PocketMC.Application.Services.Shell;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Settings;
using PocketMC.Desktop.Tests.TestSupport.Utilities;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Instances.Updates;

namespace PocketMC.Desktop.Tests.Features.Settings;

public sealed class SettingsVersionUpdatesLoaderTests
{
    [Theory]
    [InlineData("66.0.4", "", "66.0.4")]
    [InlineData("", "", "Not detected")]
    [InlineData("   ", "", "Not detected")]
    [InlineData("", "26.2-66.0.4", "66.0.4")]
    [InlineData("", "26.2-66.0.4|26.2-66.0.5", "Not detected")]
    [InlineData("", "26.4-67.0.8", "Not detected")]
    [InlineData("66.0.4", "26.2-66.0.5", "66.0.4")]
    public Task CurrentLoader_DoesNotConfuseInstalledAndTargetVersions(string stored, string installations, string expected)
        => SharedWpfStaHost.RunAsync(async () =>
        {
            string root = Path.Combine(Path.GetTempPath(), "PocketMC-LoaderTest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                foreach (string install in installations.Split('|', StringSplitOptions.RemoveEmptyEntries))
                {
                    string directory = Path.Combine(root, "libraries", "net", "minecraftforge", "forge", install);
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "win_args.txt"), "--launchTarget forge_server");
                }

                var metadata = new InstanceMetadata { ServerType = "Forge", MinecraftVersion = "26.2", LoaderVersion = stored };
                var provider = new Mock<IServerSoftwareProvider>();
                provider.SetupGet(p => p.DisplayName).Returns("Forge");
                provider.Setup(p => p.GetAvailableVersionsAsync()).ReturnsAsync(new List<MinecraftVersion>
                    { new() { Id = "26.2", Type = "release" } });
                provider.Setup(p => p.GetBuildsAsync("26.2")).ReturnsAsync(new List<ModLoaderVersion>
                    { new() { Version = "67.0.8" }, new() { Version = "66.0.4" } });
                var vm = new SettingsVersionUpdatesVM(metadata, root, null!, new InstanceVersionTargetService(new[] { provider.Object }),
                    Mock.Of<IDialogService>(), () => false, null!, new ApplicationState(), null!);

                for (int i = 0; i < 100 && vm.IsLoadingTargetVersions; i++) await Task.Delay(20);
                Assert.False(vm.IsLoadingTargetVersions);
                Assert.Equal(expected, vm.CurrentLoaderVersion);
                Assert.Equal(stored, metadata.LoaderVersion);
                Assert.NotEqual("67.0.8", vm.CurrentLoaderVersion);
                if (expected == "66.0.4") Assert.Equal("66.0.4", vm.TargetLoaderVersionId);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });
}
