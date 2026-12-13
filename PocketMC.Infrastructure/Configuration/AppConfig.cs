using PocketMC.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace PocketMC.Infrastructure.Configuration
{
    public static class AppConfig
    {
        private const string ConfigResourceName = "PocketMC.Desktop.pocketmc.yml";

        /// <summary>
        /// GitHub Contents API endpoint for pocketmc.yml. Uses the API instead of raw.githubusercontent.com
        /// because Fastly CDN on raw.githubusercontent.com has a 300-second max-age and ignores query
        /// parameters when computing cache keys, making cache-busting impossible. The API endpoint has
        /// only a 60-second TTL and properly supports conditional ETag requests.
        /// </summary>
        public const string RemoteConfigUrl = "https://api.github.com/repos/PocketMC/pocket-mc-windows/contents/pocketmc.yml?ref=master";

        /// <summary>Hard cap for a remote/cached pocketmc.yml document; anything larger is rejected.</summary>
        public const int MaxRemoteConfigYamlLength = 64 * 1024;

        /// <summary>
        /// Structural + scheme guard for remote (and locally cached) pocketmc.yml documents.
        /// A valid document is a full YAML config carrying the application identity block
        /// (app_name + version as line-anchored keys) and no plaintext-http URLs. Fragments,
        /// junk, or malformed bodies are rejected so they can never clobber the embedded
        /// baseline or the local cache.
        /// </summary>
        public static bool TryValidateRemoteConfigYaml(string? yaml, out string? rejectionReason)
        {
            rejectionReason = null;

            if (string.IsNullOrWhiteSpace(yaml))
            {
                rejectionReason = "Document is empty.";
                return false;
            }

            if (yaml.Length > MaxRemoteConfigYamlLength)
            {
                rejectionReason = $"Document exceeds the {MaxRemoteConfigYamlLength}-byte limit.";
                return false;
            }

            // Line-anchored identity block: the substrings must begin a real key line and carry
            // a value, not merely appear inside a comment or another string.
            if (!Regex.IsMatch(yaml, @"(?m)^\s*app_name\s*:\s*[""']?[^""'\r\n]", RegexOptions.None) ||
                !Regex.IsMatch(yaml, @"(?m)^\s*version\s*:\s*[""']?[0-9]+\.[0-9]+", RegexOptions.None))
            {
                rejectionReason = "Document is missing the application identity block (app_name/version).";
                return false;
            }

            // Differential-proof scheme check: ParseYamlContent accepts unquoted URL scalars in
            // addition to quoted/list forms, so any plaintext-http URL anywhere in the document
            // is rejected — the validator and the consumer cannot diverge on this.
            if (Regex.IsMatch(yaml, "http://", RegexOptions.IgnoreCase))
            {
                rejectionReason = "Non-https URL detected: plaintext http:// URLs are not allowed.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// A provider/endpoint URL parsed from pocketmc.yml is only accepted when it is a
        /// well-formed https URL with a real host and no embedded userinfo. Defense in depth
        /// for the download-redirect fields: a tampered-but-valid document that passes the
        /// doc-level "no http://" check could still smuggle in <c>https://user@evil.com/</c>
        /// (userinfo) or a host-less <c>https://</c>; those would otherwise redirect
        /// downloads/API calls.
        /// </summary>
        public static bool IsTrustedConfigUrl(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            // Download-mirror tunnel entries are templates like "https://ghfast.top/{url}".
            // Substitute the placeholder with a literal path so the host is what we validate,
            // matching how DownloadMirrorService treats these templates.
            string candidate = value.Trim().Replace("{url}", "path", StringComparison.OrdinalIgnoreCase);

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
            {
                return false;
            }

            return uri.Scheme == Uri.UriSchemeHttps &&
                   !string.IsNullOrWhiteSpace(uri.Host) &&
                   string.IsNullOrEmpty(uri.UserInfo);
        }

        /// <summary>
        /// Returns the parsed URL value when it is trusted, else null so callers retain the
        /// built-in default. Used to gate provider/endpoint/binary-URL fields.
        /// </summary>
        private static string? TrustedUrl(string? raw)
        {
            string? value = raw?.Trim();
            return IsTrustedConfigUrl(value) ? value : null;
        }

        private static readonly object _configLock = new();

        public static IReadOnlyList<string> AuthProxies { get; private set; } = new List<string>
        {
            "https://pocket-mc-proxy-20d5.onrender.com",
            "https://pocket-mc-proxy-n2qx.onrender.com"
        };
        
        public static IReadOnlyList<string> TelemetryProxies { get; private set; } = new List<string>
        {
            "https://pocket-mc-proxy.onrender.com/"
        };
        
        public static IReadOnlyList<string> DiscordApiUrls { get; private set; } = new List<string>();

        /// <summary>
        /// Ordered mirror tunnel templates for blocked or slow download hosts.
        /// A template must contain "{url}", e.g. "https://ghfast.top/{url}".
        /// </summary>
        public static IReadOnlyList<string> DownloadMirrorTunnels { get; private set; } = new List<string>
        {
            "https://ghfast.top/{url}",
            "https://gh-proxy.com/{url}",
            "https://ghproxy.net/{url}",
            "https://hub.gitmirror.com/{url}",
            "https://gh.llkk.cc/{url}",
            "https://mirror.ghproxy.com/{url}",
            "https://github.moeyy.xyz/{url}",
            "https://cf.ghproxy.cc/{url}"
        };

        /// <summary>
        /// Maven repositories that mirror Mojang libraries plus Forge/NeoForge artifacts,
        /// laid out as "{mirror}/&lt;group path&gt;". Used to rewrite installer downloads.
        /// </summary>
        public static IReadOnlyList<string> DownloadMavenMirrors { get; private set; } = new List<string>
        {
            "https://bmclapi2.bangbang93.com/maven"
        };

        public static string AppName { get; private set; } = "PocketMC";
        public static string AppTitle { get; private set; } = "PocketMC";
        public static string AppId { get; private set; } = "PocketMC";
        public static string AppVersion { get; private set; } = "1.0.0";
        public static string LinkDiscord { get; private set; } = "https://discord.gg/mWdMr8Mc2m";
        public static string LinkInstagram { get; private set; } = "https://www.instagram.com/thepocketmc";
        public static string LinkFeedback { get; private set; } = "https://docs.google.com/forms/d/e/1FAIpQLSd6cNMawAbvoELxqIF_FobaC3DptKnjQxViDh9XLcyJdNbTAQ/viewform?usp=dialog";
        public static string LinkYouTube { get; private set; } = "https://www.youtube.com/@OfficialPocketMC";
        public static string LinkReddit { get; private set; } = "https://www.reddit.com/r/PocketMC/";
        public static string LinkGitHub { get; private set; } = "https://github.com/PocketMC/pocket-mc-windows";
        public static string LinkReleases { get; private set; } = "https://github.com/PocketMC/pocket-mc-windows/releases";
        public static string LinkWebsite { get; private set; } = "https://pocketmc.github.io/pocket-mc-website/";
        public static string LinkDocs { get; private set; } = "https://github.com/PocketMC/pocket-mc-windows";
        public static string LinkDonation { get; private set; } = "https://buymeacoffee.com/sahaj33";
        public static string LinkContributorDivy { get; private set; } = "https://github.com/divyviradiya2";
        public static string LinkContributorSahaj { get; private set; } = "https://github.com/SizWinz";
        public static string LinkHelperJohndinglesin { get; private set; } = "https://github.com/Johndinglesin";
        public static string LinkHelperMingsiAmz { get; private set; } = "https://github.com/MingsiAmz";
        public static string LinkHelperVeneito { get; private set; } = "https://github.com/veneito";
        public static string LinkDonatorNexVice { get; private set; } = "https://discord.com/users/524387761541742592";
        public static string LinkOrganization { get; private set; } = "https://ds-labs-portfolio.vercel.app";
        public static string LinkPlayitWebsite { get; private set; } = "https://playit.gg";
        public static string LinkPlayitSetup { get; private set; } = "https://playit.gg/l/setup-third-party";
        public static string LinkPlayitAgents { get; private set; } = "https://playit.gg/account/agents";
        public static string OrganizationName { get; private set; } = "DS Labs";
        public static string OrganizationTagline { get; private set; } = "Selective Digital Studio · Building Software That Works";
        public static string AppDescription { get; private set; } = "Local-first Minecraft server manager for Windows.";

        // Provider & 3rd-Party Service Endpoints
        public static string ProviderMojangManifest { get; private set; } = "https://launchermeta.mojang.com/mc/game/version_manifest.json";
        public static string ProviderMojangProfiles { get; private set; } = "https://api.mojang.com/users/profiles/minecraft";
        public static string ProviderPaperMcApi { get; private set; } = "https://fill.papermc.io/v3/projects/paper";
        public static string ProviderPurpurApi { get; private set; } = "https://api.purpurmc.org/v2/purpur";
        public static string ProviderFabricMeta { get; private set; } = "https://meta.fabricmc.net/v2";
        public static string ProviderForgeMeta { get; private set; } = "https://meta.prismlauncher.org/v1/net.minecraftforge/index.json";
        public static string ProviderForgePromotions { get; private set; } = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
        public static string ProviderForgeMaven { get; private set; } = "https://maven.minecraftforge.net/net/minecraftforge/forge";
        public static string ProviderNeoForgeMeta { get; private set; } = "https://meta.prismlauncher.org/v1/net.neoforged/index.json";
        public static string ProviderNeoForgeMaven { get; private set; } = "https://maven.neoforged.net/releases/net/neoforged/neoforge";
        public static string ProviderBedrockKittizz { get; private set; } = "https://raw.githubusercontent.com/kittizz/bedrock-server-downloads/main/bedrock-server-downloads.json";
        public static string ProviderPocketmineReleases { get; private set; } = "https://api.github.com/repos/pmmp/PocketMine-MP/releases";
        public static string ProviderPhpReleases { get; private set; } = "https://api.github.com/repos/pmmp/PHP-Binaries/releases";
        public static string ProviderAdoptiumApi { get; private set; } = "https://api.adoptium.net/v3";
        public static string ProviderModrinthApi { get; private set; } = "https://api.modrinth.com/v2";
        public static string ProviderCurseForgeApi { get; private set; } = "https://api.curseforge.com/v1";
        public static string ProviderCurseForgeCdn { get; private set; } = "https://edge.forgecdn.net";
        public static string ProviderPlayitApi { get; private set; } = "https://api.playit.gg";
        public static string ProviderPlayitStatus { get; private set; } = "https://status.playit.gg/api/status?days=1";
        public static string ProviderGeyserApi { get; private set; } = "https://download.geysermc.org/v2/projects";

        // Health Check Endpoints
        public static string HealthCheckPlayit { get; private set; } = "https://playit.gg/";
        public static string HealthCheckAdoptium { get; private set; } = "https://api.adoptium.net/v3/info/release_names?page=0&size=1";
        public static string HealthCheckModrinth { get; private set; } = "https://api.modrinth.com/";

        // Agent Binary Endpoints & Checksums
        public static string BinaryCloudflaredDownloadUrl { get; private set; } = "https://github.com/cloudflare/cloudflared/releases/download/2026.8.1/cloudflared-windows-amd64.exe";
        public static string? BinaryCloudflaredSha256 { get; private set; } = "8f1d6f87b8756dbf37064b16e2c8251b69d816305e4f4373e1b80efb28d13b83";

        static AppConfig()
        {
            // 1. Load embedded baseline from compiled assembly
            LoadEmbeddedConfig();

            // 2. Load locally cached config if previously fetched
            LoadCachedConfig();
        }

        public static void LoadEmbeddedConfig()
        {
            try
            {
                using var stream = OpenConfigStream();
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    var content = reader.ReadToEnd();
                    ParseYamlContent(content, preserveLocalVersion: false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PocketMC AppConfig failed to load embedded configuration: {ex}");
            }
        }

        public static string GetConfigFilePath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(appData, "PocketMC", "pocketmc.yml");
        }

        public static string GetCacheFilePath() => GetConfigFilePath();

        public static void LoadCachedConfig() => LoadLocalConfig();

        public static void LoadLocalConfig()
        {
            try
            {
                string configPath = GetConfigFilePath();

                // Gracefully migrate legacy cached_config.yml if found
                if (!File.Exists(configPath))
                {
                    string legacyPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketMC", "cached_config.yml");
                    if (File.Exists(legacyPath))
                    {
                        try
                        {
                            File.Move(legacyPath, configPath);
                        }
                        catch
                        {
                            configPath = legacyPath;
                        }
                    }
                }

                if (File.Exists(configPath))
                {
                    string content = File.ReadAllText(configPath);
                    if (TryValidateRemoteConfigYaml(content, out string? rejection))
                    {
                        ParseYamlContent(content, preserveLocalVersion: true);
                    }
                    else
                    {
                        // A corrupted/junk cache must never override the embedded baseline.
                        Debug.WriteLine($"PocketMC local config {configPath} was rejected ({rejection}); using embedded configuration.");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"PocketMC AppConfig failed to load local configuration: {ex}");
            }
        }

        /// <summary>
        /// HttpClient configured to bypass all caching layers. Uses SocketsHttpHandler with a short
        /// pooled connection lifetime so DNS changes and CDN invalidations are picked up promptly.
        /// </summary>
        private static readonly Lazy<HttpClient> _defaultHttpClient = new(() =>
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                AutomaticDecompression = System.Net.DecompressionMethods.All
            };
            return new HttpClient(handler);
        });

        public static void ParseYamlContent(string content, bool preserveLocalVersion = true)
        {
            if (string.IsNullOrWhiteSpace(content)) return;

            lock (_configLock)
            {
                try
                {
                    var authProxies = new List<string>();
                    var telemetryProxies = new List<string>();
                    var discordApiUrls = new List<string>();
                    var downloadMirrors = new List<string>();

                    bool inAuth = false;
                    bool inTelemetry = false;
                    bool inDiscord = false;
                    bool inMirrors = false;

                    foreach (var rawLine in content.Split('\n'))
                    {
                        // Strip inline comments
                        var trimmed = rawLine.Split('#')[0].Trim();
                        if (string.IsNullOrWhiteSpace(trimmed)) continue;

                        if (trimmed.StartsWith("auth_proxies:"))
                        {
                            inAuth = true;
                            inTelemetry = false;
                            inDiscord = false;
                            inMirrors = false;
                            continue;
                        }
                        if (trimmed.StartsWith("telemetry_proxies:"))
                        {
                            inTelemetry = true;
                            inAuth = false;
                            inDiscord = false;
                            inMirrors = false;
                            continue;
                        }
                        if (trimmed.StartsWith("discord_api_urls:"))
                        {
                            inDiscord = true;
                            inAuth = false;
                            inTelemetry = false;
                            inMirrors = false;
                            continue;
                        }
                        if (trimmed.StartsWith("download_mirror_tunnels:"))
                        {
                            inMirrors = true;
                            inAuth = false;
                            inTelemetry = false;
                            inDiscord = false;
                            continue;
                        }

                        if (trimmed.StartsWith("-") && (inAuth || inTelemetry || inDiscord || inMirrors))
                        {
                            var match = Regex.Match(trimmed, @"-\s*""?([^""\r\n]+)""?");
                            if (match.Success)
                            {
                                var url = match.Groups[1].Value;
                                if (inAuth) authProxies.Add(url);
                                if (inTelemetry) telemetryProxies.Add(url);
                                if (inDiscord) discordApiUrls.Add(url);
                                if (inMirrors) downloadMirrors.Add(url);
                            }
                        }
                        else if (!string.IsNullOrWhiteSpace(trimmed))
                        {
                            if (inAuth || inTelemetry || inDiscord || inMirrors)
                            {
                                inAuth = false;
                                inTelemetry = false;
                                inDiscord = false;
                                inMirrors = false;
                            }

                            if (!preserveLocalVersion)
                            {
                                var versionMatch = Regex.Match(trimmed, @"version:\s*""?([^""\r\n]+)""?");
                                if (versionMatch.Success) AppVersion = versionMatch.Groups[1].Value;

                                var nameMatch = Regex.Match(trimmed, @"app_name:\s*""?([^""\r\n]+)""?");
                                if (nameMatch.Success) AppName = nameMatch.Groups[1].Value;

                                var titleMatch = Regex.Match(trimmed, @"app_title:\s*""?([^""\r\n]+)""?");
                                if (titleMatch.Success) AppTitle = titleMatch.Groups[1].Value;

                                var idMatch = Regex.Match(trimmed, @"app_id:\s*""?([^""\r\n]+)""?");
                                if (idMatch.Success) AppId = idMatch.Groups[1].Value;
                            }

                            var discordMatch = Regex.Match(trimmed, @"link_discord:\s*""?([^""\r\n]+)""?");
                            if (discordMatch.Success) LinkDiscord = discordMatch.Groups[1].Value;

                            var instagramMatch = Regex.Match(trimmed, @"link_instagram:\s*""?([^""\r\n]+)""?");
                            if (instagramMatch.Success) LinkInstagram = instagramMatch.Groups[1].Value;

                            var feedbackMatch = Regex.Match(trimmed, @"link_feedback:\s*""?([^""\r\n]+)""?");
                            if (feedbackMatch.Success) LinkFeedback = feedbackMatch.Groups[1].Value;

                            var youtubeMatch = Regex.Match(trimmed, @"link_youtube:\s*""?([^""\r\n]+)""?");
                            if (youtubeMatch.Success) LinkYouTube = youtubeMatch.Groups[1].Value;

                            var redditMatch = Regex.Match(trimmed, @"link_reddit:\s*""?([^""\r\n]+)""?");
                            if (redditMatch.Success) LinkReddit = redditMatch.Groups[1].Value;

                            var githubMatch = Regex.Match(trimmed, @"link_github:\s*""?([^""\r\n]+)""?");
                            if (githubMatch.Success) LinkGitHub = githubMatch.Groups[1].Value;

                            var releasesMatch = Regex.Match(trimmed, @"link_releases:\s*""?([^""\r\n]+)""?");
                            if (releasesMatch.Success) LinkReleases = releasesMatch.Groups[1].Value;

                            var websiteMatch = Regex.Match(trimmed, @"link_website:\s*""?([^""\r\n]+)""?");
                            if (websiteMatch.Success)
                            {
                                var websiteUrl = websiteMatch.Groups[1].Value;
                                if (!websiteUrl.Contains("ds-labs", StringComparison.OrdinalIgnoreCase))
                                {
                                    LinkWebsite = websiteUrl;
                                }
                            }

                            var docsMatch = Regex.Match(trimmed, @"link_docs:\s*""?([^""\r\n]+)""?");
                            if (docsMatch.Success) LinkDocs = docsMatch.Groups[1].Value;

                            var orgLinkMatch = Regex.Match(trimmed, @"link_organization:\s*""?([^""\r\n]+)""?");
                            if (orgLinkMatch.Success) LinkOrganization = orgLinkMatch.Groups[1].Value;

                            var orgNameMatch = Regex.Match(trimmed, @"organization_name:\s*""?([^""\r\n]+)""?");
                            if (orgNameMatch.Success) OrganizationName = orgNameMatch.Groups[1].Value;

                            var orgTaglineMatch = Regex.Match(trimmed, @"organization_tagline:\s*""?([^""\r\n]+)""?");
                            if (orgTaglineMatch.Success) OrganizationTagline = orgTaglineMatch.Groups[1].Value;

                            var appDescMatch = Regex.Match(trimmed, @"app_description:\s*""?([^""\r\n]+)""?");
                            if (appDescMatch.Success) AppDescription = appDescMatch.Groups[1].Value;

                            var donationMatch = Regex.Match(trimmed, @"link_donation:\s*""?([^""\r\n]+)""?");
                            if (donationMatch.Success) LinkDonation = donationMatch.Groups[1].Value;

                            var divyMatch = Regex.Match(trimmed, @"link_contributor_divy:\s*""?([^""\r\n]+)""?");
                            if (divyMatch.Success) LinkContributorDivy = divyMatch.Groups[1].Value;

                            var sahajMatch = Regex.Match(trimmed, @"link_contributor_sahaj:\s*""?([^""\r\n]+)""?");
                            if (sahajMatch.Success) LinkContributorSahaj = sahajMatch.Groups[1].Value;

                            var helperJohnMatch = Regex.Match(trimmed, @"link_helper_johndinglesin:\s*""?([^""\r\n]+)""?");
                            if (helperJohnMatch.Success) LinkHelperJohndinglesin = helperJohnMatch.Groups[1].Value;

                            var helperMingsiMatch = Regex.Match(trimmed, @"link_helper_mingsiamz:\s*""?([^""\r\n]+)""?");
                            if (helperMingsiMatch.Success) LinkHelperMingsiAmz = helperMingsiMatch.Groups[1].Value;

                            var helperVeneitoMatch = Regex.Match(trimmed, @"link_helper_veneito:\s*""?([^""\r\n]+)""?");
                            if (helperVeneitoMatch.Success) LinkHelperVeneito = helperVeneitoMatch.Groups[1].Value;

                            var nexviceMatch = Regex.Match(trimmed, @"link_donator_nexvice:\s*""?([^""\r\n]+)""?");
                            if (nexviceMatch.Success) LinkDonatorNexVice = nexviceMatch.Groups[1].Value;

                            var playitWebMatch = Regex.Match(trimmed, @"link_playit_website:\s*""?([^""\r\n]+)""?");
                            if (playitWebMatch.Success) LinkPlayitWebsite = playitWebMatch.Groups[1].Value;

                            var playitSetupMatch = Regex.Match(trimmed, @"link_playit_setup:\s*""?([^""\r\n]+)""?");
                            if (playitSetupMatch.Success) LinkPlayitSetup = playitSetupMatch.Groups[1].Value;

                            var playitAgentsMatch = Regex.Match(trimmed, @"link_playit_agents:\s*""?([^""\r\n]+)""?");
                            if (playitAgentsMatch.Success) LinkPlayitAgents = playitAgentsMatch.Groups[1].Value;

                            var pMojangManifest = Regex.Match(trimmed, @"provider_mojang_manifest:\s*""?([^""\r\n]+)""?");
                            if (pMojangManifest.Success) ProviderMojangManifest = TrustedUrl(pMojangManifest.Groups[1].Value) ?? ProviderMojangManifest;

                            var pMojangProfiles = Regex.Match(trimmed, @"provider_mojang_profiles:\s*""?([^""\r\n]+)""?");
                            if (pMojangProfiles.Success) ProviderMojangProfiles = TrustedUrl(pMojangProfiles.Groups[1].Value) ?? ProviderMojangProfiles;

                            var pPaperMc = Regex.Match(trimmed, @"provider_papermc_api:\s*""?([^""\r\n]+)""?");
                            if (pPaperMc.Success) ProviderPaperMcApi = TrustedUrl(pPaperMc.Groups[1].Value) ?? ProviderPaperMcApi;

                            var pPurpur = Regex.Match(trimmed, @"provider_purpur_api:\s*""?([^""\r\n]+)""?");
                            if (pPurpur.Success) ProviderPurpurApi = TrustedUrl(pPurpur.Groups[1].Value) ?? ProviderPurpurApi;

                            var pFabricMeta = Regex.Match(trimmed, @"provider_fabric_meta:\s*""?([^""\r\n]+)""?");
                            if (pFabricMeta.Success) ProviderFabricMeta = TrustedUrl(pFabricMeta.Groups[1].Value) ?? ProviderFabricMeta;

                            var pForgeMeta = Regex.Match(trimmed, @"provider_forge_meta:\s*""?([^""\r\n]+)""?");
                            if (pForgeMeta.Success) ProviderForgeMeta = TrustedUrl(pForgeMeta.Groups[1].Value) ?? ProviderForgeMeta;

                            var pForgePromos = Regex.Match(trimmed, @"provider_forge_promotions:\s*""?([^""\r\n]+)""?");
                            if (pForgePromos.Success) ProviderForgePromotions = TrustedUrl(pForgePromos.Groups[1].Value) ?? ProviderForgePromotions;

                            var pForgeMaven = Regex.Match(trimmed, @"provider_forge_maven:\s*""?([^""\r\n]+)""?");
                            if (pForgeMaven.Success) ProviderForgeMaven = TrustedUrl(pForgeMaven.Groups[1].Value) ?? ProviderForgeMaven;

                            var pNeoForgeMeta = Regex.Match(trimmed, @"provider_neoforge_meta:\s*""?([^""\r\n]+)""?");
                            if (pNeoForgeMeta.Success) ProviderNeoForgeMeta = TrustedUrl(pNeoForgeMeta.Groups[1].Value) ?? ProviderNeoForgeMeta;

                            var pNeoForgeMaven = Regex.Match(trimmed, @"provider_neoforge_maven:\s*""?([^""\r\n]+)""?");
                            if (pNeoForgeMaven.Success) ProviderNeoForgeMaven = TrustedUrl(pNeoForgeMaven.Groups[1].Value) ?? ProviderNeoForgeMaven;

                            var pBedrock = Regex.Match(trimmed, @"provider_bedrock_kittizz:\s*""?([^""\r\n]+)""?");
                            if (pBedrock.Success) ProviderBedrockKittizz = TrustedUrl(pBedrock.Groups[1].Value) ?? ProviderBedrockKittizz;

                            var pPocketmine = Regex.Match(trimmed, @"provider_pocketmine_releases:\s*""?([^""\r\n]+)""?");
                            if (pPocketmine.Success) ProviderPocketmineReleases = TrustedUrl(pPocketmine.Groups[1].Value) ?? ProviderPocketmineReleases;

                            var pPhp = Regex.Match(trimmed, @"provider_php_releases:\s*""?([^""\r\n]+)""?");
                            if (pPhp.Success) ProviderPhpReleases = TrustedUrl(pPhp.Groups[1].Value) ?? ProviderPhpReleases;

                            var pAdoptium = Regex.Match(trimmed, @"provider_adoptium_api:\s*""?([^""\r\n]+)""?");
                            if (pAdoptium.Success) ProviderAdoptiumApi = TrustedUrl(pAdoptium.Groups[1].Value) ?? ProviderAdoptiumApi;

                            var pModrinth = Regex.Match(trimmed, @"provider_modrinth_api:\s*""?([^""\r\n]+)""?");
                            if (pModrinth.Success) ProviderModrinthApi = TrustedUrl(pModrinth.Groups[1].Value) ?? ProviderModrinthApi;

                            var pCurseForge = Regex.Match(trimmed, @"provider_curseforge_api:\s*""?([^""\r\n]+)""?");
                            if (pCurseForge.Success) ProviderCurseForgeApi = TrustedUrl(pCurseForge.Groups[1].Value) ?? ProviderCurseForgeApi;

                            var pCurseForgeCdn = Regex.Match(trimmed, @"provider_curseforge_cdn:\s*""?([^""\r\n]+)""?");
                            if (pCurseForgeCdn.Success) ProviderCurseForgeCdn = TrustedUrl(pCurseForgeCdn.Groups[1].Value) ?? ProviderCurseForgeCdn;

                            var pPlayit = Regex.Match(trimmed, @"provider_playit_api:\s*""?([^""\r\n]+)""?");
                            if (pPlayit.Success) ProviderPlayitApi = TrustedUrl(pPlayit.Groups[1].Value) ?? ProviderPlayitApi;

                            var pPlayitStatus = Regex.Match(trimmed, @"provider_playit_status:\s*""?([^""\r\n]+)""?");
                            if (pPlayitStatus.Success) ProviderPlayitStatus = TrustedUrl(pPlayitStatus.Groups[1].Value) ?? ProviderPlayitStatus;

                            var pGeyser = Regex.Match(trimmed, @"provider_geyser_api:\s*""?([^""\r\n]+)""?");
                            if (pGeyser.Success) ProviderGeyserApi = TrustedUrl(pGeyser.Groups[1].Value) ?? ProviderGeyserApi;

                            var hcPlayit = Regex.Match(trimmed, @"health_check_playit:\s*""?([^""\r\n]+)""?");
                            if (hcPlayit.Success) HealthCheckPlayit = TrustedUrl(hcPlayit.Groups[1].Value) ?? HealthCheckPlayit;

                            var hcAdoptium = Regex.Match(trimmed, @"health_check_adoptium:\s*""?([^""\r\n]+)""?");
                            if (hcAdoptium.Success) HealthCheckAdoptium = TrustedUrl(hcAdoptium.Groups[1].Value) ?? HealthCheckAdoptium;

                            var hcModrinth = Regex.Match(trimmed, @"health_check_modrinth:\s*""?([^""\r\n]+)""?");
                            if (hcModrinth.Success) HealthCheckModrinth = TrustedUrl(hcModrinth.Groups[1].Value) ?? HealthCheckModrinth;

                            var bCloudflaredUrl = Regex.Match(trimmed, @"binary_cloudflared_download_url:\s*""?([^""\r\n]+)""?");
                            if (bCloudflaredUrl.Success) BinaryCloudflaredDownloadUrl = TrustedUrl(bCloudflaredUrl.Groups[1].Value) ?? BinaryCloudflaredDownloadUrl;

                            var bCloudflaredSha = Regex.Match(trimmed, @"binary_cloudflared_sha256:\s*""?([^""\r\n]+)""?");
                            if (bCloudflaredSha.Success) BinaryCloudflaredSha256 = bCloudflaredSha.Groups[1].Value;
                        }
                    }

                    // Drop untrusted entries (userinfo, http, malformed) item-by-item so a single
                    // poisoned URL in the config cannot redirect auth/telemetry/download traffic,
                    // while still applying the trusted ones. Only replace the built-in defaults
                    // when at least one trusted entry survives — an all-poisoned list keeps the
                    // known-good defaults rather than leaving no fallback at all.
                    var trustedAuthProxies = authProxies.Where(AppConfig.IsTrustedConfigUrl).ToList();
                    if (trustedAuthProxies.Count > 0) AuthProxies = trustedAuthProxies;

                    var trustedTelemetryProxies = telemetryProxies.Where(AppConfig.IsTrustedConfigUrl).ToList();
                    if (trustedTelemetryProxies.Count > 0) TelemetryProxies = trustedTelemetryProxies;

                    var trustedDiscordApiUrls = discordApiUrls.Where(AppConfig.IsTrustedConfigUrl).ToList();
                    if (trustedDiscordApiUrls.Count > 0) DiscordApiUrls = trustedDiscordApiUrls;

                    var trustedDownloadMirrors = downloadMirrors.Where(AppConfig.IsTrustedConfigUrl).ToList();
                    if (trustedDownloadMirrors.Count > 0) DownloadMirrorTunnels = trustedDownloadMirrors;

                    var configuredMavenMirrors = ParseUrlList(content, "download_maven_mirrors");
                    if (configuredMavenMirrors != null)
                    {
                        var trustedMavenMirrors = configuredMavenMirrors.Where(AppConfig.IsTrustedConfigUrl).ToList();
                        if (trustedMavenMirrors.Count > 0)
                        {
                            DownloadMavenMirrors = trustedMavenMirrors;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PocketMC AppConfig parse error: {ex}");
                }
            }
        }

        public static async Task<bool> RefreshRemoteConfigAsync(HttpClient? httpClient = null, CancellationToken cancellationToken = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(7));

                HttpClient client = httpClient ?? _defaultHttpClient.Value;

                using var request = new HttpRequestMessage(HttpMethod.Get, RemoteConfigUrl);

                // Force CDN to revalidate with the origin server instead of serving a cached copy.
                // - Cache-Control: no-cache tells the CDN not to serve stale content.
                // - Pragma: no-cache is the HTTP/1.0 equivalent for older proxies.
                // - If-None-Match with an empty ETag forces a full 200 response instead of a 304.
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
                request.Headers.TryAddWithoutValidation("Pragma", "no-cache");
                request.Headers.TryAddWithoutValidation("If-None-Match", "\"\"");

                // GitHub API requires a User-Agent header and the raw content Accept header
                // to return the file contents directly instead of the JSON metadata envelope.
                request.Headers.TryAddWithoutValidation("User-Agent", $"PocketMC.Desktop/{AppVersion.Replace(" ", "_")}");
                request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github.v3.raw");

                var response = await client.SendAsync(request, cts.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    string yaml = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    if (TryValidateRemoteConfigYaml(yaml, out string? rejection))
                    {
                        ParseYamlContent(yaml, preserveLocalVersion: true);

                        // Save to local config file
                        try
                        {
                            string configPath = GetConfigFilePath();
                            string? dir = Path.GetDirectoryName(configPath);
                            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                            {
                                Directory.CreateDirectory(dir);
                            }
                            File.WriteAllText(configPath, yaml);
                        }
                        catch (Exception configEx)
                        {
                            Debug.WriteLine($"Failed to write remote config to local file: {configEx}");
                        }

                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                // Silently fallback on any network error, timeout, or offline state
                Debug.WriteLine($"PocketMC AppConfig remote refresh failed (offline fallback active): {ex.Message}");
            }

            return false;
        }

        /// <summary>Reads a simple YAML list section such as "download_maven_mirrors:".</summary>
        private static List<string>? ParseUrlList(string content, string key)
        {
            var result = new List<string>();
            bool collecting = false;
            foreach (var rawLine in content.Split('\n'))
            {
                var trimmed = rawLine.Split('#')[0].Trim();
                if (string.IsNullOrWhiteSpace(trimmed)) continue;

                if (trimmed.StartsWith(key + ":", StringComparison.Ordinal))
                {
                    collecting = true;
                    continue;
                }

                if (!collecting) continue;
                if (!trimmed.StartsWith("-", StringComparison.Ordinal)) break;

                var match = Regex.Match(trimmed, "-\\s*\"?([^\"\\r\\n]+)\"?");
                if (match.Success) result.Add(match.Groups[1].Value.Trim());
            }

            return result.Count > 0 ? result : null;
        }

        private static Stream? OpenConfigStream()
        {
            var candidates = new List<Assembly?>();
            candidates.Add(Assembly.GetEntryAssembly());
            candidates.Add(typeof(AppConfig).Assembly);

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                candidates.Add(assembly);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var assembly in candidates)
            {
                if (assembly == null || assembly.IsDynamic)
                {
                    continue;
                }

                string? assemblyKey = assembly.FullName;
                if (string.IsNullOrWhiteSpace(assemblyKey) || !seen.Add(assemblyKey))
                {
                    continue;
                }

                try
                {
                    var stream = assembly.GetManifestResourceStream(ConfigResourceName);
                    if (stream != null)
                    {
                        return stream;
                    }
                }
                catch (Exception ex)
                {
                    // Some runtime-generated assemblies cannot expose manifest resources.
                    Debug.WriteLine($"PocketMC AppConfig skipped assembly resource lookup for {assembly.FullName}: {ex}");
                }
            }

            return null;
        }
    }
}
