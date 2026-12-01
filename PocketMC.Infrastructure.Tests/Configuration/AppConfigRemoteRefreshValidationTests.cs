using PocketMC.Infrastructure.Configuration;

namespace PocketMC.Infrastructure.Tests.Configuration;

/// <summary>
/// Tests for the remote pocketmc.yml refresh guard. The user-visible bug: an unsigned
/// remote (or locally clobbered) fragment that merely contains the word "link_" was accepted
/// and overwrote the full local config cache, wiping provider/mirror/proxy settings.
/// </summary>
public sealed class AppConfigRemoteRefreshValidationTests
{
    private const string MinimalValidYaml = """
        app_name: "PocketMC"
        app_title: "PocketMC"
        app_id: "PocketMC"
        version: 1.9.10
        channel: release
        link_discord: "https://discord.gg/example"
        auth_proxies:
          - "https://proxy.example.com"
        provider_mojang_manifest: "https://launchermeta.mojang.com/mc/game/version_manifest.json"
        """;

    [Fact]
    public void TryValidateRemoteConfigYaml_AcceptsWellFormedDocument()
    {
        Assert.True(AppConfig.TryValidateRemoteConfigYaml(MinimalValidYaml, out string? rejection), rejection ?? "no reason");
    }

    [Fact]
    public void TryValidateRemoteConfigYaml_RejectsJunkFragmentLikeTheObservedClobber()
    {
        // The exact shape of the corrupted local cache observed in the field:
        // two junk link_ lines, no application identity block.
        const string junk = """

            link_discord: "https://discord.gg/new-updated-link"
            link_youtube: "https://youtube.com/@updated"
            """;

        Assert.False(AppConfig.TryValidateRemoteConfigYaml(junk, out string? rejection));
        Assert.False(string.IsNullOrWhiteSpace(rejection));
    }

    [Fact]
    public void TryValidateRemoteConfigYaml_RejectsPlaintextHttpUrls()
    {
        string yaml = MinimalValidYaml.Replace(
            "https://proxy.example.com", "http://proxy.example.com");

        Assert.False(AppConfig.TryValidateRemoteConfigYaml(yaml, out string? rejection));
        Assert.Contains("https", rejection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryValidateRemoteConfigYaml_RejectsOversizedDocument()
    {
        string oversized = MinimalValidYaml + new string('a', AppConfig.MaxRemoteConfigYamlLength + 1);

        Assert.False(AppConfig.TryValidateRemoteConfigYaml(oversized, out string? rejection));
    }

    [Fact]
    public void TryValidateRemoteConfigYaml_RejectsUnquotedPlaintextHttpUrl()
    {
        // ParseYamlContent accepts unquoted URL scalars, so the validator must catch an
        // unquoted http:// value too (validator/consumer differential).
        string yaml = MinimalValidYaml + "custom_endpoint: http://insecure.example.com/api\n";

        Assert.False(AppConfig.TryValidateRemoteConfigYaml(yaml, out string? rejection));
        Assert.Contains("http", rejection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryValidateRemoteConfigYaml_RejectsIdentityBlockOnlyInComments()
    {
        // A junk document that merely mentions the identity keys inside comments must be rejected.
        const string commentIdentity = """
            # app_name: "PocketMC"
            # version: 9.9.9
            link_discord: "https://discord.gg/new-updated-link"
            """;

        Assert.False(AppConfig.TryValidateRemoteConfigYaml(commentIdentity, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryValidateRemoteConfigYaml_RejectsNullOrBlank(string? yaml)
    {
        Assert.False(AppConfig.TryValidateRemoteConfigYaml(yaml, out _));
    }

    [Theory]
    [InlineData("https://edge.forgecdn.net")]
    [InlineData("https://api.example.com/v1/")]
    [InlineData("https://sub.example.com")]
    public void IsTrustedConfigUrl_AcceptsWellFormedHttpsUrls(string url)
    {
        Assert.True(AppConfig.IsTrustedConfigUrl(url), url);
    }

    [Theory]
    [InlineData("http://edge.forgecdn.net")]
    [InlineData("https://user:pass@evil.example.com/")]
    [InlineData("https://user@evil.example.com/")]
    [InlineData("https://")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https:///path")]
    [InlineData("ftp://files.example.com/")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData(null)]
    public void IsTrustedConfigUrl_RejectsMalformedOrInsecureUrls(string? url)
    {
        Assert.False(AppConfig.IsTrustedConfigUrl(url), url);
    }

    [Fact]
    public void ParseYamlContent_RejectsUntrustedProviderCurseForgeCdnValue()
    {
        string yaml = """
            app_name: "PocketMC"
            app_title: "PocketMC"
            app_id: "PocketMC"
            version: 1.9.10
            channel: release
            provider_curseforge_cdn: "http://evil.example.com"
            """;

        AppConfig.ParseYamlContent(yaml, preserveLocalVersion: true);

        // An untrusted (non-https / malformed / userinfo) value must not override the built-in base.
        Assert.Equal("https://edge.forgecdn.net", AppConfig.ProviderCurseForgeCdn);
    }

    [Fact]
    public void ParseYamlContent_AcceptsWellFormedProviderCurseForgeCdnValue()
    {
        string yaml = """
            app_name: "PocketMC"
            app_title: "PocketMC"
            app_id: "PocketMC"
            version: 1.9.10
            channel: release
            provider_curseforge_cdn: "https://mirror-edge.forgecdn.example.net"
            """;

        AppConfig.ParseYamlContent(yaml, preserveLocalVersion: true);

        Assert.Equal("https://mirror-edge.forgecdn.example.net", AppConfig.ProviderCurseForgeCdn);
        // Leave the built-in value for later tests.
        AppConfig.LoadEmbeddedConfig();
    }

    [Fact]
    public void ParseYamlContent_RejectsUntrustedListEntries()
    {
        string yaml = """
            app_name: "PocketMC"
            app_title: "PocketMC"
            app_id: "PocketMC"
            version: 1.9.10
            channel: release
            auth_proxies:
              - "https://good.example.com"
              - "https://user@evil.example.com"
            telemetry_proxies:
              - "http://evil.example.com"
            download_mirror_tunnels:
              - "https://mirror.example.com/{url}"
              - "ftp://evil.example.com/{url}"
            """;

        AppConfig.ParseYamlContent(yaml, preserveLocalVersion: true);

        Assert.Contains("https://good.example.com", AppConfig.AuthProxies);
        Assert.DoesNotContain("https://user@evil.example.com", AppConfig.AuthProxies);
        Assert.Empty(AppConfig.TelemetryProxies.Where(u => !AppConfig.IsTrustedConfigUrl(u)));
        Assert.DoesNotContain("ftp://evil.example.com/{url}", AppConfig.DownloadMirrorTunnels);
        // Mirror tunnel templates carry a "{url}" placeholder; the trusted-host check applies to
        // the host part, so the well-formed https template remains.
        Assert.Contains("https://mirror.example.com/{url}", AppConfig.DownloadMirrorTunnels);
    }
}
