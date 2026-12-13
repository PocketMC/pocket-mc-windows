using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PocketMC.Application.Services.Instances;
using PocketMC.Domain.Models;
using PocketMC.Domain.Security;
using PocketMC.Domain.Storage;

namespace PocketMC.Infrastructure.Marketplace
{
    public class ResolvedDependency : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName ?? string.Empty);
            return true;
        }

        private bool _isSelected;
        public string ProjectId { get; set; } = "";
        public string ProjectTitle { get; set; } = "";
        public string? VersionId { get; set; }
        public string VersionName { get; set; } = "";
        public DependencyType Type { get; set; }
        public string DownloadUrl { get; set; } = "";
        public string FileName { get; set; } = "";
        public string? Hash { get; set; }
        public string? HashType { get; set; }
        public string? Sha1Hash { get; set; }
        public string ReleaseType { get; set; } = "release";
        public bool IsAlreadyInstalled { get; set; }
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
        public string? Error { get; set; }
        public string? Warning { get; set; }
        public string? IdAlias { get; set; }
        public bool IsCheckboxEnabled { get; set; }
        public string? ClientSide { get; set; }
        public string? ServerSide { get; set; }
        public string? SelectedLoader { get; set; }
        public string? MatchedMinecraftVersion { get; set; }
        public string? IconUrl { get; set; }
        public string Provider { get; set; } = "";
        public string? ProjectType { get; set; }
        public bool IsRoot { get; set; }
        public string? TargetLocation { get; set; }

        public bool HasMatchedMinecraftVersion => !string.IsNullOrWhiteSpace(MatchedMinecraftVersion);
        public bool HasError => !string.IsNullOrEmpty(Error);
        public bool HasWarning => !string.IsNullOrEmpty(Warning);
    }

    public class DependencyResolverService
    {
        private readonly AddonManifestService _manifestService;
        private readonly ILogger<DependencyResolverService> _logger;

        public DependencyResolverService(
            AddonManifestService manifestService,
            ILogger<DependencyResolverService>? logger = null)
        {
            _manifestService = manifestService;
            _logger = logger ?? NullLogger<DependencyResolverService>.Instance;
        }

        public async Task<List<ResolvedDependency>> ResolveAsync(
            IAddonProvider provider,
            string serverDir,
            string rootProjectId,
            string mcVersion,
            string loader,
            EngineCompatibility compat)
        {
            var results = new List<ResolvedDependency>();
            var visited = new HashSet<string>(); // ProjectId to handle cycles
            return await ResolveRecursiveAsync(provider, serverDir, rootProjectId, null, mcVersion, loader, results, visited, DependencyType.Required, compat, true);
        }

        /// <summary>
        /// Resolves dependencies for an already-known marketplace version (e.g. matched via local SHA-1 lookup)
        /// without re-adding or re-downloading the root file itself.
        /// </summary>
        public async Task<List<ResolvedDependency>> ResolveDependenciesForVersionAsync(
            IAddonProvider provider,
            string serverDir,
            MarketplaceVersion rootVersion,
            string mcVersion,
            string loader,
            EngineCompatibility compat)
        {
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentNullException.ThrowIfNull(rootVersion);
            ArgumentNullException.ThrowIfNull(compat);

            var results = new List<ResolvedDependency>();
            if (rootVersion.Dependencies == null || rootVersion.Dependencies.Count == 0)
            {
                return results;
            }

            var visited = new HashSet<string>();
            if (!string.IsNullOrWhiteSpace(rootVersion.ProjectId))
            {
                visited.Add(rootVersion.ProjectId.ToLowerInvariant().Trim());
            }

            string effectiveLoader = string.IsNullOrEmpty(loader) ? (rootVersion.SelectedLoader ?? "") : loader;
            string effectiveMc = string.IsNullOrEmpty(mcVersion) ? (rootVersion.MatchedMinecraftVersion ?? "") : mcVersion;
            EngineCompatibility effectiveCompat = compat.SupportsMods || compat.SupportsPlugins || string.IsNullOrEmpty(effectiveLoader)
                ? compat
                : new EngineCompatibility(effectiveLoader);

            foreach (var dep in rootVersion.Dependencies)
            {
                if (string.IsNullOrWhiteSpace(dep.ProjectId)) continue;
                if (dep.Type == DependencyType.Incompatible) continue;
                if (dep.Type == DependencyType.Embedded) continue;

                await ResolveRecursiveAsync(
                    provider,
                    serverDir,
                    dep.ProjectId,
                    dep.VersionId,
                    effectiveMc,
                    effectiveLoader,
                    results,
                    visited,
                    dep.Type,
                    effectiveCompat,
                    false);
            }

            return results;
        }

        /// <summary>Installs a resolved mod or plugin dependency, validates server compatibility, and registers it in the add-on manifest.</summary>
        public Task<string> InstallResolvedAddonAsync(
            MarketplaceFileInstaller installer,
            string serverDir,
            ResolvedDependency item,
            EngineCompatibility compat,
            string mcVersion,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken ct = default) =>
            InstallResolvedAddonCoreAsync(installer, _manifestService, serverDir, item, compat, mcVersion, progress, ct);

        internal static async Task<string> InstallResolvedAddonCoreAsync(
            MarketplaceFileInstaller installer,
            AddonManifestService? manifestService,
            string serverDir,
            ResolvedDependency item,
            EngineCompatibility compat,
            string mcVersion,
            IProgress<DownloadProgress>? progress = null,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(installer);
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(compat);

            bool isPlugin = IsPluginResolvedItem(item.ProjectType, item.SelectedLoader, compat);
            if (isPlugin && !compat.SupportsPlugins)
            {
                throw new InvalidOperationException($"{compat.ServerType} servers do not support plugins.");
            }
            if (!isPlugin && !compat.SupportsMods)
            {
                throw new InvalidOperationException($"{compat.ServerType} servers do not support mods.");
            }

            string safeFileName = MarketplaceDownloadPolicy.RequireCompatibleFileName(item.FileName, compat, isModpack: false);
            string subDir = isPlugin ? "plugins" : "mods";
            string destDir = PathSafety.ValidateContainedPath(serverDir, subDir)
                ?? throw new InvalidOperationException($"Invalid add-on directory '{subDir}'.");
            Directory.CreateDirectory(destDir);

            string destFile = PathSafety.ValidateContainedPath(destDir, safeFileName)
                ?? throw new InvalidOperationException("Unsafe add-on file name.");

            string? oldFileToRemove = null;
            if (manifestService != null)
            {
                var existingEntry = (await manifestService.LoadManifestAsync(serverDir)).Entries
                    .FirstOrDefault(e =>
                        e.ProjectId.Equals(item.ProjectId, StringComparison.OrdinalIgnoreCase) &&
                        e.Provider.Equals(item.Provider, StringComparison.OrdinalIgnoreCase));
                if (existingEntry != null && !existingEntry.FileName.Equals(safeFileName, StringComparison.OrdinalIgnoreCase))
                {
                    oldFileToRemove = existingEntry.FileName;
                }
            }

            await installer.InstallAsync(item.DownloadUrl, destFile, item.Hash, item.HashType, progress, ct);

            IReadOnlyList<string> metadataWarnings = MarketplaceArchiveInspector.InspectServerCompatibilityWarnings(destFile, isPlugin);
            if (metadataWarnings.Count > 0)
            {
                File.Delete(destFile);
                throw new InvalidOperationException(metadataWarnings[0]);
            }

            if (MarketplaceArchiveInspector.IsClientOnlyAddon(destFile))
            {
                File.Delete(destFile);
                throw new InvalidOperationException("Client-side only mods cannot be installed on a server.");
            }

            if (!string.IsNullOrWhiteSpace(oldFileToRemove))
            {
                string? oldPath = PathSafety.ValidateContainedPath(destDir, oldFileToRemove);
                if (oldPath != null && File.Exists(oldPath))
                {
                    File.Delete(oldPath);
                }
            }

            if (manifestService != null)
            {
                string? loader = string.IsNullOrWhiteSpace(item.SelectedLoader)
                    ? compat.LoaderName
                    : item.SelectedLoader.ToLowerInvariant();
                string? versionLabel = string.IsNullOrWhiteSpace(item.VersionName) ? null : item.VersionName;
                string normalizedMc = mcVersion == "*" ? "" : mcVersion;

                await manifestService.RegisterInstallAsync(
                    serverDir,
                    item.Provider,
                    item.ProjectId,
                    item.VersionId ?? string.Empty,
                    safeFileName,
                    item.ProjectTitle,
                    item.IconUrl,
                    item.ProjectTitle,
                    item.ClientSide,
                    item.ServerSide,
                    item.Hash,
                    item.HashType,
                    normalizedMc,
                    loader,
                    downloadUrl: item.DownloadUrl,
                    versionName: versionLabel);
            }

            return safeFileName;
        }

        private static string FirstCharToUpper(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            if (input.Length == 1) return input.ToUpperInvariant();
            return char.ToUpperInvariant(input[0]) + input[1..];
        }

        internal static bool IsFileCompatibleWithEngine(string fileName, EngineCompatibility compat)
        {
            if (string.IsNullOrEmpty(fileName)) return true;
            var fn = fileName.ToLowerInvariant();

            if (compat.Family == EngineFamily.Spigot)
            {
                if (fn.Contains("fabric") || fn.Contains("forge") || fn.Contains("neoforge") || fn.Contains("quilt"))
                {
                    return false;
                }
            }
            else if (compat.Family == EngineFamily.Fabric)
            {
                if (fn.Contains("forge") || fn.Contains("neoforge"))
                {
                    return false;
                }
            }
            else if (compat.Family == EngineFamily.Forge)
            {
                if (fn.Contains("fabric") || fn.Contains("neoforge"))
                {
                    return false;
                }
            }
            else if (compat.Family == EngineFamily.NeoForge)
            {
                if (fn.Contains("fabric") || (fn.Contains("forge") && !fn.Contains("neoforge")))
                {
                    return false;
                }
            }

            return true;
        }

        private async Task<List<ResolvedDependency>> ResolveRecursiveAsync(
            IAddonProvider provider,
            string serverDir,
            string projectId,
            string? versionId,
            string mcVersion,
            string loader,
            List<ResolvedDependency> results,
            HashSet<string> visited,
            DependencyType depType,
            EngineCompatibility compat,
            bool isRoot = false)
        {
            string normalizedId = projectId.ToLowerInvariant().Trim();

            // Phase 1: Check cycle/visited
            var existing = results.FirstOrDefault(r =>
                r.ProjectId.Equals(normalizedId, StringComparison.OrdinalIgnoreCase) ||
                (r.IdAlias != null && r.IdAlias.Equals(normalizedId, StringComparison.OrdinalIgnoreCase)));

            if (existing != null)
            {
                if (depType == DependencyType.Required && existing.Type == DependencyType.Optional)
                {
                    existing.Type = DependencyType.Required;
                    if (!existing.IsAlreadyInstalled) existing.IsSelected = true;
                }
                return results;
            }

            if (visited.Contains(normalizedId)) return results;
            visited.Add(normalizedId);

            bool alreadyInstalled = await _manifestService.IsInstalledAsync(serverDir, provider.Name, projectId, compat);

            MarketplaceVersion? version = null;

            // Try resolving by exact versionId first
            if (!string.IsNullOrEmpty(versionId))
            {
                try
                {
                    var resolvedVer = await provider.GetVersionByIdAsync(versionId);
                    if (resolvedVer != null)
                    {
                        if (IsFileCompatibleWithEngine(resolvedVer.FileName, compat))
                        {
                            version = resolvedVer;
                            version.SelectedLoader = compat.LoaderName;
                            version.MatchedMinecraftVersion = mcVersion;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(
                        ex,
                        "Failed to resolve dependency version {VersionId} for project {ProjectId}; falling back to latest compatible version.",
                        versionId,
                        projectId);
                    // Fallback to latest compat version below
                }
            }

            // Fallback to latest compatible version
            if (version == null)
            {
                var loaderCandidates = string.IsNullOrEmpty(loader) ? Array.Empty<string>() : compat.CompatibleLoaderNames;
                version = await provider.GetLatestVersionAsync(projectId, mcVersion, loaderCandidates);
            }

            if (version == null)
            {
                var projectInfo = await provider.GetProjectInfoAsync(projectId);
                string title = projectInfo?.Title ?? projectId;
                string? iconUrl = projectInfo?.IconUrl;

                var mcCandidates = ModrinthService.BuildMinecraftVersionCandidates(mcVersion);
                string triedMcVersions = string.Join(" or ", mcCandidates.Where(c => !string.IsNullOrEmpty(c)));
                
                var loaderNamesToPrint = string.IsNullOrEmpty(loader) ? new[] { "Any" } : compat.CompatibleLoaderNames.Select(l => FirstCharToUpper(l));
                string triedLoaders = string.Join("/", loaderNamesToPrint);
                string errorMsg = string.IsNullOrEmpty(triedMcVersions)
                    ? $"No compatible {triedLoaders} version found."
                    : $"No compatible {triedLoaders} version found for Minecraft {triedMcVersions}.";

                results.Add(new ResolvedDependency
                {
                    ProjectId = projectId,
                    ProjectTitle = title,
                    Type = depType,
                    Error = errorMsg,
                    IsAlreadyInstalled = alreadyInstalled,
                    IsCheckboxEnabled = false,
                    IconUrl = iconUrl,
                    Provider = provider.Name
                });
                return results;
            }

            // Re-check installed status with title fallback if initially false
            if (!alreadyInstalled && version != null && !string.IsNullOrWhiteSpace(version.ProjectTitle))
            {
                alreadyInstalled = await _manifestService.IsInstalledAsync(serverDir, provider.Name, projectId, compat, version.ProjectTitle, null);
            }

            // Phase 2: Canonical ID Check
            string canonicalId = version!.ProjectId.ToLowerInvariant();
            var canonicalExisting = results.FirstOrDefault(r => r.ProjectId.Equals(canonicalId, StringComparison.OrdinalIgnoreCase));

            if (canonicalExisting != null)
            {
                // Map the requested alias to the existing canonical result for future cycle detection
                canonicalExisting.IdAlias = normalizedId;

                if (depType == DependencyType.Required && canonicalExisting.Type == DependencyType.Optional)
                {
                    canonicalExisting.Type = DependencyType.Required;
                    if (!canonicalExisting.IsAlreadyInstalled) canonicalExisting.IsSelected = true;
                }
                return results;
            }

            if (canonicalId != normalizedId)
            {
                if (visited.Contains(canonicalId)) return results;
                visited.Add(canonicalId);
            }

            bool isCheckboxEnabled = depType switch
            {
                DependencyType.Required => alreadyInstalled, // Enabled if already installed (optional reinstall)
                DependencyType.Optional => true,
                _ => false
            };

            bool isSelected = false;
            if (!alreadyInstalled)
            {
                // If not installed, Required and Optional are selected by default
                isSelected = (depType == DependencyType.Required || depType == DependencyType.Optional);
            }
            else
            {
                // If already installed, only pre-select the root item (the item the user clicked "Reinstall" on)
                isSelected = isRoot;
            }

            var resolved = new ResolvedDependency
            {
                ProjectId = version.ProjectId,
                ProjectTitle = version.ProjectTitle,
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
                IdAlias = normalizedId,
                Warning = version.Warnings.FirstOrDefault(),
                ClientSide = version.ClientSide,
                ServerSide = version.ServerSide,
                SelectedLoader = version.SelectedLoader,
                MatchedMinecraftVersion = version.MatchedMinecraftVersion,
                IconUrl = version.IconUrl,
                Provider = provider.Name,
                ProjectType = version.ProjectType,
                IsRoot = isRoot,
                TargetLocation = ResolveTargetLocation(version.ProjectType, version.SelectedLoader, compat)
            };

            results.Add(resolved);

            if (version.Dependencies != null)
            {
                string effectiveLoader = string.IsNullOrEmpty(loader) ? (version.SelectedLoader ?? "") : loader;
                string effectiveMc = string.IsNullOrEmpty(mcVersion) ? (version.MatchedMinecraftVersion ?? "") : mcVersion;
                EngineCompatibility effectiveCompat = (compat.SupportsMods || compat.SupportsPlugins || string.IsNullOrEmpty(effectiveLoader))
                    ? compat
                    : new EngineCompatibility(effectiveLoader);

                foreach (var dep in version.Dependencies)
                {
                    if (dep.Type == DependencyType.Incompatible) continue;
                    if (dep.Type == DependencyType.Embedded) continue;

                    await ResolveRecursiveAsync(provider, serverDir, dep.ProjectId, dep.VersionId, effectiveMc, effectiveLoader, results, visited, dep.Type, effectiveCompat, false);
                }
            }

            return results;
        }

        internal static bool IsPluginResolvedItem(string? projectType, string? selectedLoader, EngineCompatibility compat)
        {
            if (!string.IsNullOrWhiteSpace(selectedLoader))
            {
                string normalizedLoader = selectedLoader.Trim().ToLowerInvariant();
                if (normalizedLoader is "paper" or "spigot" or "bukkit" or "purpur" or "folia")
                {
                    return true;
                }
                if (normalizedLoader is "fabric" or "forge" or "neoforge" or "quilt")
                {
                    return false;
                }
            }

            if (string.Equals(projectType, "plugin", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return !compat.SupportsMods && compat.SupportsPlugins;
        }

        private static string? ResolveTargetLocation(string? projectType, string? selectedLoader, EngineCompatibility compat)
        {
            if (IsPluginResolvedItem(projectType, selectedLoader, compat))
            {
                return "plugins/";
            }
            if (string.Equals(projectType, "mod", StringComparison.OrdinalIgnoreCase) || compat.SupportsMods)
            {
                return "mods/";
            }
            return !string.IsNullOrEmpty(compat.PrimaryAddonSubDir) ? $"{compat.PrimaryAddonSubDir}/" : null;
        }
    }
}

