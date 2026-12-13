using PocketMC.Infrastructure.Instances.Providers;
using PocketMC.Application.Interfaces.Instances;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using PocketMC.Domain.Models;

using PocketMC.Infrastructure.Instances;

namespace PocketMC.Infrastructure.Instances.Providers;

public class NeoForgeProvider : IServerSoftwareProvider
{
    private readonly HttpClient _httpClient;
    private readonly DownloaderService _downloader;

    public string DisplayName => "NeoForge";

    public NeoForgeProvider(HttpClient httpClient, DownloaderService downloader)
    {
        _httpClient = httpClient;
        _downloader = downloader;
    }

    public async Task<List<MinecraftVersion>> GetAvailableVersionsAsync()
    {
        string metadataUrl = PocketMC.Infrastructure.Configuration.AppConfig.ProviderNeoForgeMeta;
        var response = await ProviderMetaCache.GetObjectAsync(_httpClient, metadataUrl);

        var mcToLoaders = new Dictionary<string, List<ModLoaderVersion>>();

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
        string metadataUrl = PocketMC.Infrastructure.Configuration.AppConfig.ProviderNeoForgeMeta;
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
        string targetVersion;
        if (!string.IsNullOrEmpty(loaderVersion))
        {
            targetVersion = loaderVersion;
        }
        else
        {
            var versions = await GetAvailableVersionsAsync();
            var mcv = versions.FirstOrDefault(v => v.Id == mcVersion) as GameVersionWithLoaders;
            var latest = mcv?.LoaderVersions.FirstOrDefault();

            if (latest == null)
                throw new Exception($"No NeoForge versions found for Minecraft {mcVersion}");
                
            targetVersion = latest.Version;
        }

        await DownloadNeoForgeJarAsync(mcVersion, targetVersion, destinationPath, progress, cancellationToken);
        
        return targetVersion;
    }

    public async Task DownloadNeoForgeJarAsync(string mcVersion, string neoforgeVersion, string destinationPath, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string baseMaven = PocketMC.Infrastructure.Configuration.AppConfig.ProviderNeoForgeMaven;
        string url = $"{baseMaven}/{neoforgeVersion}/neoforge-{neoforgeVersion}-installer.jar";
        await DownloadVerifiedInstallerAsync(_httpClient, url, _downloader, destinationPath, progress, cancellationToken);
    }

    /// <summary>
    /// Downloads a Forge/NeoForge installer jar, pinning it against the first-party published
    /// SHA-1 when that sidecar is reachable. The digest is always fetched from the origin maven
    /// host, so a jar served through a third-party mirror is still verified against the
    /// authoritative bytes. When the sidecar is unavailable (origin blocked), the download
    /// proceeds without a pin rather than failing — the mirror exists for exactly that case.
    /// </summary>
    internal static async Task DownloadVerifiedInstallerAsync(
        HttpClient sidecarHttp,
        string installerUrl,
        DownloaderService downloader,
        string destinationPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        string? expectedSha1 = await MavenInstallerIntegrity.ResolveInstallerSha1Async(sidecarHttp, installerUrl, cancellationToken);

        await downloader.DownloadFileAsync(
            installerUrl,
            destinationPath,
            expectedSha1,
            expectedSha1 == null ? null : "sha1",
            progress,
            cancellationToken);
    }
}

