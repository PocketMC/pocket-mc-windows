using PocketMC.Application.Services.Networking;
using PocketMC.Application.Services.Instances;
using PocketMC.Desktop.Localization;
using PocketMC.Infrastructure.Instances;
using PocketMC.Domain.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Infrastructure.Networking;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Desktop.Features.Instances.Dialogs;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Features.Console;
using Microsoft.Extensions.DependencyInjection;

namespace PocketMC.Desktop.Features.Instances.Services;

public class ServerLifecycleService : IServerLifecycleService, IDisposable
{
    private readonly ServerProcessManager _processManager;
    private readonly InstanceRegistry _registry;
    private readonly PortPreflightService _portPreflightService;
    private readonly PortProbeService _portProbeService;
    private readonly PortLeaseRegistry _portLeaseRegistry;
    private readonly PortRecoveryService _portRecoveryService;
    private readonly INotificationService _notificationService;
    private readonly ILogger<ServerLifecycleService> _logger;
    private readonly PocketMC.Application.Services.Shell.ApplicationState _appState;
    private readonly GeyserProvisioningService _geyserProvisioningService;
    private readonly PocketMC.Application.Interfaces.Instances.IGeyserDetector _geyserDetector;
    private readonly IAppNavigationService _navigationService;
    private readonly IServiceProvider _serviceProvider;
    private string _appRootPath => _appState.GetRequiredAppRootPath();

    private readonly ConcurrentDictionary<Guid, int> _consecutiveRestarts = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _lastStartTime = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _restartCancellations = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _sessionStartTimes = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _startLocks = new();

    public event Action<Guid, ServerState>? OnInstanceStateChanged;
    public event Action<Guid, int>? OnRestartCountdownTick;

    public ServerLifecycleService(
        ServerProcessManager processManager,
        InstanceRegistry registry,
        PortPreflightService portPreflightService,
        PortProbeService portProbeService,
        PortLeaseRegistry portLeaseRegistry,
        PortRecoveryService portRecoveryService,
        INotificationService notificationService,
        ILogger<ServerLifecycleService> logger,
        PocketMC.Application.Services.Shell.ApplicationState appState,
        GeyserProvisioningService geyserProvisioningService,
        PocketMC.Application.Interfaces.Instances.IGeyserDetector geyserDetector,
        IAppNavigationService navigationService,
        IServiceProvider serviceProvider)
    {
        _processManager = processManager;
        _registry = registry;
        _portPreflightService = portPreflightService;
        _portProbeService = portProbeService;
        _portLeaseRegistry = portLeaseRegistry;
        _portRecoveryService = portRecoveryService;
        _notificationService = notificationService;
        _logger = logger;
        _appState = appState;
        _geyserProvisioningService = geyserProvisioningService;
        _geyserDetector = geyserDetector;
        _navigationService = navigationService;
        _serviceProvider = serviceProvider;

        _processManager.OnInstanceStateChanged += HandleInstanceStateChanged;
        _processManager.OnServerCrashed += HandleProcessManagerServerCrashed;
        _processManager.OnCrashAnalyzed += HandleProcessManagerCrashAnalyzed;
    }

    public async Task StartAsync(InstanceMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(meta);

        SemaphoreSlim startLock = _startLocks.GetOrAdd(meta.Id, static _ => new SemaphoreSlim(1, 1));
        bool leasesAcquired = false;
        int recoveryAttempt = 0;

        await startLock.WaitAsync();
        try
        {
            if (_processManager.IsRunning(meta.Id))
                throw new InvalidOperationException(L.F("Server '{0}' is already running.", meta.Name));

            string instancePath = _registry.GetPath(meta.Id)
                ?? throw new DirectoryNotFoundException(L.F("Could not locate directory for instance {0}.", meta.Name));

            if (_geyserDetector.IsGeyserInstalled(instancePath))
            {
                _geyserProvisioningService.PatchGeyserConfigPort(instancePath, meta.GeyserBedrockPort ?? 19132);
            }

            while (true)
            {
                try
                {
                    var preflightResult = _portPreflightService.Check(meta, instancePath);
                    if (!preflightResult.IsSuccessful)
                        throw CreatePortReliabilityException(new[] { preflightResult }, recoveryAttempt);

                    IReadOnlyList<PortCheckRequest> portRequests = _portPreflightService.BuildRequests(meta, instancePath);
                    PortCheckResult[] failedProbeResults = _portProbeService.ProbeMany(portRequests)
                        .Where(result => !result.IsSuccessful)
                        .ToArray();

                    if (failedProbeResults.Length > 0)
                        throw CreatePortReliabilityException(failedProbeResults, recoveryAttempt);

                    leasesAcquired = true;
                    PortCheckResult? leaseFailure = TryReservePortLeases(meta, instancePath, portRequests);
                    if (leaseFailure != null)
                        throw CreatePortReliabilityException(new[] { leaseFailure }, recoveryAttempt);

                    break;
                }
                catch (PortReliabilityException ex) when (TryGetRecoveryDelay(ex.PrimaryResult, recoveryAttempt, out TimeSpan retryDelay))
                {
                    if (leasesAcquired)
                    {
                        CleanupInstanceNetworking(meta.Id);
                        leasesAcquired = false;
                    }

                    LogPortRecoveryAttempt(meta, ex.PrimaryResult, retryDelay, recoveryAttempt);
                    recoveryAttempt++;
                    await Task.Delay(retryDelay);
                }
            }

            if (_lastStartTime.TryGetValue(meta.Id, out var last) && (DateTime.UtcNow - last).TotalMinutes > 10)
                _consecutiveRestarts[meta.Id] = 0;

            _lastStartTime[meta.Id] = DateTime.UtcNow;
            _sessionStartTimes[meta.Id] = DateTime.UtcNow;
            await _processManager.StartProcessAsync(meta, _appRootPath);
        }
        catch (PortReliabilityException ex)
        {
            if (leasesAcquired)
            {
                CleanupInstanceNetworking(meta.Id);
                _sessionStartTimes.TryRemove(meta.Id, out _);
            }

            LogPortReliabilityFailure(meta, ex.Results);
            throw;
        }
        catch
        {
            if (leasesAcquired)
            {
                CleanupInstanceNetworking(meta.Id);
                _sessionStartTimes.TryRemove(meta.Id, out _);
            }

            throw;
        }
        finally
        {
            startLock.Release();
        }
    }

    public async Task StopAsync(Guid instanceId)
    {
        AbortRestartDelay(instanceId);
        await _processManager.StopProcessAsync(instanceId);
        CleanupInstanceNetworking(instanceId);
    }

    public void Kill(Guid instanceId)
    {
        AbortRestartDelay(instanceId);
        _processManager.KillProcess(instanceId);
        CleanupInstanceNetworking(instanceId);
    }

    public void KillAll()
    {
        Guid[] instanceIds = _processManager.ActiveProcesses.Keys
            .Concat(_portLeaseRegistry.GetAllLeases()
                .Where(lease => lease.InstanceId.HasValue)
                .Select(lease => lease.InstanceId!.Value))
            .Distinct()
            .ToArray();

        CancelAllRestartDelays();
        _processManager.KillAll();

        foreach (Guid instanceId in instanceIds)
        {
            CleanupInstanceNetworking(instanceId);
        }
    }

    public bool IsRunning(Guid instanceId) => _processManager.IsRunning(instanceId);
    public bool IsWaitingToRestart(Guid instanceId) => _restartCancellations.ContainsKey(instanceId);

    public void AbortRestartDelay(Guid instanceId)
    {
        CancelRestartDelay(instanceId, notifyStateChange: true);
    }

    public async Task ReleaseInstanceAsync(Guid instanceId)
    {
        if (_processManager.IsRunning(instanceId))
        {
            await StopAsync(instanceId);
        }

        CancelRestartDelay(instanceId, notifyStateChange: false);
        _processManager.ReleaseInstance(instanceId);
        CleanupInstanceNetworking(instanceId);
    }

    public IServerProcess? GetProcess(Guid instanceId) => _processManager.GetProcess(instanceId);

    /// <summary>
    /// Gets the UTC timestamp of when the current/last session started, or null if never started.
    /// </summary>
    public DateTime? GetSessionStartTime(Guid instanceId) =>
        _sessionStartTimes.TryGetValue(instanceId, out var time) ? time : null;

    public async Task RestartAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        var meta = _registry.GetById(instanceId);
        if (meta == null || cancellationToken.IsCancellationRequested) return;

        await StopAsync(instanceId);
        if (cancellationToken.IsCancellationRequested) return;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _restartCancellations[instanceId] = linkedCts;

        try
        {
            await Task.Delay(800, linkedCts.Token);
            if (linkedCts.Token.IsCancellationRequested) return;
            await StartAsync(meta);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _restartCancellations.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(instanceId, linkedCts));
        }
    }

    /// <summary>
    /// Releases lifecycle event subscriptions and any residual networking state.
    /// </summary>
    public void Dispose()
    {
        _processManager.OnInstanceStateChanged -= HandleInstanceStateChanged;
        _processManager.OnServerCrashed -= HandleProcessManagerServerCrashed;
        _processManager.OnCrashAnalyzed -= HandleProcessManagerCrashAnalyzed;

        CancelAllRestartDelays();
        ReleaseResidualNetworkingState();

        foreach (SemaphoreSlim startLock in _startLocks.Values)
        {
            startLock.Dispose();
        }

        _startLocks.Clear();
        _sessionStartTimes.Clear();
        _lastStartTime.Clear();
        _consecutiveRestarts.Clear();
    }

    private void HandleProcessManagerCrashAnalyzed(Guid instanceId, CrashAnalysisResult analysis)
    {
        var meta = _registry.GetById(instanceId);
        if (meta == null) return;

        _logger.LogWarning("Server '{ServerName}' crashed ({Category}): {Title} - {Summary}",
            meta.Name, analysis.Category, analysis.Title, analysis.Summary);

        System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            try
            {
                var providerFactory = _serviceProvider.GetService<PocketMC.Application.Interfaces.AI.ILlmProviderFactory>();
                var dialog = new ServerCrashDialogWindow();
                dialog.Populate(
                    meta.Name,
                    meta.ServerType,
                    meta.MinecraftVersion,
                    analysis,
                    _appState,
                    providerFactory,
                    onOpenConsole: () =>
                    {
                        try
                        {
                            string? instancePath = _registry.GetPath(meta.Id);
                            if (string.IsNullOrWhiteSpace(instancePath) || !Directory.Exists(instancePath)) return;

                            var process = _processManager.GetProcess(meta.Id);
                            var consolePage = process != null
                                ? ActivatorUtilities.CreateInstance<ServerConsolePage>(_serviceProvider, meta, process, instancePath)
                                : ActivatorUtilities.CreateInstance<ServerConsolePage>(_serviceProvider, meta, instancePath);

                            _navigationService.NavigateToDetailPage(
                                consolePage,
                                $"Console: {meta.Name}",
                                DetailRouteKind.ServerConsole,
                                DetailBackNavigation.Dashboard,
                                true);
                        }
                        catch (Exception navEx)
                        {
                            _logger.LogWarning(navEx, "Failed to open console for server '{ServerName}'.", meta.Name);
                        }
                    });

                var mainWindow = System.Windows.Application.Current?.MainWindow;
                if (mainWindow != null && mainWindow.IsLoaded && mainWindow.IsVisible)
                {
                    dialog.Owner = mainWindow;
                }
                dialog.Show();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to display server crash dialog for '{ServerName}'.", meta.Name);
            }
        });
    }

    private async void HandleProcessManagerServerCrashed(Guid instanceId, string _)
    {
        try
        {
            await HandleServerCrashAsync(instanceId);
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Crash recovery was cancelled for instance {InstanceId}.", instanceId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while processing crash recovery for instance {InstanceId}.", instanceId);
        }
    }

    private async Task HandleServerCrashAsync(Guid instanceId)
    {
        CleanupInstanceNetworking(instanceId);

        var meta = _registry.GetById(instanceId);
        if (meta == null || !meta.EnableAutoRestart) return;

        var proc = _processManager.GetProcess(instanceId);
        if (proc?.LastCrashAnalysis?.Category == CrashCategory.PaperclipCacheIntegrity)
        {
            _notificationService.ShowInformation("Auto-Restart Paused", L.T("Paperclip rejected a download. Start manually to retry after checking your connection."));
            return;
        }
        if (proc?.LastCrashAnalysis?.IsFatalModConfigurationError == true)
        {
            _logger.LogInformation("Auto-restart skipped for '{ServerName}' due to fatal mod/dependency configuration error.", meta.Name);
            _notificationService.ShowInformation("Auto-Restart Paused", L.F("Server '{0}' stopped due to a missing mod or dependency error. Fix the required mods before restarting.", meta.Name));
            return;
        }

        int attempts = _consecutiveRestarts.GetOrAdd(instanceId, 0);
        if (attempts >= meta.MaxAutoRestarts)
        {
            _notificationService.ShowInformation("Restart Limit Reached", L.F("Server '{0}' stopped after {1} failed restarts.", meta.Name, attempts));
            return;
        }

        var cts = new CancellationTokenSource();
        _restartCancellations[instanceId] = cts;
        var delay = (int)Math.Min(meta.AutoRestartDelaySeconds * Math.Pow(2, attempts), 300);

        try
        {
            for (int i = delay; i > 0; i--)
            {
                if (cts.Token.IsCancellationRequested) return;
                OnRestartCountdownTick?.Invoke(instanceId, i);
                await Task.Delay(1000, cts.Token);
            }
            _consecutiveRestarts[instanceId] = attempts + 1;
            await StartAsync(meta);
        }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException ex) when (_processManager.IsRunning(instanceId))
        {
            _logger.LogDebug(ex, "Auto-restart skipped for '{ServerName}' because the server is already running.", meta.Name);
        }
        catch (PortReliabilityException ex)
        {
            _notificationService.ShowInformation("Restart Blocked", L.F("Server '{0}' could not restart.\n\n{1}", meta.Name, ex.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Auto-restart failed for server '{ServerName}'.", meta.Name);
            _notificationService.ShowInformation("Restart Failed", L.F("Server '{0}' could not restart automatically.", meta.Name));
        }
        finally
        {
            _restartCancellations.TryRemove(instanceId, out _);
            cts.Dispose();
        }
    }

    private void HandleInstanceStateChanged(Guid instanceId, ServerState state)
    {
        if (state == ServerState.Stopped || state == ServerState.Crashed)
        {
            CleanupInstanceNetworking(instanceId);
        }

        if (state == ServerState.Online)
        {
            var meta = _registry.GetById(instanceId);
            if (meta != null && _appState.Settings.EnableServerOnlineNotifications)
            {
                _notificationService.ShowServerOnline(meta.Name, meta.MinecraftVersion, meta.ServerType);
            }
        }

        OnInstanceStateChanged?.Invoke(instanceId, state);
    }

    private PortCheckResult? TryReservePortLeases(InstanceMetadata meta, string instancePath, IReadOnlyList<PortCheckRequest> portRequests)
    {
        foreach (PortCheckRequest request in portRequests)
        {
            var lease = new PortLease(
                request.Port,
                request.Protocol,
                request.IpMode,
                meta.Id,
                meta.Name,
                instancePath,
                request.BindAddress);

            if (_portLeaseRegistry.TryReserve(lease, out PortLease? conflictingLease))
            {
                continue;
            }

            var conflict = new PortConflictInfo(
                PortFailureCode.InUseByPocketMcInstance,
                request.Port,
                request.Protocol,
                request.IpMode,
                request.BindAddress,
                existingLease: conflictingLease,
                details: conflictingLease?.InstanceName == null
                    ? "Another PocketMC startup already reserved the required port binding."
                    : L.F("Instance '{0}' already reserved the required port binding.", conflictingLease.InstanceName));

            var recommendation = new PortRecoveryRecommendation(
                PortFailureCode.InUseByPocketMcInstance,
                "Release the competing PocketMC lease",
                conflictingLease?.InstanceName == null
                    ? "Wait for the other PocketMC startup to finish or change this instance to a different port."
                    : L.F("Stop '{0}' or change this instance to a different port.", conflictingLease.InstanceName),
                suggestedProtocol: request.Protocol,
                suggestedIpMode: request.IpMode,
                canAutoApply: false,
                requiresUserAction: true);

            return new PortCheckResult(
                request,
                isSuccessful: false,
                canBindLocally: false,
                failureCode: PortFailureCode.InUseByPocketMcInstance,
                failureMessage: L.F("Port {0} is already reserved by another PocketMC instance.", request.Port),
                lease: null,
                conflicts: new[] { conflict },
                recommendations: new[] { recommendation });
        }

        return null;
    }

    private void CleanupInstanceNetworking(Guid instanceId)
    {
        int released = _portLeaseRegistry.ReleaseInstance(instanceId);
        _appState.ClearTunnelAddress(instanceId);

        if (released > 0)
        {
            _logger.LogDebug("Released {LeaseCount} port lease(s) for instance {InstanceId}.", released, instanceId);
        }
    }

    private bool CancelRestartDelay(Guid instanceId, bool notifyStateChange)
    {
        if (!_restartCancellations.TryRemove(instanceId, out CancellationTokenSource? cts))
        {
            return false;
        }

        cts.Cancel();
        CleanupInstanceNetworking(instanceId);
        _logger.LogDebug("Cancelled the pending auto-restart delay for instance {InstanceId}.", instanceId);

        if (notifyStateChange)
        {
            OnInstanceStateChanged?.Invoke(instanceId, ServerState.Crashed);
        }

        return true;
    }

    private void CancelAllRestartDelays()
    {
        Guid[] waitingInstanceIds = _restartCancellations.Keys.ToArray();
        foreach (Guid instanceId in waitingInstanceIds)
        {
            CancelRestartDelay(instanceId, notifyStateChange: false);
        }
    }

    private void ReleaseResidualNetworkingState()
    {
        Guid[] instanceIds = _portLeaseRegistry.GetAllLeases()
            .Where(lease => lease.InstanceId.HasValue)
            .Select(lease => lease.InstanceId!.Value)
            .Concat(_sessionStartTimes.Keys)
            .Distinct()
            .ToArray();

        foreach (Guid instanceId in instanceIds)
        {
            CleanupInstanceNetworking(instanceId);
        }
    }

    private void LogPortReliabilityFailure(InstanceMetadata meta, IReadOnlyList<PortCheckResult> results)
    {
        foreach (PortCheckResult result in results.Where(x => !x.IsSuccessful))
        {
            _logger.LogWarning(
                "Port startup validation failed for '{ServerName}' ({InstanceId}). Code={FailureCode}, Binding={Binding}, Engine={Engine}, Port={Port}, Protocol={Protocol}, IpMode={IpMode}, Message={Message}",
                meta.Name,
                meta.Id,
                result.FailureCode,
                result.Request.BindingRole,
                result.Request.Engine,
                result.Request.Port,
                result.Request.Protocol,
                result.Request.IpMode,
                result.FailureMessage);
        }
    }

    private PortReliabilityException CreatePortReliabilityException(IEnumerable<PortCheckResult> results, int attemptNumber)
    {
        PortCheckResult[] enhancedResults = results
            .Select(result => AddRecoveryRecommendation(result, attemptNumber))
            .ToArray();

        return new PortReliabilityException(enhancedResults);
    }

    private PortCheckResult AddRecoveryRecommendation(PortCheckResult result, int attemptNumber)
    {
        PortRecoveryRecommendation recommendation = _portRecoveryService.Recommend(
            result,
            attemptNumber,
            allowAutoPortSwitch: false);

        return new PortCheckResult(
            result.Request,
            result.IsSuccessful,
            result.CanBindLocally,
            result.FailureCode,
            result.FailureMessage,
            result.Lease,
            result.Conflicts,
            new[] { recommendation }.Concat(result.Recommendations),
            result.CheckedAtUtc);
    }

    private bool TryGetRecoveryDelay(PortCheckResult result, int attemptNumber, out TimeSpan retryDelay)
    {
        PortRecoveryRecommendation? recommendation = result.Recommendations.FirstOrDefault(x =>
            x.Action == PortRecoveryAction.WaitWithBackoff &&
            x.AttemptNumber == attemptNumber);

        if (recommendation?.RetryDelay.HasValue == true)
        {
            retryDelay = recommendation.RetryDelay.Value;
            return true;
        }

        retryDelay = TimeSpan.Zero;
        return false;
    }

    private void LogPortRecoveryAttempt(
        InstanceMetadata meta,
        PortCheckResult result,
        TimeSpan retryDelay,
        int attemptNumber)
    {
        _logger.LogInformation(
            "Port startup validation for '{ServerName}' ({InstanceId}) failed with {FailureCode} on port {Port}. Retrying after {DelaySeconds}s. Attempt={AttemptNumber}.",
            meta.Name,
            meta.Id,
            result.FailureCode,
            result.Request.Port,
            retryDelay.TotalSeconds,
            attemptNumber + 1);
    }


}

