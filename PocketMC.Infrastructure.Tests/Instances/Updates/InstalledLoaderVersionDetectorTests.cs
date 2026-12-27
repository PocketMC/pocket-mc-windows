using PocketMC.Infrastructure.Instances.Updates;

namespace PocketMC.Infrastructure.Tests.Instances.Updates;

public sealed class InstalledLoaderVersionDetectorTests
{
    [Theory]
    [InlineData("--fml.mcVersion 1.21.1", "21.1.172")]
    [InlineData("--fml.mcVersion\n1.21.1", "21.1.172")]
    [InlineData("--fml.mcVersion 1.21.2", null)]
    [InlineData("--launchTarget neoforge_server", null)]
    public void NeoForge_RequiresMatchingMinecraftVersionInGeneratedArguments(string args, string? expected)
    {
        string root = Path.Combine(Path.GetTempPath(), "PocketMC-loader-" + Guid.NewGuid().ToString("N"));
        try
        {
            string library = Path.Combine(root, "libraries", "net", "neoforged", "neoforge", "21.1.172");
            Directory.CreateDirectory(library);
            File.WriteAllText(Path.Combine(library, "win_args.txt"), args);
            Assert.Equal(expected, InstalledLoaderVersionDetector.TryDetect(root, "NeoForge", "1.21.1"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Forge_DownloadedInstallerAloneDoesNotEstablishInstalledVersion()
    {
        string root = Path.Combine(Path.GetTempPath(), "PocketMC-loader-" + Guid.NewGuid().ToString("N"));
        try
        {
            string library = Path.Combine(root, "libraries", "net", "minecraftforge", "forge", "26.2-66.0.4");
            Directory.CreateDirectory(library);
            File.WriteAllText(Path.Combine(library, "forge-26.2-66.0.4-installer.jar"), "not installed");
            Assert.Null(InstalledLoaderVersionDetector.TryDetect(root, "Forge", "26.2"));
        }
        finally { Directory.Delete(root, true); }
    }
}
