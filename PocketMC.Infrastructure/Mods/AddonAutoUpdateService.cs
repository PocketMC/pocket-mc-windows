using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Infrastructure.Marketplace;
using PocketMC.Infrastructure.Mods;
using PocketMC.Infrastructure;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Mods;
using PocketMC.Application.Interfaces.Mods;

namespace PocketMC.Infrastructure.Mods;

/// <summary>
/// Orchestrates automatic addon and data pack update checks and installation at server startup.
/// Shows the update selection dialog when updates are available.
/// </summary>
public sealed class AddonAutoUpdateService
{
    private readonly AddonUpdateCheckService _checkService;
    private readonly AddonUpdateService _updateService;
    private readonly AddonManifestService _manifestService;
    private readonly AddonInventoryService _inventoryService;
    private readonly IAddonAutoUpdateDialog _dialog;
    private readonly ILogger<AddonAutoUpdateService> _logger;
    private readonly DataPackInstallService? _dataPackService;
    private readonly ServerResourcePackService? _resourcePackService;

    public AddonAutoUpdateService(
        AddonUpdateCheckService checkService,
        AddonUpdateService updateService,
        AddonManifestService manifestService,
        AddonInventoryService inventoryService,
        IAddonAutoUpdateDialog dialog,
        ILogger<AddonAutoUpdateService> logger,
        DataPackInstallService? dataPackService = null,
        ServerResourcePackService? resourcePackService = null)
    {
        _checkService = checkService;
        _updateService = updateService;
        _manifestService = manifestService;
        _inventoryService = inventoryService;
        _dialog = dialog;
        _logger = logger;
        _dataPackService = dataPackService;
        _resourcePackService = resourcePackService;
    }

    /// <summary>
    /// Checks enabled marketplace-tracked addons, data packs, and server resource pack for updates
    /// according to instance settings and, if any are found, shows the update selection dialog on the UI thread.
    /// Returns true if any updates were installed, false otherwise.
    /// </summary>
    public async Task<bool> CheckAndPromptUpdatesAsync(
        InstanceMetadata metadata,
        string serverDir,
        CancellationToken cancellationToken = default)
    {
        bool checkAddons = metadata.AutoUpdateAddons && metadata.Compatibility.SupportsModrinth;
        bool checkDataPacks = metadata.AutoUpdateDataPacks && metadata.Compatibility.IsJavaEngine && _dataPackService != null;
        bool checkResourcePack = metadata.AutoUpdateResourcePack && metadata.Compatibility.IsJavaEngine && _resourcePackService != null;

        if (!checkAddons && !checkDataPacks && !checkResourcePack)
        {
            _logger.LogDebug("Auto-update skipped for '{InstanceName}' ({ServerType}).", metadata.Name, metadata.ServerType);
            return false;
        }

        _logger.LogInformation("Auto-update: checking updates for '{InstanceName}'...", metadata.Name);

        var updatable = new List<AutoUpdateCandidate>();
        if (checkAddons)
        {
            await CollectAddonCandidatesAsync(metadata, serverDir, updatable, cancellationToken);
        }

        string? worldDir = null;
        if (checkDataPacks)
        {
            worldDir = WorldPathResolver.Resolve(serverDir, metadata);
            await CollectDataPackCandidatesAsync(metadata, serverDir, worldDir, updatable, cancellationToken);
        }

        if (checkResourcePack)
        {
            await CollectResourcePackCandidateAsync(metadata, serverDir, updatable, cancellationToken);
        }

        if (updatable.Count == 0)
        {
            _logger.LogInformation("Auto-update: all checked items are up to date for '{InstanceName}'.", metadata.Name);
            return false;
        }

        _logger.LogInformation("Auto-update: {Count} update(s) available for '{InstanceName}'.", updatable.Count, metadata.Name);

        var itemKinds = new Dictionary<AutoUpdateDialogItem, AutoUpdateCandidateKind>(ReferenceEqualityComparer.Instance);
        var dialogItems = new List<AutoUpdateDialogItem>(updatable.Count);

        foreach (var c in updatable)
        {
            var dialogItem = new AutoUpdateDialogItem(
                c.DisplayName,
                c.InstalledVersion,
                c.LatestVersion,
                new AddonUpdateCheckResult
                {
                    IsUpdateAvailable = true,
                    LatestVersionId = c.UpdateInfo.LatestVersionId,
                    LatestVersionName = c.UpdateInfo.LatestVersionName,
                    LatestFileName = c.UpdateInfo.LatestFileName,
                    LatestDownloadUrl = c.UpdateInfo.LatestDownloadUrl,
                    ProjectTitle = c.UpdateInfo.ProjectTitle,
                    Hash = c.UpdateInfo.Hash,
                    HashType = c.UpdateInfo.HashType,
                    ReleaseType = c.UpdateInfo.ReleaseType,
                    Warnings = c.UpdateInfo.Warnings?.ToList() ?? new List<string>()
                },
                c.OldFileName,
                c.Provider,
                c.ProjectId);

            itemKinds[dialogItem] = c.Kind;
            dialogItems.Add(dialogItem);
        }

        bool anyInstalled = await _dialog.ShowAutoUpdateDialogAsync(
            dialogItems,
            async (item, progress, ct) =>
            {
                itemKinds.TryGetValue(item, out var kind);
                switch (kind)
                {
                    case AutoUpdateCandidateKind.DataPack when _dataPackService != null && worldDir != null:
                        await _dataPackService.UpdateFromCheckResultAsync(
                            serverDir,
                            worldDir,
                            item.OldFileName,
                            item.UpdateInfo,
                            metadata.MinecraftVersion,
                            progress,
                            ct);
                        break;

                    case AutoUpdateCandidateKind.ResourcePack when _resourcePackService != null:
                        await _resourcePackService.ApplyUpdateAsync(
                            serverDir,
                            item.UpdateInfo,
                            metadata.MinecraftVersion,
                            syncProperty: null,
                            ct);
                        progress.Report(new DownloadProgress { BytesRead = 100, TotalBytes = 100 });
                        break;

                    default:
                        await _updateService.ApplyUpdateAsync(
                            serverDir,
                            item.OldFileName,
                            item.UpdateInfo,
                            item.Provider,
                            item.ProjectId,
                            metadata.Compatibility,
                            progress,
                            ct);
                        break;
                }
            });

        return anyInstalled;
    }

    private async Task CollectAddonCandidatesAsync(
        InstanceMetadata metadata,
        string serverDir,
        List<AutoUpdateCandidate> updatable,
        CancellationToken cancellationToken)
    {
        var manifest = await _manifestService.LoadManifestAsync(serverDir);
        if (manifest == null || manifest.Entries.Count == 0)
        {
            _logger.LogDebug("Auto-update: no addon manifest entries found for '{InstanceName}'.", metadata.Name);
            return;
        }

        var inventory = await _inventoryService.ScanAsync(metadata, serverDir, cancellationToken);
        if (inventory.Count == 0)
        {
            return;
        }

        foreach (var entry in manifest.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var matchingAddon = inventory.FirstOrDefault(a =>
                string.Equals(a.FileName, entry.FileName, StringComparison.OrdinalIgnoreCase) &&
                a.State == AddonState.Enabled);

            if (matchingAddon == null) continue;

            try
            {
                var result = await _checkService.CheckAsync(metadata, serverDir, matchingAddon, cancellationToken);
                if (result.Status == AddonUpdateStatus.UpdateAvailable && result.UpdateInfo != null)
                {
                    updatable.Add(new AutoUpdateCandidate
                    {
                        DisplayName = result.UpdateInfo.ProjectTitle ?? matchingAddon.DisplayName,
                        InstalledVersion = matchingAddon.Version ?? "unknown",
                        LatestVersion = result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? "new version",
                        UpdateInfo = result.UpdateInfo,
                        OldFileName = matchingAddon.FileName,
                        Provider = entry.Provider,
                        ProjectId = entry.ProjectId,
                        Kind = AutoUpdateCandidateKind.Addon
                    });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Auto-update: addon check failed for '{Provider}/{ProjectId}'.", entry.Provider, entry.ProjectId);
            }
        }
    }

    private async Task CollectDataPackCandidatesAsync(
        InstanceMetadata metadata,
        string serverDir,
        string worldDir,
        List<AutoUpdateCandidate> updatable,
        CancellationToken cancellationToken)
    {
        if (_dataPackService == null) return;

        var tracked = _dataPackService.GetTrackedMetadata(serverDir);
        if (tracked.Count == 0)
        {
            _logger.LogDebug("Auto-update: no data pack manifest entries found for '{InstanceName}'.", metadata.Name);
            return;
        }

        var enabledPacks = DataPackLibrary.List(worldDir)
            .Where(p => p.IsEnabled)
            .ToList();

        foreach (var pack in enabledPacks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!tracked.TryGetValue(pack.Name, out var entry)) continue;

            try
            {
                var result = await _dataPackService.CheckUpdateDetailedAsync(
                    serverDir,
                    pack.Name,
                    metadata.MinecraftVersion,
                    cancellationToken);

                if (result.Status == AddonUpdateStatus.UpdateAvailable && result.UpdateInfo != null)
                {
                    updatable.Add(new AutoUpdateCandidate
                    {
                        DisplayName = result.UpdateInfo.ProjectTitle ?? entry.ProjectTitle ?? entry.DisplayName ?? pack.Name,
                        InstalledVersion = !string.IsNullOrWhiteSpace(entry.VersionName) ? entry.VersionName! : (!string.IsNullOrWhiteSpace(entry.VersionId) ? entry.VersionId : "unknown"),
                        LatestVersion = result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? "new version",
                        UpdateInfo = result.UpdateInfo,
                        OldFileName = pack.Name,
                        Provider = entry.Provider,
                        ProjectId = entry.ProjectId,
                        Kind = AutoUpdateCandidateKind.DataPack
                    });
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Auto-update: data pack check failed for '{Provider}/{ProjectId}'.", entry.Provider, entry.ProjectId);
            }
        }
    }

    private async Task CollectResourcePackCandidateAsync(
        InstanceMetadata metadata,
        string serverDir,
        List<AutoUpdateCandidate> updatable,
        CancellationToken cancellationToken)
    {
        if (_resourcePackService == null) return;

        var state = _resourcePackService.LoadState(serverDir);
        if (state == null || !state.IsEnabled)
        {
            return;
        }

        try
        {
            var result = await _resourcePackService.CheckUpdateDetailedAsync(
                serverDir,
                metadata.MinecraftVersion,
                cancellationToken);

            if (result.Status == AddonUpdateStatus.UpdateAvailable && result.UpdateInfo != null)
            {
                var updatedState = _resourcePackService.LoadState(serverDir) ?? state;
                updatable.Add(new AutoUpdateCandidate
                {
                    DisplayName = result.UpdateInfo.ProjectTitle ?? updatedState.DisplayName,
                    InstalledVersion = !string.IsNullOrWhiteSpace(updatedState.VersionName)
                        ? updatedState.VersionName!
                        : (!string.IsNullOrWhiteSpace(updatedState.VersionId) ? updatedState.VersionId! : "unknown"),
                    LatestVersion = result.UpdateInfo.LatestVersionName ?? result.UpdateInfo.LatestVersionId ?? "new version",
                    UpdateInfo = result.UpdateInfo,
                    OldFileName = updatedState.FileName,
                    Provider = updatedState.Provider ?? "",
                    ProjectId = updatedState.ProjectId ?? "",
                    Kind = AutoUpdateCandidateKind.ResourcePack
                });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Auto-update: resource pack check failed for '{InstanceName}'.", metadata.Name);
        }
    }

    private enum AutoUpdateCandidateKind
    {
        Addon,
        DataPack,
        ResourcePack
    }

    private sealed class AutoUpdateCandidate
    {
        public string DisplayName { get; init; } = "";
        public string InstalledVersion { get; init; } = "unknown";
        public string LatestVersion { get; init; } = "new version";
        public AddonUpdateInfo UpdateInfo { get; init; } = null!;
        public string OldFileName { get; init; } = "";
        public string Provider { get; init; } = "";
        public string ProjectId { get; init; } = "";
        public AutoUpdateCandidateKind Kind { get; init; }
    }
}


