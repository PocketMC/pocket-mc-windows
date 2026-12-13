using PocketMC.Infrastructure.Tests.TestSupport.Utilities;

namespace PocketMC.Infrastructure.Tests.Instances.Providers;

public sealed class InstallerIntegrityArchitectureTests
{
    private static string Read(string project, params string[] segments)
        => File.ReadAllText(TestSourceFileResolver.Resolve(
            new[] { project }.Concat(segments).ToArray()));

    [Fact]
    public void ForgeAndNeoForgeInstallers_ArePinnedAgainstTheFirstPartySha1()
    {
        // H1: the only launchable artifact reachable through a third-party maven mirror is the
        // Forge/NeoForge installer. It must be verified against the first-party published
        // .sha1 sidecar (fail-open when the sidecar is unreachable — the mirror exists for
        // exactly that case) instead of being downloaded unverified.
        string forgeSource = Read("PocketMC.Infrastructure", "Instances", "Providers", "ForgeProvider.cs");
        string neoSource = Read("PocketMC.Infrastructure", "Instances", "Providers", "NeoForgeProvider.cs");

        Assert.Contains("DownloadVerifiedInstallerAsync", forgeSource, StringComparison.Ordinal);
        Assert.Contains("MavenInstallerIntegrity", neoSource, StringComparison.Ordinal);

        // No unverified installer download may remain.
        Assert.DoesNotContain("_downloader.DownloadFileAsync(url, destinationPath, null,", forgeSource);
        Assert.DoesNotContain("_downloader.DownloadFileAsync(url, destinationPath, null,", neoSource);
    }

    [Fact]
    public void MavenInstallerIntegrity_FetchesTheSidecarFromTheOriginNeverAMirror()
    {
        string source = Read("PocketMC.Infrastructure", "Instances", "Providers", "MavenInstallerIntegrity.cs");

        // The sidecar URL is derived from the installer URL itself (the first-party maven host),
        // so a user-configured mirror never supplies the digest.
        Assert.Contains("installerUrl + \".sha1\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("DownloadMirror", source, StringComparison.OrdinalIgnoreCase);
    }
}
