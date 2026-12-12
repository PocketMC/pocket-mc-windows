using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Mods;
using PocketMC.Domain.Models;
using PocketMC.Domain.Security;
using PocketMC.Domain.Storage;

namespace PocketMC.Infrastructure.Marketplace;

public sealed record LocalDataPackLookupResult(
    string? MatchedProvider,
    MarketplaceVersion? MatchedVersion,
    MarketplaceProjectInfo? MatchedProject,
    List<ResolvedDependency> ResolvedDependencies,
    DataPackEntry? DuplicateEntry,
    string? DuplicateReason,
    DataPackInnerIdentity InnerIdentity);

/// <summary>Installs, resolves dependencies for, and updates Java data packs from Modrinth/CurseForge, tracking provenance in the add-on manifest.</summary>
public sealed class DataPackInstallService
{
    private readonly IReadOnlyList<IAddonProvider> _providers;
    private readonly MarketplaceFileInstaller _installer;
    private readonly AddonManifestService _manifest;
    private readonly AddonManifestService? _addonManifest;

    public DataPackInstallService(
        IEnumerable<IAddonProvider> providers,
        MarketplaceFileInstaller installer,
        AddonManifestService manifest,
        AddonManifestService? addonManifest = null)
    {
        _providers = providers.ToList();
        _installer = installer;
        _manifest = manifest;
        _addonManifest = addonManifest;
    }

    private IAddonProvider? Provider(string name) =>
        _providers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolves the selected data pack and its transitive dependencies (including companion resource packs and engine-aware mod/plugin dependencies).</summary>
    public async Task<List<ResolvedDependency>> ResolveDependenciesAsync(
        string serverDir,
        string worldDir,
        string providerName,
        string projectId,
        string mcVersion,
        string? currentResourcePackUrl = null,
        EngineCompatibility? serverCompatibility = null,
        CancellationToken ct = default)
    {
        var provider = Provider(providerName) ?? throw new InvalidOperationException($"Unknown provider '{providerName}'.");
        string normalizedMc = Normalize(mcVersion);
        var manifest = await _manifest.LoadManifestAsync(serverDir);
        var addonManifest = _addonManifest != null ? await _addonManifest.LoadManifestAsync(serverDir) : null;
        var worldPacks = DataPackLibrary.List(worldDir);

        var results = new List<ResolvedDependency>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await ResolveRecursiveAsync(
            provider,
            serverDir,
            worldDir,
            projectId,
            versionId: null,
            normalizedMc,
            currentResourcePackUrl,
            serverCompatibility,
            manifest,
            addonManifest,
            worldPacks,
            results,
            visited,
            DependencyType.Required,
            isRoot: true,
            ct);

        return results;
    }

    /// <summary>
    /// Inspects a local <c>.zip</c> data pack before copying: reads inner metadata, performs an instant Modrinth
    /// SHA-1 hash lookup when available, detects duplicates by manifest/inner identity/filename, and resolves
    /// any declared Modrinth dependencies with full server compatibility awareness.
    /// </summary>
    public async Task<LocalDataPackLookupResult> InspectLocalDataPackAsync(
        string serverDir,
        string worldDir,
        string localZipPath,
        string mcVersion,
        string? currentResourcePackUrl = null,
        EngineCompatibility? serverCompatibility = null,
        ModrinthService? modrinth = null,
        CancellationToken ct = default)
    {
        var innerIdentity = DataPackMetadataReader.ReadInnerIdentity(localZipPath, isFolder: false);
        var manifest = await _manifest.LoadManifestAsync(serverDir);
        var worldPacks = DataPackLibrary.List(worldDir);

        modrinth ??= Provider("Modrinth") as ModrinthService;
        MarketplaceVersion? matchedVersion = null;
        MarketplaceProjectInfo? matchedProject = null;
        string? sha1 = null;

        if (modrinth != null && File.Exists(localZipPath))
        {
            try
            {
                sha1 = await ComputeSha1HexAsync(localZipPath, ct);
                matchedVersion = await modrinth.GetVersionByHashAsync(sha1, "sha1", new[] { "datapack" });
                if (matchedVersion != null)
                {
                    matchedVersion.Hash ??= sha1;
                    matchedVersion.HashType ??= "sha1";
                    matchedVersion.Sha1Hash ??= sha1;
                    if (!string.IsNullOrWhiteSpace(matchedVersion.ProjectId))
                    {
                        matchedProject = await modrinth.GetProjectInfoAsync(matchedVersion.ProjectId);
                    }
                }
            }
            catch
            {
                // Best-effort offline/rate-limit fallback: continue with local metadata.
            }
        }

        (DataPackEntry? duplicateEntry, string? duplicateReason) = FindDuplicateInstalledPack(
            localZipPath,
            innerIdentity,
            matchedVersion,
            matchedProject,
            manifest,
            worldPacks);

        var resolvedDeps = new List<ResolvedDependency>();
        if (matchedVersion != null && matchedVersion.Dependencies.Count > 0 && modrinth != null)
        {
            var addonManifest = _addonManifest != null ? await _addonManifest.LoadManifestAsync(serverDir) : null;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(matchedVersion.ProjectId))
            {
                visited.Add(matchedVersion.ProjectId.Trim());
            }

            string normalizedMc = Normalize(mcVersion);
            foreach (var dep in matchedVersion.Dependencies)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(dep.ProjectId)) continue;
                if (dep.Type == DependencyType.Embedded) continue;

                if (dep.Type == DependencyType.Incompatible)
                {
                    await CheckIncompatibleDependencyAsync(modrinth, serverDir, dep.ProjectId, manifest, addonManifest, worldPacks, resolvedDeps);
                    continue;
                }

                await ResolveRecursiveAsync(
                    modrinth,
                    serverDir,
                    worldDir,
                    dep.ProjectId,
                    dep.VersionId,
                    normalizedMc,
                    currentResourcePackUrl,
                    serverCompatibility,
                    manifest,
                    addonManifest,
                    worldPacks,
                    resolvedDeps,
                    visited,
                    dep.Type,
                    isRoot: false,
                    ct);
            }
        }

        return new LocalDataPackLookupResult(
            matchedVersion != null ? "Modrinth" : null,
            matchedVersion,
            matchedProject,
            resolvedDeps,
            duplicateEntry,
            duplicateReason,
            innerIdentity);
    }

    /// <summary>Records a Modrinth-matched local data pack immediately in <c>datapack_manifest.json</c>.</summary>
    public Task RegisterLocalModrinthMatchAsync(
        string serverDir,
        string installedFileName,
        MarketplaceVersion version,
        MarketplaceProjectInfo? projectInfo,
        string serverMcVersion)
    {
        ArgumentNullException.ThrowIfNull(version);

        string? versionLabel = !string.IsNullOrWhiteSpace(version.VersionNumber)
            ? version.VersionNumber
            : (string.IsNullOrWhiteSpace(version.Name) ? null : version.Name);

        string? mcVer = !string.IsNullOrWhiteSpace(version.MatchedMinecraftVersion)
            ? version.MatchedMinecraftVersion
            : (string.IsNullOrWhiteSpace(Normalize(serverMcVersion)) ? null : Normalize(serverMcVersion));

        return _manifest.RegisterInstallAsync(
            serverDir,
            "Modrinth",
            version.ProjectId,
            version.Id,
            installedFileName,
            projectInfo?.Title ?? version.ProjectTitle,
            projectInfo?.IconUrl ?? version.IconUrl,
            version.Name,
            projectInfo?.ClientSide ?? version.ClientSide,
            projectInfo?.ServerSide ?? version.ServerSide,
            version.Sha1Hash ?? version.Hash,
            version.Sha1Hash != null ? "sha1" : version.HashType,
            mcVer,
            "datapack",
            downloadUrl: version.DownloadUrl,
            projectSlug: projectInfo?.Slug,
            versionName: versionLabel);
    }

    private static (DataPackEntry? Entry, string? Reason) FindDuplicateInstalledPack(
        string localZipPath,
        DataPackInnerIdentity candidateIdentity,
        MarketplaceVersion? matchedVersion,
        MarketplaceProjectInfo? matchedProject,
        AddonManifest manifest,
        IReadOnlyList<DataPackEntry> worldPacks)
    {
        if (matchedVersion != null && !string.IsNullOrWhiteSpace(matchedVersion.ProjectId))
        {
            var byProject = manifest.Entries.FirstOrDefault(e =>
                e.Provider.Equals("Modrinth", StringComparison.OrdinalIgnoreCase) &&
                e.ProjectId.Equals(matchedVersion.ProjectId, StringComparison.OrdinalIgnoreCase));
            if (byProject != null)
            {
                var pack = worldPacks.FirstOrDefault(p => p.Name.Equals(byProject.FileName, StringComparison.OrdinalIgnoreCase));
                if (pack != null)
                {
                    return (pack, $"same project ({byProject.ProjectTitle ?? matchedProject?.Title ?? matchedVersion.ProjectTitle})");
                }
            }
        }

        string? candidateTitle = matchedProject?.Title ?? matchedVersion?.ProjectTitle ?? candidateIdentity.BundledDisplayName;
        string? candidateSlug = matchedProject?.Slug ?? candidateIdentity.BundledModId;
        if (!string.IsNullOrWhiteSpace(candidateTitle) || !string.IsNullOrWhiteSpace(candidateSlug))
        {
            var byManifestMeta = manifest.Entries.FirstOrDefault(e =>
                (!string.IsNullOrWhiteSpace(candidateTitle) && e.ProjectTitle != null && e.ProjectTitle.Equals(candidateTitle, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(candidateSlug) && e.ProjectSlug != null && e.ProjectSlug.Equals(candidateSlug, StringComparison.OrdinalIgnoreCase)));
            if (byManifestMeta != null)
            {
                var pack = worldPacks.FirstOrDefault(p => p.Name.Equals(byManifestMeta.FileName, StringComparison.OrdinalIgnoreCase));
                if (pack != null)
                {
                    return (pack, $"same project ({byManifestMeta.ProjectTitle ?? byManifestMeta.ProjectSlug})");
                }
            }
        }

        bool hasInnerSignals = !string.IsNullOrWhiteSpace(candidateIdentity.PackId) ||
                               !string.IsNullOrWhiteSpace(candidateIdentity.BundledModId) ||
                               candidateIdentity.Namespaces.Count > 0;
        if (hasInnerSignals)
        {
            foreach (var existingPack in worldPacks)
            {
                var installedIdentity = DataPackMetadataReader.ReadInnerIdentity(existingPack.Path, existingPack.IsFolder);
                if (DataPackMetadataReader.AreSamePackIdentity(candidateIdentity, installedIdentity, out string reason))
                {
                    return (existingPack, reason);
                }
            }
        }

        string localFileName = Path.GetFileName(localZipPath);
        var byFileName = worldPacks.FirstOrDefault(p => p.Name.Equals(localFileName, StringComparison.OrdinalIgnoreCase));
        if (byFileName != null)
        {
            return (byFileName, "same file name");
        }

        return (null, null);
    }

    /// <summary>Installs the latest compatible version and returns the installed file name.</summary>
    public async Task<string> InstallAsync(string serverDir, string worldDir, string providerName, string projectId,
        string mcVersion, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var provider = Provider(providerName) ?? throw new InvalidOperationException($"Unknown provider '{providerName}'.");
        var version = await provider.GetLatestVersionAsync(projectId, Normalize(mcVersion), Loaders(providerName))
            ?? throw new InvalidOperationException("No compatible data pack version was found.");
        return await InstallVersionAsync(serverDir, worldDir, providerName, version, mcVersion, replacing: null, progress, ct);
    }

    /// <summary>Installs a pre-resolved data pack version, optionally replacing an already-installed copy while preserving enabled/disabled state.</summary>
    public async Task<string> InstallResolvedVersionAsync(
        string serverDir,
        string worldDir,
        string providerName,
        MarketplaceVersion version,
        string mcVersion,
        bool allowOverwrite = false,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(version);

        string? replacing = null;
        bool wasEnabled = true;

        if (allowOverwrite)
        {
            var worldPacks = DataPackLibrary.List(worldDir);
            var existingEntry = (await _manifest.LoadManifestAsync(serverDir)).Entries
                .FirstOrDefault(e => e.Provider.Equals(providerName, StringComparison.OrdinalIgnoreCase) &&
                                     e.ProjectId.Equals(version.ProjectId, StringComparison.OrdinalIgnoreCase));

            var existingPack = existingEntry != null
                ? worldPacks.FirstOrDefault(p => p.Name.Equals(existingEntry.FileName, StringComparison.OrdinalIgnoreCase))
                : null;
            existingPack ??= worldPacks.FirstOrDefault(p => p.Name.Equals(version.FileName, StringComparison.OrdinalIgnoreCase));

            if (existingPack != null)
            {
                replacing = existingPack.Name;
                wasEnabled = existingPack.IsEnabled;
            }
        }

        return await InstallWithReplacementAsync(serverDir, worldDir, providerName, version, mcVersion, replacing, wasEnabled, progress, ct);
    }

    /// <summary>Installs a pre-resolved dependency entry as a data pack, preserving enabled/disabled state if replacing.</summary>
    public Task<string> InstallResolvedDependencyAsync(
        string serverDir,
        string worldDir,
        ResolvedDependency item,
        string mcVersion,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var version = new MarketplaceVersion
        {
            Id = item.VersionId ?? string.Empty,
            Name = item.VersionName,
            VersionNumber = item.VersionName,
            ProjectId = item.ProjectId,
            ProjectTitle = item.ProjectTitle,
            FileName = item.FileName,
            DownloadUrl = item.DownloadUrl,
            Hash = item.Hash,
            HashType = item.HashType,
            Sha1Hash = item.Sha1Hash,
            ReleaseType = item.ReleaseType,
            IconUrl = item.IconUrl
        };

        return InstallResolvedVersionAsync(
            serverDir,
            worldDir,
            item.Provider,
            version,
            mcVersion,
            allowOverwrite: item.IsAlreadyInstalled,
            progress,
            ct);
    }

    /// <summary>Installs a resolved server mod or plugin dependency into mods/ or plugins/, validates it for server use, and records it in addon_manifest.json.</summary>
    public Task<string> InstallModOrPluginDependencyAsync(
        string serverDir,
        ResolvedDependency item,
        EngineCompatibility compat,
        string mcVersion,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default) =>
        DependencyResolverService.InstallResolvedAddonCoreAsync(
            _installer,
            _addonManifest,
            serverDir,
            item,
            compat,
            mcVersion,
            progress,
            ct);

    /// <summary>Returns the newer version when the tracked pack is out of date, otherwise null.</summary>
    public async Task<MarketplaceVersion?> CheckUpdateAsync(string serverDir, string fileName, string mcVersion, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var entry = (await _manifest.LoadManifestAsync(serverDir)).Entries
            .FirstOrDefault(e => e.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        var provider = entry == null ? null : Provider(entry.Provider);
        if (entry == null || provider == null) return null;

        ct.ThrowIfCancellationRequested();
        var latest = await provider.GetLatestVersionAsync(entry.ProjectId, Normalize(mcVersion), Loaders(entry.Provider));
        return latest != null && latest.Id != entry.VersionId ? latest : null;
    }

    /// <summary>
    /// Performs a detailed update check for an installed data pack against Modrinth or CurseForge,
    /// mirroring <see cref="PocketMC.Infrastructure.Mods.AddonUpdateCheckService"/> with compatibility fallback warnings.
    /// </summary>
    public async Task<AddonUpdateCheckResultModel> CheckUpdateDetailedAsync(
        string serverDir,
        string fileName,
        string mcVersion,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var entry = (await _manifest.LoadManifestAsync(serverDir)).Entries
            .FirstOrDefault(e => e.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));

        if (entry == null ||
            string.IsNullOrWhiteSpace(entry.Provider) ||
            entry.Provider.Equals("Manual", StringComparison.OrdinalIgnoreCase) ||
            entry.Provider.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
        {
            return new AddonUpdateCheckResultModel
            {
                Status = AddonUpdateStatus.UnknownSource,
                Message = "This data pack was not installed from a known marketplace."
            };
        }

        var provider = Provider(entry.Provider);
        if (provider == null)
        {
            return new AddonUpdateCheckResultModel
            {
                Status = AddonUpdateStatus.UnsupportedProvider,
                Message = $"Update checks are not supported for provider '{entry.Provider}'."
            };
        }

        try
        {
            string normalizedMc = Normalize(mcVersion);
            var loaders = Loaders(entry.Provider);
            var latest = await provider.GetLatestVersionAsync(entry.ProjectId, normalizedMc, loaders);
            var warnings = latest?.Warnings?.ToList() ?? new List<string>();

            if (latest == null && !string.IsNullOrWhiteSpace(normalizedMc))
            {
                latest = await provider.GetLatestVersionAsync(entry.ProjectId, "", loaders);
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

            bool isUpdateAvailable = !string.Equals(latest.Id, entry.VersionId, StringComparison.OrdinalIgnoreCase);
            string latestVersionLabel = !string.IsNullOrWhiteSpace(latest.VersionNumber)
                ? latest.VersionNumber!
                : (!string.IsNullOrWhiteSpace(latest.Name) ? latest.Name : latest.Id);

            var info = new AddonUpdateInfo
            {
                LatestVersionId = latest.Id,
                LatestVersionName = latestVersionLabel,
                LatestFileName = latest.FileName,
                LatestDownloadUrl = latest.DownloadUrl,
                ProjectTitle = !string.IsNullOrWhiteSpace(latest.ProjectTitle) ? latest.ProjectTitle : (entry.ProjectTitle ?? entry.DisplayName),
                Hash = latest.Hash,
                HashType = latest.HashType,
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

    /// <summary>Applies a checked data pack update using the shared <see cref="AddonUpdateCheckResult"/> model.</summary>
    public async Task<string> UpdateFromCheckResultAsync(
        string serverDir,
        string worldDir,
        string oldFileName,
        AddonUpdateCheckResult updateInfo,
        string mcVersion,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(updateInfo);
        if (string.IsNullOrWhiteSpace(updateInfo.LatestDownloadUrl) || string.IsNullOrWhiteSpace(updateInfo.LatestFileName))
        {
            throw new InvalidOperationException("Update info is incomplete — missing download URL or filename.");
        }

        var entry = (await _manifest.LoadManifestAsync(serverDir)).Entries
            .FirstOrDefault(e => e.FileName.Equals(oldFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("This data pack was not installed from a marketplace.");

        var version = new MarketplaceVersion
        {
            Id = updateInfo.LatestVersionId ?? "",
            Name = updateInfo.LatestVersionName ?? updateInfo.LatestVersionId ?? "",
            VersionNumber = updateInfo.LatestVersionName,
            ProjectId = entry.ProjectId,
            ProjectTitle = updateInfo.ProjectTitle ?? entry.ProjectTitle ?? entry.DisplayName ?? oldFileName,
            FileName = updateInfo.LatestFileName,
            DownloadUrl = updateInfo.LatestDownloadUrl,
            Hash = updateInfo.Hash,
            HashType = updateInfo.HashType,
            Sha1Hash = string.Equals(updateInfo.HashType, "sha1", StringComparison.OrdinalIgnoreCase) ? updateInfo.Hash : null,
            ReleaseType = updateInfo.ReleaseType,
            Warnings = updateInfo.Warnings?.ToList() ?? new List<string>(),
            IconUrl = entry.IconUrl,
            SelectedLoader = "datapack",
            MatchedMinecraftVersion = Normalize(mcVersion)
        };

        return await UpdateAsync(serverDir, worldDir, oldFileName, version, mcVersion, progress, ct);
    }

    /// <summary>Returns tracked manifest metadata keyed by installed file name (case-insensitive).</summary>
    public Dictionary<string, AddonManifestEntry> GetTrackedMetadata(string serverDir)
    {
        var result = new Dictionary<string, AddonManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _manifest.LoadManifest(serverDir).Entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.FileName))
            {
                result[entry.FileName] = entry;
            }
        }
        return result;
    }

    /// <summary>
    /// Enriches untracked <c>.zip</c> data packs (and tracked Modrinth entries missing version/icon metadata)
    /// via Modrinth SHA-1 file-hash lookup. Returns true when any manifest entry was added or updated.
    /// </summary>
    public async Task<bool> SyncAndEnrichManifestAsync(
        string serverDir,
        string worldDir,
        ModrinthService? modrinth,
        CancellationToken ct = default)
    {
        if (modrinth == null) return false;

        var worldPacks = DataPackLibrary.List(worldDir);
        if (worldPacks.Count == 0) return false;

        var manifestEntries = (await _manifest.LoadManifestAsync(serverDir)).Entries
            .ToDictionary(e => e.FileName, StringComparer.OrdinalIgnoreCase);

        var hashToEntry = new Dictionary<string, DataPackEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var pack in worldPacks)
        {
            ct.ThrowIfCancellationRequested();
            if (pack.IsFolder || !File.Exists(pack.Path)) continue;

            manifestEntries.TryGetValue(pack.Name, out var existing);
            bool needsEnrich = existing == null ||
                (existing.Provider.Equals("Modrinth", StringComparison.OrdinalIgnoreCase) &&
                 (string.IsNullOrWhiteSpace(existing.VersionName) ||
                  string.IsNullOrWhiteSpace(existing.IconUrl) ||
                  string.IsNullOrWhiteSpace(existing.ProjectTitle)));

            if (!needsEnrich) continue;

            try
            {
                string sha1 = await ComputeSha1HexAsync(pack.Path, ct);
                hashToEntry[sha1] = pack;
            }
            catch
            {
                // Ignore unreadable files during best-effort enrichment.
            }
        }

        if (hashToEntry.Count == 0) return false;

        var matched = await modrinth.GetVersionsByHashesAsync(hashToEntry.Keys, "sha1");
        if (matched.Count == 0) return false;

        bool changed = false;
        foreach (var (hash, modrinthVersion) in matched)
        {
            ct.ThrowIfCancellationRequested();
            if (!hashToEntry.TryGetValue(hash, out var pack)) continue;

            var projectInfo = await modrinth.GetProjectInfoAsync(modrinthVersion.ProjectId);
            var file = modrinthVersion.Files.FirstOrDefault(f =>
                    f.Hashes.TryGetValue("sha1", out string? h) && h.Equals(hash, StringComparison.OrdinalIgnoreCase))
                ?? modrinthVersion.Files.FirstOrDefault(f => f.IsPrimary)
                ?? modrinthVersion.Files.FirstOrDefault();

            string? versionLabel = !string.IsNullOrWhiteSpace(modrinthVersion.VersionNumber)
                ? modrinthVersion.VersionNumber
                : (string.IsNullOrWhiteSpace(modrinthVersion.Name) ? null : modrinthVersion.Name);

            await _manifest.RegisterInstallAsync(
                serverDir,
                "Modrinth",
                modrinthVersion.ProjectId,
                modrinthVersion.Id,
                pack.Name,
                projectInfo?.Title ?? modrinthVersion.Name,
                projectInfo?.IconUrl,
                modrinthVersion.Name,
                projectInfo?.ClientSide,
                projectInfo?.ServerSide,
                hash,
                "sha1",
                modrinthVersion.GameVersions.FirstOrDefault(),
                "datapack",
                file?.Url,
                projectInfo?.Slug,
                versionLabel);
            changed = true;
        }

        return changed;
    }

    private static async Task<string> ComputeSha1HexAsync(string filePath, CancellationToken ct)
    {
        using var sha1 = System.Security.Cryptography.SHA1.Create();
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await sha1.ComputeHashAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>"Provider:ProjectId" keys of tracked packs whose file is still in the world.</summary>
    public HashSet<string> InstalledKeys(string serverDir, string worldDir)
    {
        var files = DataPackLibrary.List(worldDir).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _manifest.LoadManifest(serverDir).Entries
            .Where(e => files.Contains(e.FileName))
            .Select(e => $"{e.Provider}:{e.ProjectId}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Removes tracked manifest provenance for a file name (e.g. when replaced by a local import).</summary>
    public Task UnregisterByFileNameAsync(string serverDir, string fileName) =>
        _manifest.UnregisterByFileNameAsync(serverDir, fileName);

    /// <summary>Deletes a data pack and its manifest entry.</summary>
    public async Task RemoveAsync(string serverDir, string worldDir, string fileName)
    {
        DataPackLibrary.Remove(worldDir, fileName);
        await _manifest.UnregisterByFileNameAsync(serverDir, fileName);
    }

    /// <summary>Installs <paramref name="latest"/> over the tracked pack, keeping its enabled/disabled state.</summary>
    public async Task<string> UpdateAsync(string serverDir, string worldDir, string oldFileName, MarketplaceVersion latest,
        string mcVersion, IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        var entry = (await _manifest.LoadManifestAsync(serverDir)).Entries
            .FirstOrDefault(e => e.FileName.Equals(oldFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("This data pack was not installed from a marketplace.");
        bool wasEnabled = DataPackLibrary.List(worldDir).FirstOrDefault(p => p.Name == oldFileName)?.IsEnabled ?? true;

        return await InstallWithReplacementAsync(serverDir, worldDir, entry.Provider, latest, mcVersion, oldFileName, wasEnabled, progress, ct);
    }

    private async Task<string> InstallWithReplacementAsync(
        string serverDir,
        string worldDir,
        string providerName,
        MarketplaceVersion version,
        string mcVersion,
        string? replacing,
        bool wasEnabled,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        string newName = await InstallVersionAsync(serverDir, worldDir, providerName, version, mcVersion, replacing, progress, ct);
        if (!string.IsNullOrEmpty(replacing))
        {
            if (!newName.Equals(replacing, StringComparison.OrdinalIgnoreCase))
            {
                DataPackLibrary.Remove(worldDir, replacing);
            }
            else if (!wasEnabled)
            {
                string? staleDisabled = PathSafety.ValidateContainedPath(Path.Combine(worldDir, DataPackLibrary.DisabledFolder), replacing);
                if (staleDisabled != null && File.Exists(staleDisabled))
                {
                    File.Delete(staleDisabled);
                }
            }
        }
        if (!wasEnabled)
        {
            DataPackLibrary.SetEnabled(worldDir, newName, false);
        }
        return newName;
    }

    private async Task<string> InstallVersionAsync(string serverDir, string worldDir, string providerName,
        MarketplaceVersion version, string mcVersion, string? replacing, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        string name = MarketplaceFileNameSanitizer.RequireSafeFileName(version.FileName);
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Data packs must be .zip files.");
        // Only the pack being updated may be replaced in place; anything else with the same name is a different pack.
        if (!name.Equals(replacing, StringComparison.OrdinalIgnoreCase) && DataPackLibrary.List(worldDir).Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"A data pack named '{name}' already exists in this world.");
        string dest = PathSafety.ValidateContainedPath(Path.Combine(worldDir, DataPackLibrary.ActiveFolder), name)
            ?? throw new InvalidOperationException("Unsafe data pack file name.");

        string? versionLabel = !string.IsNullOrWhiteSpace(version.VersionNumber)
            ? version.VersionNumber
            : (string.IsNullOrWhiteSpace(version.Name) ? null : version.Name);

        await _installer.InstallAsync(version.DownloadUrl, dest, version.Hash, version.HashType, progress, ct);
        await _manifest.RegisterInstallAsync(serverDir, providerName, version.ProjectId, version.Id, name,
            version.ProjectTitle, version.IconUrl, version.Name, fileHash: version.Hash, fileHashType: version.HashType,
            minecraftVersion: Normalize(mcVersion), downloadUrl: version.DownloadUrl, versionName: versionLabel);
        return name;
    }

    private async Task ResolveRecursiveAsync(
        IAddonProvider provider,
        string serverDir,
        string worldDir,
        string projectId,
        string? versionId,
        string mcVersion,
        string? currentResourcePackUrl,
        EngineCompatibility? serverCompatibility,
        AddonManifest manifest,
        AddonManifest? addonManifest,
        IReadOnlyList<DataPackEntry> worldPacks,
        List<ResolvedDependency> results,
        HashSet<string> visited,
        DependencyType depType,
        bool isRoot,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string normalizedId = projectId.Trim();
        if (string.IsNullOrEmpty(normalizedId)) return;

        var existing = results.FirstOrDefault(r =>
            r.ProjectId.Equals(normalizedId, StringComparison.OrdinalIgnoreCase) ||
            (r.IdAlias != null && r.IdAlias.Equals(normalizedId, StringComparison.OrdinalIgnoreCase)));

        if (existing != null)
        {
            PromoteOptionalToRequired(existing, depType);
            return;
        }

        if (!visited.Add(normalizedId)) return;

        MarketplaceProjectInfo? projectInfo = isRoot ? null : await provider.GetProjectInfoAsync(normalizedId);
        string? projectType = projectInfo?.ProjectType?.ToLowerInvariant();

        if (!isRoot && projectType == "resourcepack")
        {
            await ResolveResourcePackDependencyAsync(
                provider,
                normalizedId,
                versionId,
                mcVersion,
                currentResourcePackUrl,
                projectInfo,
                results,
                visited,
                depType);
            return;
        }

        if (!isRoot && projectType is "mod" or "plugin" or "modpack" or "shader")
        {
            MarketplaceVersion? dualPackVersion = projectType is "mod" or "plugin"
                ? await ResolveDataPackVersionAsync(provider, normalizedId, versionId, mcVersion)
                : null;

            if (dualPackVersion == null || !dualPackVersion.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (projectType is "mod" or "plugin" && CanServerInstallAddonType(serverCompatibility, projectType))
                {
                    await ResolveModOrPluginDependencyAsync(
                        provider,
                        serverDir,
                        normalizedId,
                        versionId,
                        projectType,
                        mcVersion,
                        projectInfo,
                        manifest,
                        addonManifest,
                        worldPacks,
                        serverCompatibility!,
                        results,
                        visited,
                        depType,
                        ct);
                    return;
                }

                AddNonDataPackDependencyNotice(
                    provider.Name,
                    serverDir,
                    normalizedId,
                    projectType,
                    projectInfo,
                    addonManifest,
                    serverCompatibility,
                    results,
                    depType);
                return;
            }

            await FinalizeDataPackResolutionAsync(
                provider,
                serverDir,
                worldDir,
                normalizedId,
                dualPackVersion,
                mcVersion,
                currentResourcePackUrl,
                serverCompatibility,
                manifest,
                addonManifest,
                worldPacks,
                results,
                visited,
                depType,
                isRoot,
                ct);
            return;
        }

        MarketplaceVersion? version = await ResolveDataPackVersionAsync(provider, normalizedId, versionId, mcVersion);

        if (!isRoot && version != null && string.Equals(version.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase))
        {
            AddResolvedResourcePackEntry(
                provider.Name,
                normalizedId,
                version,
                currentResourcePackUrl,
                results,
                visited,
                depType);
            return;
        }

        if (version == null)
        {
            projectInfo ??= await provider.GetProjectInfoAsync(normalizedId);
            string notFoundMessage = FormatNotFoundMessage("Data Pack", mcVersion);
            results.Add(new ResolvedDependency
            {
                ProjectId = normalizedId,
                ProjectTitle = projectInfo?.Title ?? normalizedId,
                Type = depType,
                Error = isRoot || depType == DependencyType.Required ? notFoundMessage : null,
                Warning = !isRoot && depType != DependencyType.Required ? notFoundMessage : null,
                IsAlreadyInstalled = false,
                IsCheckboxEnabled = false,
                IsSelected = false,
                IconUrl = projectInfo?.IconUrl,
                Provider = provider.Name,
                ProjectType = projectInfo?.ProjectType ?? "datapack"
            });
            return;
        }

        if (!version.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            const string nonZipMessage = "Resolved artifact is not a .zip data pack.";
            results.Add(new ResolvedDependency
            {
                ProjectId = string.IsNullOrWhiteSpace(version.ProjectId) ? normalizedId : version.ProjectId,
                ProjectTitle = string.IsNullOrWhiteSpace(version.ProjectTitle) ? (projectInfo?.Title ?? normalizedId) : version.ProjectTitle,
                VersionId = version.Id,
                VersionName = version.Name,
                FileName = version.FileName,
                Type = depType,
                Error = isRoot || depType == DependencyType.Required ? nonZipMessage : null,
                Warning = !isRoot && depType != DependencyType.Required ? nonZipMessage : null,
                IsAlreadyInstalled = false,
                IsCheckboxEnabled = false,
                IsSelected = false,
                IconUrl = version.IconUrl ?? projectInfo?.IconUrl,
                Provider = provider.Name,
                ProjectType = version.ProjectType ?? projectInfo?.ProjectType ?? "datapack"
            });
            return;
        }

        await FinalizeDataPackResolutionAsync(
            provider,
            serverDir,
            worldDir,
            normalizedId,
            version,
            mcVersion,
            currentResourcePackUrl,
            serverCompatibility,
            manifest,
            addonManifest,
            worldPacks,
            results,
            visited,
            depType,
            isRoot,
            ct);
    }

    private async Task FinalizeDataPackResolutionAsync(
        IAddonProvider provider,
        string serverDir,
        string worldDir,
        string requestedId,
        MarketplaceVersion version,
        string mcVersion,
        string? currentResourcePackUrl,
        EngineCompatibility? serverCompatibility,
        AddonManifest manifest,
        AddonManifest? addonManifest,
        IReadOnlyList<DataPackEntry> worldPacks,
        List<ResolvedDependency> results,
        HashSet<string> visited,
        DependencyType depType,
        bool isRoot,
        CancellationToken ct)
    {
        string canonicalId = string.IsNullOrWhiteSpace(version.ProjectId) ? requestedId : version.ProjectId;
        var canonicalExisting = results.FirstOrDefault(r => r.ProjectId.Equals(canonicalId, StringComparison.OrdinalIgnoreCase));
        if (canonicalExisting != null)
        {
            canonicalExisting.IdAlias = requestedId;
            PromoteOptionalToRequired(canonicalExisting, depType);
            return;
        }

        visited.Add(canonicalId);

        DataPackEntry? installedPack = FindInstalledDataPack(provider.Name, canonicalId, version.FileName, manifest, worldPacks);
        bool alreadyInstalled = installedPack != null;

        bool isCheckboxEnabled = depType switch
        {
            DependencyType.Required => alreadyInstalled,
            DependencyType.Optional => true,
            _ => false
        };

        bool isSelected = !alreadyInstalled
            ? (depType == DependencyType.Required || depType == DependencyType.Optional)
            : isRoot;

        string? warning = version.Warnings.FirstOrDefault();
        if (installedPack is { IsEnabled: false })
        {
            string disabledNotice = "Already installed (currently disabled in this world).";
            warning = string.IsNullOrEmpty(warning) ? disabledNotice : $"{warning} {disabledNotice}";
        }

        results.Add(new ResolvedDependency
        {
            ProjectId = canonicalId,
            ProjectTitle = string.IsNullOrWhiteSpace(version.ProjectTitle) ? canonicalId : version.ProjectTitle,
            VersionId = version.Id,
            VersionName = version.Name,
            Type = depType,
            DownloadUrl = version.DownloadUrl,
            FileName = version.FileName,
            Hash = version.Hash,
            HashType = version.HashType,
            Sha1Hash = version.Sha1Hash,
            ReleaseType = version.ReleaseType ?? "release",
            IsAlreadyInstalled = alreadyInstalled,
            IsSelected = isSelected,
            IsCheckboxEnabled = isCheckboxEnabled,
            IdAlias = requestedId,
            Warning = warning,
            ClientSide = version.ClientSide,
            ServerSide = version.ServerSide,
            SelectedLoader = "Data Pack",
            MatchedMinecraftVersion = string.IsNullOrWhiteSpace(version.MatchedMinecraftVersion) ? mcVersion : version.MatchedMinecraftVersion,
            IconUrl = version.IconUrl,
            Provider = provider.Name,
            ProjectType = "datapack",
            IsRoot = isRoot,
            TargetLocation = "datapacks/"
        });

        if (version.Dependencies == null) return;

        foreach (var dep in version.Dependencies)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(dep.ProjectId)) continue;
            if (dep.Type == DependencyType.Embedded) continue;

            if (dep.Type == DependencyType.Incompatible)
            {
                await CheckIncompatibleDependencyAsync(provider, serverDir, dep.ProjectId, manifest, addonManifest, worldPacks, results);
                continue;
            }

            await ResolveRecursiveAsync(
                provider,
                serverDir,
                worldDir,
                dep.ProjectId,
                dep.VersionId,
                mcVersion,
                currentResourcePackUrl,
                serverCompatibility,
                manifest,
                addonManifest,
                worldPacks,
                results,
                visited,
                dep.Type,
                isRoot: false,
                ct);
        }
    }

    private async Task ResolveResourcePackDependencyAsync(
        IAddonProvider provider,
        string requestedId,
        string? versionId,
        string mcVersion,
        string? currentResourcePackUrl,
        MarketplaceProjectInfo? projectInfo,
        List<ResolvedDependency> results,
        HashSet<string> visited,
        DependencyType depType)
    {
        MarketplaceVersion? version = null;
        if (!string.IsNullOrEmpty(versionId))
        {
            try
            {
                var pinned = await provider.GetVersionByIdAsync(versionId);
                if (pinned != null && pinned.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    version = pinned;
                }
            }
            catch
            {
                // Fall back to latest compatible resource pack version.
            }
        }

        version ??= await provider.GetLatestVersionAsync(requestedId, mcVersion, Array.Empty<string>());
        if (version == null)
        {
            string title = projectInfo?.Title ?? requestedId;
            results.Add(new ResolvedDependency
            {
                ProjectId = requestedId,
                ProjectTitle = title,
                Type = depType,
                Error = depType == DependencyType.Required ? FormatNotFoundMessage("Resource Pack", mcVersion) : null,
                Warning = depType == DependencyType.Optional ? FormatNotFoundMessage("Resource Pack", mcVersion) : null,
                IsAlreadyInstalled = false,
                IsCheckboxEnabled = false,
                IsSelected = false,
                IconUrl = projectInfo?.IconUrl,
                Provider = provider.Name,
                ProjectType = "resourcepack"
            });
            return;
        }

        AddResolvedResourcePackEntry(
            provider.Name,
            requestedId,
            version,
            currentResourcePackUrl,
            results,
            visited,
            depType);
    }

    private static void AddResolvedResourcePackEntry(
        string providerName,
        string requestedId,
        MarketplaceVersion version,
        string? currentResourcePackUrl,
        List<ResolvedDependency> results,
        HashSet<string> visited,
        DependencyType depType)
    {
        string canonicalId = string.IsNullOrWhiteSpace(version.ProjectId) ? requestedId : version.ProjectId;
        var canonicalExisting = results.FirstOrDefault(r => r.ProjectId.Equals(canonicalId, StringComparison.OrdinalIgnoreCase));
        if (canonicalExisting != null)
        {
            canonicalExisting.IdAlias = requestedId;
            PromoteOptionalToRequired(canonicalExisting, depType);
            return;
        }

        visited.Add(canonicalId);

        bool alreadyConfigured = IsResourcePackConfigured(currentResourcePackUrl, canonicalId, requestedId, version.DownloadUrl);
        bool anotherResourcePackSelected = results.Any(r =>
            string.Equals(r.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase) && r.IsSelected);

        string notice;
        if (alreadyConfigured)
        {
            notice = "Already configured in server.properties.";
        }
        else if (anotherResourcePackSelected)
        {
            notice = "Companion resource pack — only one resource pack URL can be set in server.properties.";
        }
        else if (!string.IsNullOrWhiteSpace(currentResourcePackUrl))
        {
            notice = "Companion resource pack — installing will replace your current server.properties resource pack.";
        }
        else
        {
            notice = "Companion resource pack — will be configured in server.properties.";
        }

        results.Add(new ResolvedDependency
        {
            ProjectId = canonicalId,
            ProjectTitle = string.IsNullOrWhiteSpace(version.ProjectTitle) ? canonicalId : version.ProjectTitle,
            VersionId = version.Id,
            VersionName = version.Name,
            Type = depType,
            DownloadUrl = version.DownloadUrl,
            FileName = version.FileName,
            Hash = version.Hash,
            HashType = version.HashType,
            Sha1Hash = version.Sha1Hash,
            ReleaseType = version.ReleaseType ?? "release",
            IsAlreadyInstalled = alreadyConfigured,
            IsSelected = !alreadyConfigured && !anotherResourcePackSelected &&
                         (depType == DependencyType.Required || depType == DependencyType.Optional),
            IsCheckboxEnabled = true,
            IdAlias = requestedId,
            Warning = notice,
            SelectedLoader = "Resource Pack",
            MatchedMinecraftVersion = version.MatchedMinecraftVersion,
            IconUrl = version.IconUrl,
            Provider = providerName,
            ProjectType = "resourcepack",
            TargetLocation = "server.properties"
        });
    }

    private static async Task<MarketplaceVersion?> ResolveDataPackVersionAsync(
        IAddonProvider provider,
        string projectId,
        string? versionId,
        string mcVersion)
    {
        if (!string.IsNullOrEmpty(versionId))
        {
            try
            {
                var pinned = await provider.GetVersionByIdAsync(versionId);
                if (pinned != null && pinned.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    return pinned;
                }
            }
            catch
            {
                // Fall back to latest compatible data pack version.
            }
        }

        return await provider.GetLatestVersionAsync(projectId, mcVersion, Loaders(provider.Name));
    }

    private async Task ResolveModOrPluginDependencyAsync(
        IAddonProvider provider,
        string serverDir,
        string requestedId,
        string? versionId,
        string projectType,
        string mcVersion,
        MarketplaceProjectInfo? projectInfo,
        AddonManifest manifest,
        AddonManifest? addonManifest,
        IReadOnlyList<DataPackEntry> worldPacks,
        EngineCompatibility serverCompatibility,
        List<ResolvedDependency> results,
        HashSet<string> visited,
        DependencyType depType,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        string normalizedId = requestedId.Trim();
        var existing = results.FirstOrDefault(r =>
            r.ProjectId.Equals(normalizedId, StringComparison.OrdinalIgnoreCase) ||
            (r.IdAlias != null && r.IdAlias.Equals(normalizedId, StringComparison.OrdinalIgnoreCase)));
        if (existing != null)
        {
            PromoteOptionalToRequired(existing, depType);
            return;
        }

        IReadOnlyList<string> loaderCandidates = GetLoaderCandidatesForAddonType(serverCompatibility, projectType);
        if (loaderCandidates.Count == 0)
        {
            AddNonDataPackDependencyNotice(
                provider.Name,
                serverDir,
                normalizedId,
                projectType,
                projectInfo,
                addonManifest,
                serverCompatibility,
                results,
                depType);
            return;
        }

        string targetFolder = projectType == "plugin" ? "plugins/" : "mods/";
        MarketplaceVersion? version = await ResolveCompatibleAddonVersionAsync(
            provider,
            normalizedId,
            versionId,
            mcVersion,
            loaderCandidates,
            serverCompatibility);

        var matchedManifestEntry = addonManifest?.Entries.FirstOrDefault(e =>
            e.ProjectId.Equals(normalizedId, StringComparison.OrdinalIgnoreCase) &&
            e.Provider.Equals(provider.Name, StringComparison.OrdinalIgnoreCase));

        if (version == null)
        {
            bool manifestInstalled = matchedManifestEntry != null && IsAddonFilePresent(serverDir, matchedManifestEntry.FileName);
            string title = projectInfo?.Title ?? matchedManifestEntry?.ProjectTitle ?? normalizedId;
            string loaderDisplay = char.ToUpperInvariant(loaderCandidates[0][0]) + loaderCandidates[0][1..];
            string mcLabel = string.IsNullOrWhiteSpace(mcVersion) ? string.Empty : $" {mcVersion}";

            results.Add(new ResolvedDependency
            {
                ProjectId = normalizedId,
                ProjectTitle = title,
                FileName = matchedManifestEntry?.FileName ?? string.Empty,
                Type = depType,
                IsAlreadyInstalled = manifestInstalled,
                IsSelected = false,
                IsCheckboxEnabled = false,
                SelectedLoader = char.ToUpperInvariant(projectType[0]) + projectType[1..],
                MatchedMinecraftVersion = mcVersion,
                IconUrl = projectInfo?.IconUrl,
                Provider = provider.Name,
                ProjectType = projectType,
                TargetLocation = targetFolder,
                Warning = manifestInstalled
                    ? $"Already installed on this server ({targetFolder})."
                    : $"No compatible {loaderDisplay}{mcLabel} build found for '{title}'."
            });
            return;
        }

        string canonicalId = string.IsNullOrWhiteSpace(version.ProjectId) ? normalizedId : version.ProjectId;
        var canonicalExisting = results.FirstOrDefault(r => r.ProjectId.Equals(canonicalId, StringComparison.OrdinalIgnoreCase));
        if (canonicalExisting != null)
        {
            canonicalExisting.IdAlias = normalizedId;
            PromoteOptionalToRequired(canonicalExisting, depType);
            return;
        }

        visited.Add(canonicalId);

        matchedManifestEntry ??= addonManifest?.Entries.FirstOrDefault(e =>
            e.ProjectId.Equals(canonicalId, StringComparison.OrdinalIgnoreCase) &&
            e.Provider.Equals(provider.Name, StringComparison.OrdinalIgnoreCase));

        bool alreadyInstalled = (matchedManifestEntry != null && IsAddonFilePresent(serverDir, matchedManifestEntry.FileName)) ||
                                (!string.IsNullOrWhiteSpace(version.FileName) && IsAddonFilePresent(serverDir, version.FileName));

        string resolvedLoader = string.IsNullOrWhiteSpace(version.SelectedLoader) ? loaderCandidates[0] : version.SelectedLoader;
        string displayLoader = char.ToUpperInvariant(resolvedLoader[0]) + resolvedLoader[1..];
        string? warning = version.Warnings.FirstOrDefault();

        results.Add(new ResolvedDependency
        {
            ProjectId = canonicalId,
            ProjectTitle = string.IsNullOrWhiteSpace(version.ProjectTitle) ? (projectInfo?.Title ?? canonicalId) : version.ProjectTitle,
            VersionId = version.Id,
            VersionName = version.Name,
            Type = depType,
            DownloadUrl = version.DownloadUrl,
            FileName = version.FileName,
            Hash = version.Hash,
            HashType = version.HashType,
            Sha1Hash = version.Sha1Hash,
            ReleaseType = version.ReleaseType ?? "release",
            IsAlreadyInstalled = alreadyInstalled,
            IsSelected = !alreadyInstalled && (depType == DependencyType.Required || depType == DependencyType.Optional),
            IsCheckboxEnabled = depType == DependencyType.Optional || alreadyInstalled,
            IdAlias = normalizedId,
            Warning = warning,
            ClientSide = version.ClientSide,
            ServerSide = version.ServerSide,
            SelectedLoader = displayLoader,
            MatchedMinecraftVersion = string.IsNullOrWhiteSpace(version.MatchedMinecraftVersion) ? mcVersion : version.MatchedMinecraftVersion,
            IconUrl = version.IconUrl ?? projectInfo?.IconUrl,
            Provider = provider.Name,
            ProjectType = projectType,
            TargetLocation = targetFolder
        });

        if (version.Dependencies == null) return;

        foreach (var dep in version.Dependencies)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(dep.ProjectId)) continue;
            if (dep.Type == DependencyType.Embedded) continue;

            if (dep.Type == DependencyType.Incompatible)
            {
                await CheckIncompatibleDependencyAsync(provider, serverDir, dep.ProjectId, manifest, addonManifest, worldPacks, results);
                continue;
            }

            string childId = dep.ProjectId.Trim();
            if (!visited.Add(childId))
            {
                var existingChild = results.FirstOrDefault(r =>
                    r.ProjectId.Equals(childId, StringComparison.OrdinalIgnoreCase) ||
                    (r.IdAlias != null && r.IdAlias.Equals(childId, StringComparison.OrdinalIgnoreCase)));
                if (existingChild != null)
                {
                    PromoteOptionalToRequired(existingChild, dep.Type);
                }
                continue;
            }

            MarketplaceProjectInfo? childInfo = await provider.GetProjectInfoAsync(childId);
            string childType = childInfo?.ProjectType?.ToLowerInvariant() ?? projectType;
            if (!CanServerInstallAddonType(serverCompatibility, childType))
            {
                AddNonDataPackDependencyNotice(
                    provider.Name,
                    serverDir,
                    childId,
                    childType,
                    childInfo,
                    addonManifest,
                    serverCompatibility,
                    results,
                    dep.Type);
                continue;
            }

            await ResolveModOrPluginDependencyAsync(
                provider,
                serverDir,
                childId,
                dep.VersionId,
                childType,
                mcVersion,
                childInfo,
                manifest,
                addonManifest,
                worldPacks,
                serverCompatibility,
                results,
                visited,
                dep.Type,
                ct);
        }
    }

    private static async Task<MarketplaceVersion?> ResolveCompatibleAddonVersionAsync(
        IAddonProvider provider,
        string projectId,
        string? versionId,
        string mcVersion,
        IReadOnlyList<string> loaderCandidates,
        EngineCompatibility serverCompatibility)
    {
        if (!string.IsNullOrEmpty(versionId))
        {
            try
            {
                var pinned = await provider.GetVersionByIdAsync(versionId);
                if (IsCompatibleAddonArtifact(pinned, loaderCandidates, serverCompatibility))
                {
                    return pinned;
                }
            }
            catch
            {
                // Fall back to querying compatible versions for this server loader.
            }
        }

        var combined = await provider.GetLatestVersionAsync(projectId, mcVersion, loaderCandidates);
        if (IsCompatibleAddonArtifact(combined, loaderCandidates, serverCompatibility))
        {
            return combined;
        }

        if (loaderCandidates.Count > 1)
        {
            foreach (string candidate in loaderCandidates)
            {
                var single = await provider.GetLatestVersionAsync(projectId, mcVersion, new[] { candidate });
                if (IsCompatibleAddonArtifact(single, loaderCandidates, serverCompatibility))
                {
                    return single;
                }
            }
        }

        return null;
    }

    private static bool IsCompatibleAddonArtifact(
        MarketplaceVersion? version,
        IReadOnlyList<string> loaderCandidates,
        EngineCompatibility serverCompatibility)
    {
        if (version == null || !version.FileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!DependencyResolverService.IsFileCompatibleWithEngine(version.FileName, serverCompatibility))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(version.SelectedLoader) &&
            !loaderCandidates.Any(c => c.Equals(version.SelectedLoader, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return true;
    }

    private static bool CanServerInstallAddonType(EngineCompatibility? compat, string projectType)
    {
        if (compat == null || !compat.IsJavaEngine) return false;
        return projectType.ToLowerInvariant() switch
        {
            "mod" => compat.SupportsMods,
            "plugin" => compat.SupportsPlugins,
            _ => false
        };
    }

    private static IReadOnlyList<string> GetLoaderCandidatesForAddonType(EngineCompatibility compat, string projectType)
    {
        if (projectType.Equals("plugin", StringComparison.OrdinalIgnoreCase))
        {
            var pluginLoaders = compat.CompatibleLoaderNames
                .Where(l => IsPluginLoader(l))
                .ToList();
            if (pluginLoaders.Count == 0 && compat.SupportsPlugins)
            {
                pluginLoaders.Add("spigot");
            }
            return pluginLoaders;
        }

        var modLoaders = compat.CompatibleLoaderNames
            .Where(l => !IsPluginLoader(l))
            .ToList();
        if (modLoaders.Count == 0 && compat.SupportsMods && !string.IsNullOrWhiteSpace(compat.LoaderName))
        {
            modLoaders.Add(compat.LoaderName);
        }
        return modLoaders;
    }

    private static bool IsPluginLoader(string loader) =>
        loader.Equals("paper", StringComparison.OrdinalIgnoreCase) ||
        loader.Equals("spigot", StringComparison.OrdinalIgnoreCase) ||
        loader.Equals("bukkit", StringComparison.OrdinalIgnoreCase) ||
        loader.Equals("purpur", StringComparison.OrdinalIgnoreCase) ||
        loader.Equals("folia", StringComparison.OrdinalIgnoreCase);

    private static void AddNonDataPackDependencyNotice(
        string providerName,
        string serverDir,
        string projectId,
        string projectType,
        MarketplaceProjectInfo? projectInfo,
        AddonManifest? addonManifest,
        EngineCompatibility? serverCompatibility,
        List<ResolvedDependency> results,
        DependencyType depType)
    {
        string title = projectInfo?.Title ?? projectId;
        var matchedEntry = addonManifest?.Entries.FirstOrDefault(e =>
            e.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase) &&
            e.Provider.Equals(providerName, StringComparison.OrdinalIgnoreCase));

        bool isInstalled = matchedEntry != null && IsAddonFilePresent(serverDir, matchedEntry.FileName);
        string? targetFolder = projectType switch
        {
            "mod" => "mods/",
            "plugin" => "plugins/",
            _ => null
        };

        string warning;
        if (isInstalled)
        {
            warning = $"Already installed on this server ({projectType}).";
        }
        else if (serverCompatibility != null)
        {
            warning = depType == DependencyType.Required
                ? $"Requires {projectType} '{title}' — not supported on {serverCompatibility.ServerType} servers."
                : $"Optional {projectType} '{title}' — not supported on {serverCompatibility.ServerType} servers.";
        }
        else
        {
            warning = depType == DependencyType.Required
                ? $"Requires server {projectType} '{title}' — cannot be installed directly into datapacks/."
                : $"Optional server {projectType} — install via Plugins & Mods if supported.";
        }

        results.Add(new ResolvedDependency
        {
            ProjectId = projectId,
            ProjectTitle = title,
            Type = depType,
            IsAlreadyInstalled = isInstalled,
            IsSelected = false,
            IsCheckboxEnabled = false,
            SelectedLoader = char.ToUpperInvariant(projectType[0]) + projectType[1..],
            IconUrl = projectInfo?.IconUrl,
            Provider = providerName,
            ProjectType = projectType,
            TargetLocation = targetFolder,
            Warning = warning
        });
    }

    private static async Task CheckIncompatibleDependencyAsync(
        IAddonProvider provider,
        string serverDir,
        string incompatibleProjectId,
        AddonManifest manifest,
        AddonManifest? addonManifest,
        IReadOnlyList<DataPackEntry> worldPacks,
        List<ResolvedDependency> results)
    {
        if (results.Any(r => r.ProjectId.Equals(incompatibleProjectId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var installedDp = manifest.Entries.FirstOrDefault(e =>
            e.ProjectId.Equals(incompatibleProjectId, StringComparison.OrdinalIgnoreCase) &&
            e.Provider.Equals(provider.Name, StringComparison.OrdinalIgnoreCase) &&
            worldPacks.Any(p => p.Name.Equals(e.FileName, StringComparison.OrdinalIgnoreCase) && p.IsEnabled));

        var installedAddon = addonManifest?.Entries.FirstOrDefault(e =>
            e.ProjectId.Equals(incompatibleProjectId, StringComparison.OrdinalIgnoreCase) &&
            e.Provider.Equals(provider.Name, StringComparison.OrdinalIgnoreCase) &&
            IsAddonFilePresent(serverDir, e.FileName));

        if (installedDp == null && installedAddon == null)
        {
            return;
        }

        var info = await provider.GetProjectInfoAsync(incompatibleProjectId);
        string title = info?.Title ?? installedDp?.ProjectTitle ?? installedAddon?.ProjectTitle ?? incompatibleProjectId;

        results.Add(new ResolvedDependency
        {
            ProjectId = incompatibleProjectId,
            ProjectTitle = title,
            FileName = installedDp?.FileName ?? installedAddon?.FileName ?? "",
            Type = DependencyType.Incompatible,
            Error = $"Incompatible with already installed '{title}'. Remove or disable it first.",
            IsAlreadyInstalled = true,
            IsSelected = false,
            IsCheckboxEnabled = false,
            IconUrl = info?.IconUrl,
            Provider = provider.Name,
            ProjectType = info?.ProjectType ?? (installedDp != null ? "datapack" : "mod")
        });
    }

    private static DataPackEntry? FindInstalledDataPack(
        string providerName,
        string projectId,
        string fileName,
        AddonManifest manifest,
        IReadOnlyList<DataPackEntry> worldPacks)
    {
        var entry = manifest.Entries.FirstOrDefault(e =>
            e.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase) &&
            e.Provider.Equals(providerName, StringComparison.OrdinalIgnoreCase));

        if (entry != null)
        {
            var byManifest = worldPacks.FirstOrDefault(p => p.Name.Equals(entry.FileName, StringComparison.OrdinalIgnoreCase));
            if (byManifest != null) return byManifest;
        }

        if (!string.IsNullOrWhiteSpace(fileName))
        {
            return worldPacks.FirstOrDefault(p => p.Name.Equals(fileName, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    private static bool IsAddonFilePresent(string serverDir, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
        {
            return false;
        }

        foreach (string subDir in new[] { "mods", "plugins" })
        {
            string? path = PathSafety.ValidateContainedPath(Path.Combine(serverDir, subDir), fileName);
            if (path != null && File.Exists(path))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsResourcePackConfigured(
        string? currentResourcePackUrl,
        string canonicalId,
        string requestedId,
        string downloadUrl)
    {
        if (string.IsNullOrWhiteSpace(currentResourcePackUrl)) return false;

        if (!string.IsNullOrWhiteSpace(downloadUrl) &&
            currentResourcePackUrl.Equals(downloadUrl, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return currentResourcePackUrl.Contains($"/data/{canonicalId}/", StringComparison.OrdinalIgnoreCase) ||
               currentResourcePackUrl.Contains($"/data/{requestedId}/", StringComparison.OrdinalIgnoreCase);
    }

    private static void PromoteOptionalToRequired(ResolvedDependency existing, DependencyType incoming)
    {
        if (incoming == DependencyType.Required && existing.Type == DependencyType.Optional)
        {
            existing.Type = DependencyType.Required;
            if (!existing.IsAlreadyInstalled)
            {
                existing.IsSelected = true;
            }
            if (!string.Equals(existing.ProjectType, "resourcepack", StringComparison.OrdinalIgnoreCase))
            {
                existing.IsCheckboxEnabled = existing.IsAlreadyInstalled;
            }
        }
    }

    private static string FormatNotFoundMessage(string kindLabel, string mcVersion) =>
        string.IsNullOrWhiteSpace(mcVersion)
            ? $"No compatible {kindLabel} version found."
            : $"No compatible {kindLabel} version found for Minecraft {mcVersion}.";

    // Both Modrinth and CurseForge filter data pack builds via the "datapack" loader selector (CurseForge uses .zip isolation).
    private static IReadOnlyList<string> Loaders(string provider) =>
        provider.Equals("Modrinth", StringComparison.OrdinalIgnoreCase) ||
        provider.Equals("CurseForge", StringComparison.OrdinalIgnoreCase)
            ? new[] { "datapack" }
            : Array.Empty<string>();

    private static string Normalize(string mc) => mc == "*" ? "" : mc;
}
