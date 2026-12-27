using PocketMC.Application.Services.Players;
using PocketMC.Application.Services.Instances;
using PocketMC.Domain.Models;

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Application.Interfaces;
using PocketMC.Infrastructure;
using PocketMC.Infrastructure.Players;

namespace PocketMC.Infrastructure.Instances;

/// <summary>
/// Low-level process tracker that manages concrete OS process interactions.
/// </summary>
public class ServerProcessManager
{
    public static int CalculateRestartDelaySeconds(int baseDelay, int attempt)
    {
        return (int)Math.Min(baseDelay * Math.Pow(2, attempt), 300);
    }

    private readonly JobObject _jobObject;
    private readonly InstanceManager _instanceManager;
    private readonly InstanceRegistry _registry;
    private readonly ServerLaunchConfigurator _launchConfigurator;
    private readonly PlayerListParser _playerListParser;
    private readonly ILogger<ServerProcessManager> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly PocketMC.Application.Services.Shell.ApplicationState? _applicationState;
    private readonly ConcurrentDictionary<Guid, ServerProcess> _activeProcesses = new();
    private readonly ConcurrentDictionary<Guid, ServerProcess> _historicalProcesses = new();

    public ServerProcessManager(
        JobObject jobObject,
        InstanceManager instanceManager,
        InstanceRegistry registry,
        ServerLaunchConfigurator launchConfigurator,
        PlayerListParser playerListParser,
        ILogger<ServerProcessManager> logger,
        ILoggerFactory loggerFactory,
        PocketMC.Application.Services.Shell.ApplicationState? applicationState = null)
    {
        _jobObject = jobObject;
        _instanceManager = instanceManager;
        _registry = registry;
        _launchConfigurator = launchConfigurator;
        _playerListParser = playerListParser;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _applicationState = applicationState;
    }

    public event Action<Guid, ServerState>? OnInstanceStateChanged;
    public event Action<Guid, string>? OnServerCrashed;
    public event Action<Guid, CrashAnalysisResult>? OnCrashAnalyzed;

    public ConcurrentDictionary<Guid, ServerProcess> ActiveProcesses => _activeProcesses;

    public async Task<ServerProcess> StartProcessAsync(InstanceMetadata meta, string appRootPath)
    {
        var instancePath = _registry.GetPath(meta.Id)
            ?? throw new DirectoryNotFoundException($"Could not locate directory for instance {meta.Name}.");

        if (InstanceFileTransaction.Recover(instancePath))
        {
            _registry.Refresh();
            meta = _registry.GetById(meta.Id) ?? throw new InvalidOperationException("Recovered instance metadata could not be reloaded.");
        }

        var serverProcess = new ServerProcess(
            meta.Id,
            _jobObject,
            _launchConfigurator,
            _playerListParser,
            _loggerFactory.CreateLogger<ServerProcess>(),
            _applicationState?.Settings.ConsoleBufferSize ?? 5000);

        if (!_activeProcesses.TryAdd(meta.Id, serverProcess))
        {
            serverProcess.Dispose();
            throw new InvalidOperationException($"Server '{meta.Name}' is already running or starting.");
        }

        if (_historicalProcesses.TryRemove(meta.Id, out var oldProcess) && !ReferenceEquals(oldProcess, serverProcess))
        {
            serverProcess.PreviousCrashAnalysis = oldProcess.LastCrashAnalysis;
            serverProcess.PaperclipRepairAttempted = oldProcess.LastCrashAnalysis?.Category == CrashCategory.PaperclipCacheIntegrity && oldProcess.PaperclipRepairAttempted;
            oldProcess.Dispose();
        }

        _historicalProcesses[meta.Id] = serverProcess;

        serverProcess.OnStateChanged += state =>
        {
            OnInstanceStateChanged?.Invoke(meta.Id, state);
            if (state == ServerState.Stopped || state == ServerState.Crashed)
                ((ICollection<KeyValuePair<Guid, ServerProcess>>)_activeProcesses).Remove(new(meta.Id, serverProcess));
        };

        serverProcess.OnServerCrashed += crashLog => OnServerCrashed?.Invoke(meta.Id, crashLog);
        serverProcess.OnCrashAnalyzed += analysis => OnCrashAnalyzed?.Invoke(meta.Id, analysis);

        try
        {
            await serverProcess.StartAsync(meta, instancePath, appRootPath);
            meta.LastPlayedAt = DateTime.UtcNow;
            _instanceManager.SaveMetadata(meta, instancePath);
        }
        catch
        {
            ((ICollection<KeyValuePair<Guid, ServerProcess>>)_activeProcesses).Remove(new(meta.Id, serverProcess));
            serverProcess.Dispose();
            throw;
        }

        return serverProcess;
    }

    public async Task StopProcessAsync(Guid instanceId)
    {
        if (_activeProcesses.TryGetValue(instanceId, out var process))
            await process.StopAsync();
    }

    public void KillProcess(Guid instanceId)
    {
        if (_activeProcesses.TryGetValue(instanceId, out var process))
            process.Kill();
    }

    public bool IsRunning(Guid instanceId)
    {
        return _activeProcesses.TryGetValue(instanceId, out var process) &&
               process.State != ServerState.Stopped &&
               process.State != ServerState.Crashed;
    }

    public ServerProcess? GetProcess(Guid instanceId)
    {
        if (_activeProcesses.TryGetValue(instanceId, out var process)) return process;
        _historicalProcesses.TryGetValue(instanceId, out var historical);
        return historical;
    }

    public void ReleaseInstance(Guid instanceId)
    {
        if (_activeProcesses.TryRemove(instanceId, out var active))
        {
            _historicalProcesses[instanceId] = active;
        }
        if (_historicalProcesses.TryRemove(instanceId, out var historical))
        {
            historical.Dispose();
        }
    }

    internal void SetRunningForTest(Guid instanceId)
    {
        var proc = new ServerProcess(
            instanceId,
            _jobObject,
            _launchConfigurator,
            _playerListParser,
            _loggerFactory.CreateLogger<ServerProcess>(),
            _applicationState?.Settings.ConsoleBufferSize ?? 5000);
        proc.SetStateForTest(ServerState.Online);
        _activeProcesses[instanceId] = proc;
    }

    public void KillAll()
    {
        foreach (var kvp in _activeProcesses)
        {
            try { kvp.Value.Kill(); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to kill server instance {InstanceId}.", kvp.Key); }
        }
        _activeProcesses.Clear();
    }
}

