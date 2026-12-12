using PocketMC.Infrastructure.Marketplace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using PocketMC.Domain.Storage;
using PocketMC.Domain.Security;
using PocketMC.Domain.Models;
using System.Threading;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketMC.Infrastructure.Marketplace
{
    public class AddonManifestEntry
    {
        public string Provider { get; set; } = "";
        public string ProjectId { get; set; } = "";
        public string VersionId { get; set; } = "";
        public string FileName { get; set; } = "";
        public DateTime InstalledAt { get; set; }
        public string? ProjectTitle { get; set; }
        public string? ProjectSlug { get; set; }
        public string? IconUrl { get; set; }
        public string? DisplayName { get; set; }
        public string? ClientSide { get; set; }
        public string? ServerSide { get; set; }
        public string? FileHash { get; set; }
        public string? FileHashType { get; set; }
        public string? MinecraftVersion { get; set; }
        public string? Loader { get; set; }
        public string? DownloadUrl { get; set; }
        public string? VersionName { get; set; }
    }

    public class AddonManifest
    {
        public List<AddonManifestEntry> Entries { get; set; } = new();
    }

    public class AddonManifestService
    {
        private readonly string ManifestFileName;
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
        private readonly ILogger<AddonManifestService> _logger;

        /// <param name="manifestFileName">Data packs use their own file so the add-on sync, which prunes entries missing from the mods folder, never touches them.</param>
        public AddonManifestService(ILogger<AddonManifestService>? logger = null, string manifestFileName = "addon_manifest.json")
        {
            _logger = logger ?? NullLogger<AddonManifestService>.Instance;
            ManifestFileName = manifestFileName;
        }

        private SemaphoreSlim GetLock(string serverDir)
        {
            return _locks.GetOrAdd(serverDir, _ => new SemaphoreSlim(1, 1));
        }

        public async Task<AddonManifest> LoadManifestAsync(string serverDir)
        {
            string path = Path.Combine(serverDir, ManifestFileName);
            if (!File.Exists(path)) return new AddonManifest();

            try
            {
                string json = await File.ReadAllTextAsync(path);
                return JsonSerializer.Deserialize<AddonManifest>(json) ?? new AddonManifest();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load add-on manifest at {ManifestPath}; returning an empty manifest.", path);
                return new AddonManifest();
            }
        }

        /// <summary>
        /// Synchronous manifest load — safe to call from the UI thread without deadlocking.
        /// Use this from synchronous methods; prefer LoadManifestAsync in async contexts.
        /// </summary>
        public AddonManifest LoadManifest(string serverDir)
        {
            string path = Path.Combine(serverDir, ManifestFileName);
            if (!File.Exists(path)) return new AddonManifest();

            try
            {
                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AddonManifest>(json) ?? new AddonManifest();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load add-on manifest at {ManifestPath}; returning an empty manifest.", path);
                return new AddonManifest();
            }
        }

        public async Task SaveManifestAsync(string serverDir, AddonManifest manifest)
        {
            string path = Path.Combine(serverDir, ManifestFileName);

            // An unreadable manifest must never be replaced by the empty one a failed load produced.
            if (File.Exists(path) && !IsManifestReadable(path))
            {
                throw new InvalidOperationException(
                    $"The add-on manifest at '{path}' could not be parsed; refusing to overwrite it.");
            }

            string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            await FileUtils.AtomicWriteAllTextAsync(path, json);
        }

        private static bool IsManifestReadable(string path)
        {
            try
            {
                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<AddonManifest>(json) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async Task RegisterInstallAsync(string serverDir, string provider, string projectId, string versionId, string fileName)
        {
            await RegisterInstallAsync(serverDir, provider, projectId, versionId, fileName, null, null, null);
        }

        public async Task RegisterInstallAsync(
            string serverDir,
            string provider,
            string projectId,
            string versionId,
            string fileName,
            string? projectTitle,
            string? iconUrl,
            string? displayName,
            string? clientSide = null,
            string? serverSide = null,
            string? fileHash = null,
            string? fileHashType = null,
            string? minecraftVersion = null,
            string? loader = null,
            string? downloadUrl = null,
            string? projectSlug = null,
            string? versionName = null)
        {
            var sem = GetLock(serverDir);
            await sem.WaitAsync();
            try
            {
                var manifest = await LoadManifestAsync(serverDir);
                string safeFileName = MarketplaceFileNameSanitizer.RequireSafeFileName(fileName);

                // Look up existing entry to preserve properties
                var existing = manifest.Entries.FirstOrDefault(e => e.ProjectId == projectId && e.Provider == provider);
                
                if (existing == null && (!string.IsNullOrWhiteSpace(projectTitle) || !string.IsNullOrWhiteSpace(projectSlug)))
                {
                    existing = manifest.Entries.FirstOrDefault(e =>
                        (!string.IsNullOrWhiteSpace(projectTitle) && e.ProjectTitle != null && e.ProjectTitle.Equals(projectTitle, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(projectSlug) && e.ProjectSlug != null && e.ProjectSlug.Equals(projectSlug, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(projectTitle) && e.DisplayName != null && e.DisplayName.Equals(projectTitle, StringComparison.OrdinalIgnoreCase)) ||
                        e.FileName.Equals(safeFileName, StringComparison.OrdinalIgnoreCase)
                    );
                }

                projectSlug ??= existing?.ProjectSlug;

                projectTitle ??= existing?.ProjectTitle;
                iconUrl ??= existing?.IconUrl;
                displayName ??= existing?.DisplayName;
                clientSide ??= existing?.ClientSide;
                serverSide ??= existing?.ServerSide;
                fileHash ??= existing?.FileHash;
                fileHashType ??= existing?.FileHashType;
                minecraftVersion ??= existing?.MinecraftVersion;
                loader ??= existing?.Loader;
                downloadUrl ??= existing?.DownloadUrl;
                versionName ??= existing?.VersionName;

                // Remove any existing entry for this project to avoid duplicates (effectively an "update")
                manifest.Entries.RemoveAll(e =>
                    (e.ProjectId == projectId && e.Provider == provider) ||
                    e.FileName.Equals(safeFileName, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(projectTitle) && e.ProjectTitle != null && e.ProjectTitle.Equals(projectTitle, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(projectSlug) && e.ProjectSlug != null && e.ProjectSlug.Equals(projectSlug, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(projectTitle) && e.DisplayName != null && e.DisplayName.Equals(projectTitle, StringComparison.OrdinalIgnoreCase))
                );

                manifest.Entries.Add(new AddonManifestEntry
                {
                    Provider = provider,
                    ProjectId = projectId,
                    VersionId = versionId,
                    FileName = safeFileName,
                    InstalledAt = DateTime.UtcNow,
                    ProjectTitle = projectTitle,
                    ProjectSlug = projectSlug,
                    IconUrl = iconUrl,
                    DisplayName = displayName,
                    ClientSide = clientSide,
                    ServerSide = serverSide,
                    FileHash = fileHash,
                    FileHashType = fileHashType,
                    MinecraftVersion = minecraftVersion,
                    Loader = loader,
                    DownloadUrl = downloadUrl,
                    VersionName = versionName
                });

                await SaveManifestAsync(serverDir, manifest);
            }
            finally
            {
                sem.Release();
            }
        }

        public async Task UpdateManifestFileNameAsync(string serverDir, string oldFileName, string newFileName)
        {
            var sem = GetLock(serverDir);
            await sem.WaitAsync();
            try
            {
                var manifest = await LoadManifestAsync(serverDir);
                var entry = manifest.Entries.FirstOrDefault(e => e.FileName.Equals(oldFileName, StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                {
                    entry.FileName = newFileName;
                    await SaveManifestAsync(serverDir, manifest);
                }
            }
            finally
            {
                sem.Release();
            }
        }

        public async Task UnregisterAsync(string serverDir, string provider, string projectId)
        {
            var sem = GetLock(serverDir);
            await sem.WaitAsync();
            try
            {
                var manifest = await LoadManifestAsync(serverDir);
                int count = manifest.Entries.RemoveAll(e => e.ProjectId == projectId && e.Provider == provider);
                if (count > 0)
                {
                    await SaveManifestAsync(serverDir, manifest);
                }
            }
            finally
            {
                sem.Release();
            }
        }

        public async Task UnregisterByFileNameAsync(string serverDir, string fileName)
        {
            var sem = GetLock(serverDir);
            await sem.WaitAsync();
            try
            {
                var manifest = await LoadManifestAsync(serverDir);
                int count = manifest.Entries.RemoveAll(e => e.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
                if (count > 0)
                {
                    await SaveManifestAsync(serverDir, manifest);
                }
            }
            finally
            {
                sem.Release();
            }
        }

        public async Task<bool> IsInstalledAsync(string serverDir, string provider, string projectId, EngineCompatibility compat, string? projectTitle = null, string? projectSlug = null)
        {
            var manifest = await LoadManifestAsync(serverDir);
            var entry = manifest.Entries.Find(e => e.ProjectId == projectId && e.Provider == provider);

            if (entry == null && (!string.IsNullOrWhiteSpace(projectTitle) || !string.IsNullOrWhiteSpace(projectSlug)))
            {
                entry = manifest.Entries.Find(e =>
                    (!string.IsNullOrWhiteSpace(projectTitle) && e.ProjectTitle != null && e.ProjectTitle.Equals(projectTitle, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(projectSlug) && e.ProjectSlug != null && e.ProjectSlug.Equals(projectSlug, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(projectTitle) && e.DisplayName != null && e.DisplayName.Equals(projectTitle, StringComparison.OrdinalIgnoreCase))
                );
            }

            if (entry == null) return false;

            // Verify file still exists on disk (active or disabled across supported addon folders)
            if (!DoesAddonExistOnDisk(serverDir, compat, entry.FileName))
            {
                // Auto-cleanup stale manifest entry
                await UnregisterAsync(serverDir, entry.Provider, entry.ProjectId);
                return false;
            }

            return true;
        }

        public async Task SyncManifestAsync(string serverDir, ModrinthService modrinth, EngineCompatibility compat)
        {
            var manifest = await LoadManifestAsync(serverDir);

            // 1. Cleanup stale entries
            var entriesToRemove = new List<AddonManifestEntry>();
            foreach (var entry in manifest.Entries)
            {
                if (!DoesAddonExistOnDisk(serverDir, compat, entry.FileName))
                {
                    entriesToRemove.Add(entry);
                }
            }

            // 2. Identify untracked files across all supported addon directories (e.g. mods/ and plugins/ on Mohist)
            var untrackedFiles = new List<(string FilePath, string SubDir)>();
            string[] extensions = compat.Family switch
            {
                EngineFamily.Bedrock => new[] { "*.mcpack", "*.mcaddon" },
                EngineFamily.Pocketmine => new[] { "*.phar" },
                _ => new[] { "*.jar" }
            };

            foreach (string subDir in GetAddonSearchDirectories(compat))
            {
                string targetDir = Path.Combine(serverDir, subDir);
                if (!Directory.Exists(targetDir)) continue;

                foreach (var ext in extensions)
                {
                    foreach (var file in Directory.GetFiles(targetDir, ext))
                    {
                        if (!manifest.Entries.Any(e => e.FileName.Equals(Path.GetFileName(file), StringComparison.OrdinalIgnoreCase)))
                        {
                            untrackedFiles.Add((file, subDir));
                        }
                    }
                }
            }

            var newEntries = new List<AddonManifestEntry>();

            if (untrackedFiles.Count > 0)
            {
                var hashToLocalPath = new Dictionary<string, (string FilePath, string SubDir)>();
                foreach (var item in untrackedFiles)
                {
                    try
                    {
                        string hash = await CalculateSha1Async(item.FilePath);
                        hashToLocalPath[hash] = item;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Skipping unreadable add-on file {FilePath} while syncing manifest.", item.FilePath);
                    }
                }

                if (hashToLocalPath.Count > 0)
                {
                    var modrinthResults = await modrinth.GetVersionsByHashesAsync(hashToLocalPath.Keys);
                    
                    var tasks = modrinthResults.Select(async kvp =>
                    {
                        var hash = kvp.Key;
                        var version = kvp.Value;
                        if (hashToLocalPath.TryGetValue(hash, out var localItem))
                        {
                            string localPath = localItem.FilePath;
                            var projectInfo = await modrinth.GetProjectInfoAsync(version.ProjectId).ConfigureAwait(false);
                            var file = version.Files.FirstOrDefault(f => f.Hashes.ContainsValue(hash)) ??
                                       version.Files.FirstOrDefault(f => f.IsPrimary) ??
                                       version.Files.FirstOrDefault();
                            
                            string? fileHash = null;
                            string? fileHashType = null;
                            if (file != null)
                            {
                                fileHash = hash;
                                fileHashType = file.Hashes.FirstOrDefault(h => h.Value.Equals(hash, StringComparison.OrdinalIgnoreCase)).Key ?? "sha1";
                            }

                            string defaultLoader = localItem.SubDir.Equals("plugins", StringComparison.OrdinalIgnoreCase)
                                ? "spigot"
                                : compat.LoaderName;

                            return new AddonManifestEntry
                            {
                                Provider = "Modrinth",
                                ProjectId = version.ProjectId,
                                VersionId = version.Id,
                                FileName = Path.GetFileName(localPath),
                                InstalledAt = DateTime.UtcNow,
                                ProjectTitle = projectInfo?.Title ?? version.Name,
                                DisplayName = version.Name,
                                IconUrl = projectInfo?.IconUrl,
                                ClientSide = projectInfo?.ClientSide,
                                ServerSide = projectInfo?.ServerSide,
                                FileHash = fileHash,
                                FileHashType = fileHashType,
                                MinecraftVersion = version.GameVersions.FirstOrDefault(),
                                Loader = version.Loaders.FirstOrDefault() ?? defaultLoader,
                                DownloadUrl = file?.Url
                            };
                        }
                        return null;
                    });

                    var resolvedEntries = await Task.WhenAll(tasks);
                    foreach (var entry in resolvedEntries)
                    {
                        if (entry != null) newEntries.Add(entry);
                    }
                }
            }

            // 3. Re-load manifest to apply changes (avoids race condition if user installs addons while this was running)
            if (entriesToRemove.Count > 0 || newEntries.Count > 0)
            {
                var sem = GetLock(serverDir);
                await sem.WaitAsync();
                try
                {
                    var latestManifest = await LoadManifestAsync(serverDir);
                    bool modified = false;

                    foreach (var entry in entriesToRemove)
                    {
                        if (latestManifest.Entries.RemoveAll(e => e.FileName == entry.FileName && e.ProjectId == entry.ProjectId) > 0)
                        {
                            modified = true;
                        }
                    }

                    foreach (var entry in newEntries)
                    {
                        if (!latestManifest.Entries.Any(e => e.FileName == entry.FileName))
                        {
                            latestManifest.Entries.Add(entry);
                            modified = true;
                        }
                    }

                    if (modified)
                    {
                        await SaveManifestAsync(serverDir, latestManifest);
                    }
                }
                finally
                {
                    sem.Release();
                }
            }
        }

        private async Task<string> CalculateSha1Async(string filePath)
        {
            using var sha1 = SHA1.Create();
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            var hashBytes = await sha1.ComputeHashAsync(stream);
            var sb = new StringBuilder();
            foreach (var b in hashBytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static IReadOnlyList<string> GetAddonSearchDirectories(EngineCompatibility compat)
        {
            var dirs = new List<string>();
            if (!string.IsNullOrWhiteSpace(compat.PrimaryAddonSubDir))
            {
                dirs.Add(compat.PrimaryAddonSubDir);
            }
            if (compat.SupportsMods && !dirs.Contains("mods", StringComparer.OrdinalIgnoreCase))
            {
                dirs.Add("mods");
            }
            if (compat.SupportsPlugins && !dirs.Contains("plugins", StringComparer.OrdinalIgnoreCase))
            {
                dirs.Add("plugins");
            }
            return dirs;
        }

        private static bool DoesAddonExistOnDisk(string serverDir, EngineCompatibility compat, string fileName)
        {
            foreach (string subDir in GetAddonSearchDirectories(compat))
            {
                string? activePath = ResolveAddonFilePath(serverDir, subDir, fileName);
                if (activePath != null && File.Exists(activePath))
                {
                    return true;
                }

                string disabledName = fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                    ? $"{fileName}.disabled-by-pocketmc"
                    : fileName;
                string? disabledPath = ResolveAddonFilePath(serverDir, Path.Combine(subDir, ".disabled"), disabledName);
                if (disabledPath != null && File.Exists(disabledPath))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? ResolveAddonFilePath(string serverDir, string subDir, string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
            {
                return null;
            }

            string addonDir = Path.Combine(serverDir, subDir);
            return PathSafety.ValidateContainedPath(addonDir, fileName);
        }
    }
}
