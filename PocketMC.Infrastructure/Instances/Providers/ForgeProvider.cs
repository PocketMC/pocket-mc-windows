using PocketMC.Infrastructure.Instances.Providers;
using PocketMC.Application.Interfaces.Instances;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using PocketMC.Domain.Models;

using PocketMC.Infrastructure.Instances;

using PocketMC.Infrastructure.Java;

namespace PocketMC.Infrastructure.Instances.Providers;

public class ForgeProvider : IServerSoftwareProvider
{
    private readonly HttpClient _httpClient;
    private readonly DownloaderService _downloader;

    public string DisplayName => "Forge";

    public ForgeProvider(HttpClient httpClient, DownloaderService downloader)
    {
        _httpClient = httpClient;
        _downloader = downloader;
    }

    public async Task<List<MinecraftVersion>> GetAvailableVersionsAsync()
    {
        string metadataUrl = PocketMC.Infrastructure.Configuration.AppConfig.ProviderForgeMeta;
        var response = await ProviderMetaCache.GetObjectAsync(_httpClient, metadataUrl);

        var mcToLoaders = new Dictionary<string, List<ModLoaderVersion>>();
        var minVersion = new Version(1, 7, 10);

        if (response != null && response.TryGetPropertyValue("versions", out var versionsNode) && versionsNode is JsonArray versionsArray)
        {
            foreach (var node in versionsArray)
            {
                if (node is JsonObject vObj)
                {
                    string? version = vObj["version"]?.ToString();
                    bool isRecommended = vObj["recommended"]?.GetValue<bool>() ?? false;

                    if (string.IsNullOrEmpty(version)) continue;

                    string mcVersion = "";
                    if (vObj.TryGetPropertyValue("requires", out var requiresNode) && requiresNode is JsonArray requiresArray)
                    {
                        foreach (var req in requiresArray)
                        {
                            if (req is JsonObject reqObj && reqObj["uid"]?.ToString() == "net.minecraft")
                            {
                                mcVersion = reqObj["equals"]?.ToString() ?? "";
                                break;
                            }
                        }
                    }

                    if (string.IsNullOrEmpty(mcVersion)) continue;
                    if (!JavaRuntimeResolver.TryParseVersion(mcVersion, out var parsedVersion) || parsedVersion < minVersion)
                        continue;

                    if (!mcToLoaders.ContainsKey(mcVersion))
                        mcToLoaders[mcVersion] = new List<ModLoaderVersion>();

                    mcToLoaders[mcVersion].Add(new ModLoaderVersion
                    {
                        Version = version,
                        IsStable = isRecommended || !version.Contains("-beta")
                    });
                }
            }
        }

        var result = new List<MinecraftVersion>();
        foreach (var kvp in mcToLoaders)
        {
            result.Add(new GameVersionWithLoaders
            {
                Id = kvp.Key,
                Type = "release",
                ReleaseTime = DateTime.MinValue,
                LoaderVersions = kvp.Value.OrderByDescending(l => l.IsStable).ThenByDescending(l => l.Version, new VersionStringComparer()).ToList()
            });
        }

        return result
            .OrderByDescending(v =>
            {
                var parts = v.Id.Split('.');
                long total = 0;
                for (int i = 0; i < Math.Min(parts.Length, 3); i++)
                {
                    if (long.TryParse(parts[i], out var p))
                        total += p * (long)Math.Pow(1000, 2 - i);
                }
                return total;
            })
            .ToList();
    }

    public async Task<List<ModLoaderVersion>> GetBuildsAsync(string versionId)
    {
        string metadataUrl = PocketMC.Infrastructure.Configuration.AppConfig.ProviderForgeMeta;
        var response = await ProviderMetaCache.GetObjectAsync(_httpClient, metadataUrl);

        var loaders = new List<ModLoaderVersion>();

        if (response != null && response.TryGetPropertyValue("versions", out var versionsNode) && versionsNode is JsonArray versionsArray)
        {
            foreach (var node in versionsArray)
            {
                if (node is JsonObject vObj)
                {
                    string? version = vObj["version"]?.ToString();
                    bool isRecommended = vObj["recommended"]?.GetValue<bool>() ?? false;

                    if (string.IsNullOrEmpty(version)) continue;

                    string mcVersion = "";
                    if (vObj.TryGetPropertyValue("requires", out var requiresNode) && requiresNode is JsonArray requiresArray)
                    {
                        foreach (var req in requiresArray)
                        {
                            if (req is JsonObject reqObj && reqObj["uid"]?.ToString() == "net.minecraft")
                            {
                                mcVersion = reqObj["equals"]?.ToString() ?? "";
                                break;
                            }
                        }
                    }

                    if (string.Equals(mcVersion, versionId, StringComparison.OrdinalIgnoreCase))
                    {
                        loaders.Add(new ModLoaderVersion
                        {
                            Version = version,
                            IsStable = isRecommended
                        });
                    }
                }
            }
        }

        return loaders;
    }

    public async Task<string> DownloadSoftwareAsync(string mcVersion, string destinationPath, string? loaderVersion = null, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string forgeVersion = string.IsNullOrEmpty(loaderVersion) 
            ? await GetLatestForgeVersionAsync(mcVersion) 
            : loaderVersion;
        await DownloadForgeJarAsync(mcVersion, forgeVersion, destinationPath, progress, cancellationToken);
        
        return forgeVersion;
    }

    public async Task DownloadForgeJarAsync(string mcVersion, string forgeVersion, string destinationPath, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        // Build the download URL for the installer
        string baseMaven = PocketMC.Infrastructure.Configuration.AppConfig.ProviderForgeMaven;
        string url = $"{baseMaven}/{mcVersion}-{forgeVersion}/forge-{mcVersion}-{forgeVersion}-installer.jar";

        // NOTE: Forge installers need to be RUN to generate the server.
        // For now, we download the installer. The instance launch logic will need to handle the "installation" step.
        // Pin the installer against the first-party published SHA-1 so a jar served through a
        // third-party mirror is still verified against the authoritative bytes.
        await NeoForgeProvider.DownloadVerifiedInstallerAsync(_httpClient, url, _downloader, destinationPath, progress, cancellationToken);
    }

    private async Task<string> GetLatestForgeVersionAsync(string mcVersion)
    {
        string promosUrl = PocketMC.Infrastructure.Configuration.AppConfig.ProviderForgePromotions;
        var response = await ProviderMetaCache.GetObjectAsync(_httpClient, promosUrl);
        if (response != null && response.TryGetPropertyValue("promos", out var promosNode) && promosNode is JsonObject promos)
        {
            // Format: "1.20.1-recommended": "47.2.0"
            if (promos.TryGetPropertyValue($"{mcVersion}-recommended", out var rec) && !string.IsNullOrWhiteSpace(rec?.ToString()))
                return rec!.ToString();

            if (promos.TryGetPropertyValue($"{mcVersion}-latest", out var lat) && !string.IsNullOrWhiteSpace(lat?.ToString()))
                return lat!.ToString();
        }

        // Returning "latest" would silently build a URL that never exists.
        throw new InvalidOperationException(
            $"Forge does not publish a build for Minecraft {mcVersion}. Pick another version or supply a loader version.");
    }
}

