using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Mods;
using PocketMC.Domain.Models;
using PocketMC.Domain.Storage;

namespace PocketMC.Infrastructure.Marketplace;

public sealed record ResourcePackSelection(
    string DownloadUrl,
    string Sha1Hash,
    string FileName,
    string DisplayName,
    string? Provider = null,
    string? ProjectId = null,
    string? VersionId = null,
    string? VersionName = null,
    string? MinecraftVersion = null,
    string? IconUrl = null);

public sealed record LocalResourcePackLookupResult(
    DataPackLocalMetadata LocalMetadata,
    string? Sha1Hash,
    ResourcePackSelection? MatchedSelection,
    string? ErrorReason);

public sealed class ServerResourcePackState
{
    public bool IsEnabled { get; set; } = true;
    public string DownloadUrl { get; set; } = "";
    public string Sha1Hash { get; set; } = "";
    public string FileName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Provider { get; set; }
    public string? ProjectId { get; set; }
    public string? VersionId { get; set; }
    public string? VersionName { get; set; }
    public string? MinecraftVersion { get; set; }
    public string? IconUrl { get; set; }

    [JsonIgnore]
    public bool IsTracked =>
        !string.IsNullOrWhiteSpace(Provider) &&
        !Provider.Equals("Custom URL", StringComparison.OrdinalIgnoreCase) &&
        !Provider.Equals("Manual", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(ProjectId);
}

/// <summary>
/// Manages single-slot Java server resource pack provenance, enable/disable toggling,
/// marketplace enrichment, updates, and <c>server.properties</c> synchronization.
/// </summary>
public sealed class ServerResourcePackService
{
    public const string ManifestFileName = "resourcepack_manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Regex ModrinthCdnPattern = new(
        @"/data/(?<projectId>[^/]+)/versions/(?<versionId>[^/]+)/(?<fileName>[^/?#]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly IReadOnlyList<IAddonProvider> _providers;

    public ServerResourcePackService(IEnumerable<IAddonProvider> providers)
    {
        _providers = providers?.ToList() ?? [];
    }

    private IAddonProvider? Provider(string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : _providers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public ServerResourcePackState? LoadState(string serverDir)
    {
        string propsPath = Path.Combine(serverDir, "server.properties");
        var props = ServerPropertiesParser.Read(propsPath);
        string activeUrl = props.GetValueOrDefault("resource-pack")?.Trim() ?? "";
        string activeSha1 = props.GetValueOrDefault("resource-pack-sha1")?.Trim() ?? "";

        var stored = ReadManifest(serverDir);

        if (!string.IsNullOrEmpty(activeUrl))
        {
            if (stored != null && string.Equals(stored.DownloadUrl, activeUrl, StringComparison.OrdinalIgnoreCase))
            {
                stored.IsEnabled = true;
                if (string.IsNullOrWhiteSpace(stored.Sha1Hash) && !string.IsNullOrWhiteSpace(activeSha1))
                {
                    stored.Sha1Hash = activeSha1;
                }
                return stored;
            }

            return BuildStateFromUrl(activeUrl, activeSha1, isEnabled: true);
        }

        // Preserve saved disabled state so users can toggle back on without losing configuration.
        if (stored != null && !stored.IsEnabled && !string.IsNullOrWhiteSpace(stored.DownloadUrl))
        {
            return stored;
        }

        return null;
    }

    public async Task<ServerResourcePackState?> LoadStateAsync(string serverDir) =>
        await Task.Run(() => LoadState(serverDir));

    public async Task<ServerResourcePackState> ApplySelectionAsync(
        string serverDir,
        ResourcePackSelection selection,
        bool enabled = true,
        Action<string, string>? syncProperty = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ct.ThrowIfCancellationRequested();

        string url = selection.DownloadUrl?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("Resource pack download URL is missing.");
        }

        string fileName = !string.IsNullOrWhiteSpace(selection.FileName)
            ? selection.FileName
            : ExtractFileNameFromUrl(url);
        string displayName = !string.IsNullOrWhiteSpace(selection.DisplayName)
            ? selection.DisplayName
            : Path.GetFileNameWithoutExtension(fileName);

        var (inferredProvider, inferredProjectId, inferredVersionId) = ParseKnownUrl(url);
        string? provider = !string.IsNullOrWhiteSpace(selection.Provider) ? selection.Provider : inferredProvider;
        string? projectId = !string.IsNullOrWhiteSpace(selection.ProjectId) ? selection.ProjectId : inferredProjectId;
        string? versionId = !string.IsNullOrWhiteSpace(selection.VersionId) ? selection.VersionId : inferredVersionId;

        var state = new ServerResourcePackState
        {
            IsEnabled = enabled,
            DownloadUrl = url,
            Sha1Hash = selection.Sha1Hash?.Trim() ?? "",
            FileName = fileName,
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? url : displayName,
            Provider = string.IsNullOrWhiteSpace(provider) ? "Custom URL" : provider,
            ProjectId = projectId,
            VersionId = versionId,
            VersionName = selection.VersionName,
            MinecraftVersion = selection.MinecraftVersion,
            IconUrl = selection.IconUrl
        };

        await SaveManifestAsync(serverDir, state, ct);
        WriteResourcePackProperties(serverDir, enabled ? state.DownloadUrl : "", enabled ? state.Sha1Hash : "", syncProperty);
        return state;
    }

    public async Task<ServerResourcePackState> SetEnabledAsync(
        string serverDir,
        bool enabled,
        Action<string, string>? syncProperty = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var state = LoadState(serverDir)
            ?? throw new InvalidOperationException("No resource pack is configured.");

        state.IsEnabled = enabled;
        await SaveManifestAsync(serverDir, state, ct);
        WriteResourcePackProperties(serverDir, enabled ? state.DownloadUrl : "", enabled ? state.Sha1Hash : "", syncProperty);
        return state;
    }

    public async Task RemoveAsync(
        string serverDir,
        Action<string, string>? syncProperty = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string manifestPath = Path.Combine(serverDir, ManifestFileName);
        if (File.Exists(manifestPath))
        {
            File.Delete(manifestPath);
        }

        WriteResourcePackProperties(serverDir, "", "", syncProperty);
        await Task.CompletedTask;
    }

    public async Task<(bool Enriched, ServerResourcePackState? State)> EnrichIfNeededAsync(
        string serverDir,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var state = LoadState(serverDir);
        if (state == null || string.IsNullOrWhiteSpace(state.DownloadUrl))
        {
            return (false, state);
        }

        if (state.IsTracked &&
            !string.IsNullOrWhiteSpace(state.DisplayName) &&
            !string.IsNullOrWhiteSpace(state.VersionName) &&
            !string.IsNullOrWhiteSpace(state.IconUrl))
        {
            return (false, state);
        }

        var (inferredProvider, inferredProjectId, inferredVersionId) = ParseKnownUrl(state.DownloadUrl);
        string? providerName = !string.IsNullOrWhiteSpace(state.Provider) && !state.Provider.Equals("Custom URL", StringComparison.OrdinalIgnoreCase)
            ? state.Provider
            : inferredProvider;
        string? projectId = !string.IsNullOrWhiteSpace(state.ProjectId) ? state.ProjectId : inferredProjectId;
        string? versionId = !string.IsNullOrWhiteSpace(state.VersionId) ? state.VersionId : inferredVersionId;

        var provider = Provider(providerName);
        if (provider == null || string.IsNullOrWhiteSpace(projectId))
        {
            return (false, state);
        }

        bool changed = false;
        if (!string.Equals(state.Provider, provider.Name, StringComparison.OrdinalIgnoreCase))
        {
            state.Provider = provider.Name;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(state.ProjectId) && !string.IsNullOrWhiteSpace(projectId))
        {
            state.ProjectId = projectId;
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(state.VersionId) && !string.IsNullOrWhiteSpace(versionId))
        {
            state.VersionId = versionId;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(state.IconUrl) || string.IsNullOrWhiteSpace(state.DisplayName) || state.DisplayName == Path.GetFileNameWithoutExtension(state.FileName))
        {
            var projectInfo = await provider.GetProjectInfoAsync(projectId);
            ct.ThrowIfCancellationRequested();
            if (projectInfo != null)
            {
                if (!string.IsNullOrWhiteSpace(projectInfo.Title) && !string.Equals(state.DisplayName, projectInfo.Title, StringComparison.Ordinal))
                {
                    state.DisplayName = projectInfo.Title;
                    changed = true;
                }
                if (!string.IsNullOrWhiteSpace(projectInfo.IconUrl) && string.IsNullOrWhiteSpace(state.IconUrl))
                {
                    state.IconUrl = projectInfo.IconUrl;
                    changed = true;
                }
            }
        }

        if ((string.IsNullOrWhiteSpace(state.VersionName) || string.IsNullOrWhiteSpace(state.MinecraftVersion)) && !string.IsNullOrWhiteSpace(versionId))
        {
            var version = await provider.GetVersionByIdAsync(versionId);
            ct.ThrowIfCancellationRequested();
            if (version != null)
            {
                string? verName = !string.IsNullOrWhiteSpace(version.VersionNumber) ? version.VersionNumber : version.Name;
                if (!string.IsNullOrWhiteSpace(verName) && string.IsNullOrWhiteSpace(state.VersionName))
                {
                    state.VersionName = verName;
                    changed = true;
                }
                if (!string.IsNullOrWhiteSpace(version.MatchedMinecraftVersion) && string.IsNullOrWhiteSpace(state.MinecraftVersion))
                {
                    state.MinecraftVersion = version.MatchedMinecraftVersion;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            await SaveManifestAsync(serverDir, state, ct);
        }

        return (changed, state);
    }

    public async Task<AddonUpdateCheckResultModel> CheckUpdateDetailedAsync(
        string serverDir,
        string mcVersion,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (_, state) = await EnrichIfNeededAsync(serverDir, ct);
        if (state == null)
        {
            return new AddonUpdateCheckResultModel
            {
                Status = AddonUpdateStatus.UnknownSource,
                Message = "No resource pack is configured."
            };
        }

        if (!state.IsTracked)
        {
            return new AddonUpdateCheckResultModel
            {
                Status = AddonUpdateStatus.UnknownSource,
                Message = "This resource pack was configured from a custom URL and cannot be checked on a marketplace."
            };
        }

        var provider = Provider(state.Provider);
        if (provider == null)
        {
            return new AddonUpdateCheckResultModel
            {
                Status = AddonUpdateStatus.UnsupportedProvider,
                Message = $"Update checks are not supported for provider '{state.Provider}'."
            };
        }

        try
        {
            string normalizedMc = mcVersion == "*" ? "" : (mcVersion ?? "");
            var latest = await provider.GetLatestVersionAsync(state.ProjectId!, normalizedMc, Array.Empty<string>());
            var warnings = latest?.Warnings?.ToList() ?? new List<string>();

            if (latest == null && !string.IsNullOrWhiteSpace(normalizedMc))
            {
                latest = await provider.GetLatestVersionAsync(state.ProjectId!, "", Array.Empty<string>());
                if (latest != null)
                {
                    warnings = latest.Warnings?.ToList() ?? new List<string>();
                    const string versionWarning = "May not officially support current server version";
                    if (!warnings.Contains(versionWarning, StringComparer.OrdinalIgnoreCase))
                    {
                        warnings.Add(versionWarning);
                    }
                }
            }

            ct.ThrowIfCancellationRequested();

            if (latest == null)
            {
                return new AddonUpdateCheckResultModel
                {
                    Status = AddonUpdateStatus.ProviderError,
                    Message = "Could not retrieve version information from the provider."
                };
            }

            string releaseType = string.IsNullOrWhiteSpace(latest.ReleaseType) ? "release" : latest.ReleaseType;
            if (!releaseType.Equals("release", StringComparison.OrdinalIgnoreCase))
            {
                string releaseWarning = $"This update is marked as a '{releaseType}' build.";
                if (!warnings.Contains(releaseWarning, StringComparer.OrdinalIgnoreCase))
                {
                    warnings.Add(releaseWarning);
                }
            }

            bool isUpdateAvailable = !string.IsNullOrWhiteSpace(state.VersionId)
                ? !string.Equals(latest.Id, state.VersionId, StringComparison.OrdinalIgnoreCase)
                : !string.Equals(latest.DownloadUrl, state.DownloadUrl, StringComparison.OrdinalIgnoreCase);

            string latestVersionLabel = !string.IsNullOrWhiteSpace(latest.VersionNumber)
                ? latest.VersionNumber!
                : (!string.IsNullOrWhiteSpace(latest.Name) ? latest.Name : latest.Id);

            var info = new AddonUpdateInfo
            {
                LatestVersionId = latest.Id,
                LatestVersionName = latestVersionLabel,
                LatestFileName = latest.FileName,
                LatestDownloadUrl = latest.DownloadUrl,
                ProjectTitle = !string.IsNullOrWhiteSpace(latest.ProjectTitle) ? latest.ProjectTitle : state.DisplayName,
                Hash = latest.Sha1Hash ?? latest.Hash,
                HashType = !string.IsNullOrWhiteSpace(latest.Sha1Hash) ? "sha1" : latest.HashType,
                ReleaseType = releaseType,
                Warnings = warnings
            };

            return new AddonUpdateCheckResultModel
            {
                Status = isUpdateAvailable ? AddonUpdateStatus.UpdateAvailable : AddonUpdateStatus.UpToDate,
                Message = isUpdateAvailable ? $"Update available: {latestVersionLabel}" : "Up to date",
                UpdateInfo = info
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AddonUpdateCheckResultModel
            {
                Status = AddonUpdateStatus.ProviderError,
                Message = $"Update check failed: {ex.Message}"
            };
        }
    }

    public async Task<ServerResourcePackState> ApplyUpdateAsync(
        string serverDir,
        AddonUpdateCheckResult updateInfo,
        string mcVersion,
        Action<string, string>? syncProperty = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updateInfo);
        if (string.IsNullOrWhiteSpace(updateInfo.LatestDownloadUrl))
        {
            throw new InvalidOperationException("Resource pack update info is missing the download URL.");
        }

        var existing = LoadState(serverDir)
            ?? throw new InvalidOperationException("No resource pack is configured.");

        string? sha1 = string.Equals(updateInfo.HashType, "sha1", StringComparison.OrdinalIgnoreCase)
            ? updateInfo.Hash
            : null;
        string fileName = !string.IsNullOrWhiteSpace(updateInfo.LatestFileName)
            ? updateInfo.LatestFileName
            : ExtractFileNameFromUrl(updateInfo.LatestDownloadUrl);

        existing.DownloadUrl = updateInfo.LatestDownloadUrl;
        existing.Sha1Hash = sha1 ?? "";
        existing.FileName = fileName;
        if (!string.IsNullOrWhiteSpace(updateInfo.ProjectTitle))
        {
            existing.DisplayName = updateInfo.ProjectTitle;
        }
        if (!string.IsNullOrWhiteSpace(updateInfo.LatestVersionId))
        {
            existing.VersionId = updateInfo.LatestVersionId;
        }
        if (!string.IsNullOrWhiteSpace(updateInfo.LatestVersionName))
        {
            existing.VersionName = updateInfo.LatestVersionName;
        }
        if (!string.IsNullOrWhiteSpace(mcVersion) && mcVersion != "*")
        {
            existing.MinecraftVersion = mcVersion;
        }

        await SaveManifestAsync(serverDir, existing, ct);
        if (existing.IsEnabled)
        {
            WriteResourcePackProperties(serverDir, existing.DownloadUrl, existing.Sha1Hash, syncProperty);
        }

        return existing;
    }

    /// <summary>
    /// Inspects a local resource pack archive using <see cref="DataPackMetadataReader"/> and attempts
    /// exact SHA-1 identification via Modrinth so its public CDN download URL can be used in <c>server.properties</c>.
    /// </summary>
    public async Task<LocalResourcePackLookupResult> InspectLocalArchiveAsync(
        string localZipPath,
        ModrinthService? modrinth,
        string? mcVersion = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var localMeta = DataPackMetadataReader.Read(localZipPath, isFolder: false);
        if (!localMeta.IsArchiveValid)
        {
            return new LocalResourcePackLookupResult(localMeta, null, null, "Corrupt or unreadable archive.");
        }

        string sha1;
        try
        {
            using var sha = System.Security.Cryptography.SHA1.Create();
            await using var stream = new FileStream(localZipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            byte[] hash = await sha.ComputeHashAsync(stream, ct);
            sha1 = Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new LocalResourcePackLookupResult(localMeta, null, null, ex.Message);
        }

        if (modrinth == null)
        {
            return new LocalResourcePackLookupResult(localMeta, sha1, null, null);
        }

        try
        {
            var matched = await modrinth.GetVersionsByHashesAsync(new[] { sha1 }, "sha1");
            ct.ThrowIfCancellationRequested();
            if (!matched.TryGetValue(sha1, out var modrinthVersion))
            {
                return new LocalResourcePackLookupResult(localMeta, sha1, null, null);
            }

            var file = modrinthVersion.Files.FirstOrDefault(f =>
                    f.Hashes.TryGetValue("sha1", out string? h) && h.Equals(sha1, StringComparison.OrdinalIgnoreCase))
                ?? modrinthVersion.Files.FirstOrDefault(f => f.IsPrimary)
                ?? modrinthVersion.Files.FirstOrDefault();

            if (file == null || string.IsNullOrWhiteSpace(file.Url))
            {
                return new LocalResourcePackLookupResult(localMeta, sha1, null, null);
            }

            var project = await modrinth.GetProjectInfoAsync(modrinthVersion.ProjectId);
            ct.ThrowIfCancellationRequested();

            string fileName = !string.IsNullOrWhiteSpace(file.FileName)
                ? file.FileName
                : Path.GetFileName(localZipPath);
            string displayName = !string.IsNullOrWhiteSpace(project?.Title)
                ? project!.Title
                : Path.GetFileNameWithoutExtension(fileName);
            string? versionName = !string.IsNullOrWhiteSpace(modrinthVersion.VersionNumber)
                ? modrinthVersion.VersionNumber
                : (!string.IsNullOrWhiteSpace(modrinthVersion.Name) ? modrinthVersion.Name : null);
            string? resolvedMc = !string.IsNullOrWhiteSpace(mcVersion) && mcVersion != "*"
                ? mcVersion
                : modrinthVersion.GameVersions.FirstOrDefault();

            var selection = new ResourcePackSelection(
                DownloadUrl: file.Url,
                Sha1Hash: sha1,
                FileName: fileName,
                DisplayName: displayName,
                Provider: "Modrinth",
                ProjectId: modrinthVersion.ProjectId,
                VersionId: modrinthVersion.Id,
                VersionName: versionName,
                MinecraftVersion: resolvedMc,
                IconUrl: project?.IconUrl);

            return new LocalResourcePackLookupResult(localMeta, sha1, selection, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new LocalResourcePackLookupResult(localMeta, sha1, null, ex.Message);
        }
    }

    private ServerResourcePackState BuildStateFromUrl(string url, string sha1, bool isEnabled)
    {
        var (provider, projectId, versionId) = ParseKnownUrl(url);
        string fileName = ExtractFileNameFromUrl(url);
        string displayName = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(displayName))
        {
            displayName = url;
        }

        return new ServerResourcePackState
        {
            IsEnabled = isEnabled,
            DownloadUrl = url,
            Sha1Hash = sha1,
            FileName = fileName,
            DisplayName = displayName,
            Provider = provider ?? "Custom URL",
            ProjectId = projectId,
            VersionId = versionId
        };
    }

    private static (string? Provider, string? ProjectId, string? VersionId) ParseKnownUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Host.EndsWith("modrinth.com", StringComparison.OrdinalIgnoreCase))
        {
            var match = ModrinthCdnPattern.Match(uri.AbsolutePath);
            if (match.Success)
            {
                return (
                    "Modrinth",
                    Uri.UnescapeDataString(match.Groups["projectId"].Value),
                    Uri.UnescapeDataString(match.Groups["versionId"].Value));
            }
        }

        return (null, null, null);
    }

    private static string ExtractFileNameFromUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            string file = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (!string.IsNullOrWhiteSpace(file))
            {
                return file;
            }
        }
        return url;
    }

    private static void WriteResourcePackProperties(
        string serverDir,
        string url,
        string sha1,
        Action<string, string>? syncProperty)
    {
        string propsPath = Path.Combine(serverDir, "server.properties");
        var props = ServerPropertiesParser.Read(propsPath);
        props["resource-pack"] = url;
        props["resource-pack-sha1"] = sha1;
        ServerPropertiesParser.Write(propsPath, props);
        syncProperty?.Invoke("resource-pack", url);
        syncProperty?.Invoke("resource-pack-sha1", sha1);
    }

    private ServerResourcePackState? ReadManifest(string serverDir)
    {
        string manifestPath = Path.Combine(serverDir, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(manifestPath);
            return JsonSerializer.Deserialize<ServerResourcePackState>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static async Task SaveManifestAsync(string serverDir, ServerResourcePackState state, CancellationToken ct)
    {
        string manifestPath = Path.Combine(serverDir, ManifestFileName);
        string json = JsonSerializer.Serialize(state, JsonOptions);
        await FileUtils.AtomicWriteAllTextAsync(manifestPath, json, cancellationToken: ct);
    }
}
