using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure;
using PocketMC.Domain.Storage;
using PocketMC.Domain.Security;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Networking;



using PocketMC.Infrastructure.Instances;
using PocketMC.Application.Services.Players;
using PocketMC.Infrastructure.Players;

using PocketMC.Application.Interfaces;
using PocketMC.Infrastructure.Instances.Diagnostics;

namespace PocketMC.Infrastructure.Instances;

/// <summary>
/// Wraps a single Minecraft server process.
/// Delegated launch configuration to ServerLaunchConfigurator.
/// </summary>
public class ServerProcess : IServerProcess, IDisposable
{
    private static readonly Regex PlayerCountRegex = new(@"There are (\d+) of a max", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private Process? _process;
    private TaskCompletionSource<Task>? _streamReadersReady;
    private readonly JobObject _jobObject;
    private readonly ServerLaunchConfigurator _launchConfigurator;
    private readonly PlayerListParser _playerListParser;
    private readonly ILogger<ServerProcess> _logger;
    private CancellationTokenSource? _startupCts;
    private readonly object _launchLock = new();
    private readonly InstanceOperationCoordinator _operations = new();
    private bool _disposed;
    private volatile bool _intentionalStop;
    private readonly ConcurrentDictionary<TaskCompletionSource<bool>, Regex> _outputWaiters = new();
    private readonly object _sessionLogLock = new();
    private readonly SemaphoreSlim _stdinLock = new(1, 1);
    private StreamWriter? _sessionLogWriter;
    private const int MAX_BUFFER_LINES = 5000;
    private const int MAX_CONSOLE_HISTORY_LINES = 100_000;
    private readonly int _consoleHistoryCapacity;

    public static int NormalizeConsoleHistoryCapacity(int requestedLines)
        => requestedLines <= 0 ? MAX_BUFFER_LINES : Math.Min(requestedLines, MAX_CONSOLE_HISTORY_LINES);
    private readonly object _playerListLock = new();
    private List<string> _onlinePlayerNames = new();
    private List<string> _pendingMultilinePlayerNames = new();
    private int? _pendingMultilinePlayerCount;
    private PlayerListContinuationStyle _pendingMultilineStyle = PlayerListContinuationStyle.None;
    private string _serverType = "Vanilla";

    // Health Check Flags
    private bool _hasLoggedMixinWarning;
    private bool _hasLoggedFmlWarning;

    private readonly ConsolePollClassifier _consolePollClassifier;
    private readonly object _consoleOutputLock = new();
    private readonly Queue<ConsoleOutputLine> _consoleOutput = new();
    private event Action<ConsoleOutputLine>? ConsoleLine;

    public sealed record ConsoleOutputLine(string Text, bool IsError, bool IsPeriodicPoll);

    // Subscribe and replay atomically so reopening the live console keeps provenance.
    public int SubscribeConsoleOutput(Action<ConsoleOutputLine> listener, int maxLines, Action<ConsoleOutputLine>? replayListener = null)
    {
        lock (_consoleOutputLock)
        {
            foreach (var line in _consoleOutput.TakeLast(Math.Max(1, maxLines))) (replayListener ?? listener)(line);
            ConsoleLine += listener;
            return Math.Min(_consoleOutput.Count, Math.Max(1, maxLines));
        }
    }

    public void UnsubscribeConsoleOutput(Action<ConsoleOutputLine> listener)
    {
        lock (_consoleOutputLock) ConsoleLine -= listener;
    }

    private void PublishConsoleLine(ConsoleOutputLine line)
    {
        lock (_consoleOutputLock)
        {
            if (_consoleOutput.Count >= _consoleHistoryCapacity) _consoleOutput.Dequeue();
            _consoleOutput.Enqueue(line);
            ConsoleLine?.Invoke(line);
        }
    }

    public Guid InstanceId { get; }
    public ServerState State { get; private set; } = ServerState.Stopped;
    internal void SetStateForTest(ServerState state) => State = state;
    public string WorkingDirectory { get; private set; } = string.Empty;
    private readonly ConcurrentQueue<string> _outputBuffer = new();
    public IEnumerable<string> OutputBuffer => _outputBuffer;
    public int PlayerCount { get; private set; }
    public DateTime? LastPlayerListUpdatedUtc { get; private set; }
    public string? CrashContext { get; private set; }
    public CrashAnalysisResult? LastCrashAnalysis { get; private set; }
    internal CrashAnalysisResult? PreviousCrashAnalysis { get; set; }
    internal bool PaperclipRepairAttempted { get; set; }
    public DateTime? StartTime { get; private set; }
    private readonly ConcurrentDictionary<string, string> _playerGamemodes = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> PlayerGamemodes => _playerGamemodes;
    public IReadOnlyList<string> OnlinePlayerNames
    {
        get
        {
            lock (_playerListLock)
            {
                return _onlinePlayerNames.ToArray();
            }
        }
    }

    public event Action<string>? OnOutputLine;
    public event Action<string>? OnErrorLine;
    public event Action<string, string>? OnPlayerGamemodeChanged;
    public event Action<int>? OnExited;
    public event Action<ServerState>? OnStateChanged;
    public event Action<string>? OnServerCrashed;
    public event Action<CrashAnalysisResult>? OnCrashAnalyzed;
    public event Action<IReadOnlyList<string>, DateTime>? OnOnlinePlayersUpdated;

    public ServerProcess(
        Guid instanceId,
        JobObject jobObject,
        ServerLaunchConfigurator launchConfigurator,
        PlayerListParser playerListParser,
        ILogger<ServerProcess> logger,
        int consoleBufferSize = MAX_BUFFER_LINES)
    {
        InstanceId = instanceId;
        _jobObject = jobObject;
        _launchConfigurator = launchConfigurator;
        _playerListParser = playerListParser;
        _consolePollClassifier = new ConsolePollClassifier(playerListParser);
        _logger = logger;
        _consoleHistoryCapacity = NormalizeConsoleHistoryCapacity(consoleBufferSize);
    }

    public async Task StartAsync(InstanceMetadata meta, string workingDir, string appRootPath)
    {
        using var operation = await _operations.AcquireAsync(workingDir, requiresStopped: true);
        if (InstanceFileTransaction.Recover(workingDir))
            throw new InvalidOperationException("Interrupted file changes were recovered. Reload the instance before starting.");
        if (State != ServerState.Stopped && State != ServerState.Crashed)
            throw new InvalidOperationException($"Cannot start server — current state is {State}.");

        _serverType = meta.ServerType;
        _consolePollClassifier.Reset();
        lock (_consoleOutputLock) _consoleOutput.Clear();
        WorkingDirectory = workingDir;
        CloseSessionLog();
        InitializeSessionLog(workingDir);
        InspectSessionLock(workingDir);

        try
        {
            SetState(ServerState.SettingUp);
            _intentionalStop = false;
            _startupCts = new CancellationTokenSource();

            var psi = await _launchConfigurator.ConfigureAsync(
                meta, workingDir, appRootPath,
                l => AppendOutput(l),
                onStateChange: s => SetState(s),
                cancellationToken: _startupCts.Token);

            if (PaperclipCacheRecovery.ShouldAttempt(PreviousCrashAnalysis, PaperclipRepairAttempted))
            {
                PaperclipRepairAttempted = true;
                int jarIndex = psi.ArgumentList.IndexOf("-jar");
                if (jarIndex >= 0 && jarIndex + 1 < psi.ArgumentList.Count &&
                    !psi.ArgumentList.Any(arg => arg.StartsWith("-DbundlerRepoDir", StringComparison.Ordinal)))
                {
                    string recovery = await Task.Run(() => PaperclipCacheRecovery.RepairWhileStopped(
                        workingDir, psi.ArgumentList[jarIndex + 1], PreviousCrashAnalysis!.PaperclipCacheFile!,
                        () => !_intentionalStop && (_process == null || _process.HasExited)));
                    AppendOutput(recovery);
                }
            }
            Process launchedProcess;
            StreamReader stdout;
            StreamReader stderr;
            TaskCompletionSource<Task> readersReady;
            lock (_launchLock)
            {
                _startupCts.Token.ThrowIfCancellationRequested();
                if (_intentionalStop) throw new OperationCanceledException(_startupCts.Token);
                SetState(ServerState.Starting);
                readersReady = _streamReadersReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                launchedProcess = _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
                launchedProcess.Exited += OnProcessExited;
                _operations.SetRunning(WorkingDirectory, true);
                launchedProcess.Start();
                StartTime = DateTime.UtcNow;
                // Capture the streams before queueing readers: a later process may
                // replace this object, or disposal may close its streams.
                stdout = launchedProcess.StandardOutput;
                stderr = launchedProcess.StandardError;
            }

            try { _jobObject.AddProcess(launchedProcess.Handle); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to assign process to job object."); }

            readersReady.TrySetResult(Task.WhenAll(
                Task.Run(() => ReadStreamAsync(stdout, false)),
                Task.Run(() => ReadStreamAsync(stderr, true))));
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Server startup was cancelled.");
            SetState(ServerState.Stopped);
            CloseSessionLog();
            throw;
        }
        catch
        {
            _operations.SetRunning(WorkingDirectory, false);
            SetState(ServerState.Stopped);
            CloseSessionLog();
            throw;
        }
    }

    private void InitializeSessionLog(string workingDir)
    {
        try
        {
            string logsDir = Path.Combine(workingDir, "logs");
            Directory.CreateDirectory(logsDir);
            string currentPath = Path.Combine(logsDir, LogConstants.CurrentSessionLogName);
            var stream = new FileStream(currentPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            _sessionLogWriter = new StreamWriter(stream, Encoding.UTF8) { AutoFlush = true };
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Failed to initialize session log."); }
    }

    private void InspectSessionLock(string workingDir)
    {
        try
        {
            string lockPath = Path.Combine(workingDir, "world", "session.lock");
            if (!File.Exists(lockPath))
            {
                return;
            }

            string warning = "[PocketMC] Warning: world/session.lock already exists. PocketMC will not delete it automatically because that can hide an active world lock and risk corruption. If startup fails, stop any other server using this world or remove the stale lock manually only after verifying the world is not in use.";
            _logger.LogWarning("Detected existing Minecraft session.lock for instance {InstanceId} at {LockPath}. PocketMC will not delete it automatically.", InstanceId, lockPath);
            AppendOutput(warning);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to inspect session.lock for instance {InstanceId}. Launch will continue without deleting lock files.", InstanceId);
        }
    }

    public Task WriteInputAsync(string command) => WriteInputAsync(command, false);

    private async Task WriteInputAsync(string command, bool periodicPoll)
    {
        if (_process == null || _process.HasExited)
        {
            return;
        }

        try
        {
            await _stdinLock.WaitAsync();
            try
            {
                if (_process != null && !_process.HasExited)
                {
                    _consolePollClassifier.RecordCommand(command, periodicPoll);
                    if (periodicPoll) PublishConsoleLine(new ConsoleOutputLine("> list", false, true));
                    try
                    {
                        await _process.StandardInput.WriteLineAsync(command);
                        await _process.StandardInput.FlushAsync();
                    }
                    catch
                    {
                        // A partial write may already have reached the server. Never guess the response origin.
                        if (periodicPoll || ConsolePollClassifier.IsListCommand(command))
                            _consolePollClassifier.MarkUncertain();
                        throw;
                    }
                }
            }
            finally
            {
                _stdinLock.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            _logger.LogDebug("Standard input stream was disposed for instance {InstanceId}.", InstanceId);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Failed to write input to instance {InstanceId} standard input stream.", InstanceId);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Failed to write input to instance {InstanceId} due to IO exception.", InstanceId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unexpected error writing input '{Command}' to instance {InstanceId}.", command, InstanceId);
        }
    }

    public void EmitConsoleOutput(string line)
    {
        AppendOutput(line, false);
    }

    /// <summary>Periodic PocketMC player polling, distinct from user commands.</summary>
    public Task WriteListCommandAsync() => WriteInputAsync("list", true);

    public async Task StopAsync(int timeoutMs = 15000)
    {
        if (State == ServerState.Stopped || State == ServerState.Stopping) return;
        lock (_launchLock)
        {
            _intentionalStop = true;
            _startupCts?.Cancel();
            SetState(ServerState.Stopping);
        }

        using var operation = string.IsNullOrEmpty(WorkingDirectory) ? null : await _operations.AcquireAsync(WorkingDirectory);
        if (_process == null || _process.HasExited)
        {
            SetState(ServerState.Stopped);
            return;
        }

        bool rconSuccess = await TryStopViaRconAsync(WorkingDirectory);
        if (!rconSuccess)
        {
            await WriteInputAsync("stop");
        }

        using var cts = new CancellationTokenSource(timeoutMs);
        try { await _process.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { _process.Kill(entireProcessTree: true); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to force-kill after timeout."); }
        }
        SetState(ServerState.Stopped);
        CloseSessionLog();
    }

    private async Task<bool> TryStopViaRconAsync(string serverDir)
    {
        try
        {
            var propsFile = Path.Combine(serverDir, "server.properties");
            if (!File.Exists(propsFile)) return false;

            var props = ServerPropertiesParser.Read(propsFile);
            if (!props.TryGetValue("enable-rcon", out var rconEnabled) || rconEnabled != "true")
                return false;

            if (!props.TryGetValue("rcon.port", out var portStr))
                return false;

            if (!int.TryParse(portStr, out int port))
                return false;

            if (!props.TryGetValue("rcon.password", out var password) || string.IsNullOrEmpty(password))
                return false;

            using var rcon = new RconClient("127.0.0.1", port, password);
            await rcon.ConnectAsync();
            await rcon.ExecuteCommandAsync("stop");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to send stop via RCON for instance {InstanceId}.", InstanceId);
            return false;
        }
    }

    public void Kill()
    {
        if (_process != null && !_process.HasExited)
        {
            _intentionalStop = true;
            try { _process.Kill(entireProcessTree: true); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to kill process."); }
            CloseSessionLog();
            SetState(ServerState.Stopped);
        }
    }

    private async Task ReadStreamAsync(StreamReader reader, bool isError)
    {
        try
        {
            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                AppendOutput(line, isError, fromServerStream: true);
                if (!isError)
                {
                    foreach (var kvp in _outputWaiters)
                    {
                        if (kvp.Value.IsMatch(line))
                        {
                            _outputWaiters.TryRemove(kvp.Key, out _);
                            kvp.Key.TrySetResult(true);
                        }
                    }
                }
            }
        }
        catch (ObjectDisposedException)
        {
            _logger.LogDebug("Server process stream closed for instance {InstanceId}.", InstanceId);
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "Server process stream ended for instance {InstanceId}.", InstanceId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Server process stream reader failed for instance {InstanceId}. IsErrorStream={IsErrorStream}", InstanceId, isError);
        }
    }

    private void AppendOutput(string line, bool isError = false, bool fromServerStream = false)
    {
        string sanitizedLine = LogSanitizer.SanitizeConsoleLine(line);
        _outputBuffer.Enqueue(sanitizedLine);
        if (_outputBuffer.Count > MAX_BUFFER_LINES) _outputBuffer.TryDequeue(out _);

        lock (_sessionLogLock)
        {
            try { _sessionLogWriter?.WriteLine(sanitizedLine); }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to append to session log for instance {InstanceId}.", InstanceId);
            }
        }

        if (isError)
        {
            PublishConsoleLine(new ConsoleOutputLine(sanitizedLine, true, false));
            OnErrorLine?.Invoke(sanitizedLine);
        }
        else
        {
            if (PlayerGamemodeLogParser.MightContainGamemode(sanitizedLine))
            {
                PlayerGamemodeChangeEvent? gamemodeEvt = PlayerGamemodeLogParser.TryParse(sanitizedLine);
                if (gamemodeEvt != null)
                {
                    _playerGamemodes[gamemodeEvt.PlayerName] = gamemodeEvt.Gamemode;
                    OnPlayerGamemodeChanged?.Invoke(gamemodeEvt.PlayerName, gamemodeEvt.Gamemode);
                }
            }

            // Player-count processing ALWAYS runs regardless of suppression.
            if (State == ServerState.Starting)
            {
                if (sanitizedLine.Contains("Done (", StringComparison.OrdinalIgnoreCase) || sanitizedLine.Contains("Server started", StringComparison.OrdinalIgnoreCase))
                {
                    SetState(ServerState.Online);
                }
                else if ((sanitizedLine.Contains("org.spongepowered.asm.mixin.") || sanitizedLine.Contains("cpw.mods.modlauncher") || sanitizedLine.Contains("Found mod file")) && !_hasLoggedMixinWarning)
                {
                    _hasLoggedMixinWarning = true;
                    PublishConsoleLine(new ConsoleOutputLine("[PocketMC Health Check] Forge is injecting Mixins and discovering mods. This is a CPU intensive phase and may take several minutes. The server is NOT frozen.", false, false));
                    OnOutputLine?.Invoke("[PocketMC Health Check] Forge is injecting Mixins and discovering mods. This is a CPU intensive phase and may take several minutes. The server is NOT frozen.");
                }
                else if ((sanitizedLine.Contains("Forge Mod Loader") || sanitizedLine.Contains("FML")) && sanitizedLine.Contains("preinitialization") && !_hasLoggedFmlWarning)
                {
                    _hasLoggedFmlWarning = true;
                    PublishConsoleLine(new ConsoleOutputLine("[PocketMC Health Check] FML Pre-Initialization started. Mod loading can take a significant amount of time depending on the modpack size...", false, false));
                    OnOutputLine?.Invoke("[PocketMC Health Check] FML Pre-Initialization started. Mod loading can take a significant amount of time depending on the modpack size...");
                }
            }

            UpdatePlayerCount(sanitizedLine);

            bool isPoll = fromServerStream && _consolePollClassifier.Classify(sanitizedLine, _serverType);
            PublishConsoleLine(new ConsoleOutputLine(sanitizedLine, false, isPoll));
            OnOutputLine?.Invoke(sanitizedLine);
        }
    }

    private void UpdatePlayerCount(string line)
    {
        if (_pendingMultilinePlayerCount.HasValue)
        {
            if (_playerListParser.TryParseContinuationLine(line, _pendingMultilineStyle, out string playerName))
            {
                _pendingMultilinePlayerNames.Add(playerName);
                if (_pendingMultilinePlayerNames.Count >= _pendingMultilinePlayerCount.Value)
                {
                    CommitOnlinePlayers(_pendingMultilinePlayerNames);
                    _pendingMultilinePlayerCount = null;
                    _pendingMultilinePlayerNames = new List<string>();
                    _pendingMultilineStyle = PlayerListContinuationStyle.None;
                }

                return;
            }

            if (_pendingMultilineStyle == PlayerListContinuationStyle.BedrockPlainNames)
            {
                CommitOnlinePlayers(_pendingMultilinePlayerNames);
            }

            _pendingMultilinePlayerCount = null;
            _pendingMultilinePlayerNames = new List<string>();
            _pendingMultilineStyle = PlayerListContinuationStyle.None;
        }

        PlayerListParseResult? parseResult = _playerListParser.ParseLine(line, _serverType);
        if (parseResult != null)
        {
            PlayerCount = parseResult.OnlinePlayerCount;
            if (parseResult.IsComplete)
            {
                CommitOnlinePlayers(parseResult.OnlinePlayerNames);
            }
            else
            {
                _pendingMultilinePlayerCount = parseResult.OnlinePlayerCount;
                _pendingMultilinePlayerNames = new List<string>();
                _pendingMultilineStyle = parseResult.ContinuationStyle;
            }

            return;
        }

        if (line.Contains(" joined the game") || line.Contains("Player connected:")) PlayerCount++;
        else if (line.Contains(" left the game") || line.Contains("Player disconnected:")) { PlayerCount = Math.Max(0, PlayerCount - 1); }
        else if (line.Contains("players online:"))
        {
            var match = PlayerCountRegex.Match(line);
            if (match.Success && int.TryParse(match.Groups[1].Value, out int count)) PlayerCount = count;
        }
    }

    private void CommitOnlinePlayers(IReadOnlyList<string> playerNames)
    {
        List<string> snapshot = playerNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(PlayerListParser.NormalizePlayerName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        DateTime updatedAt = DateTime.UtcNow;
        lock (_playerListLock)
        {
            _onlinePlayerNames = snapshot;
            LastPlayerListUpdatedUtc = updatedAt;
        }

        OnOnlinePlayersUpdated?.Invoke(snapshot, updatedAt);
    }

    private async void OnProcessExited(object? sender, EventArgs e)
    {
        int exitCode = -1;
        try { exitCode = (sender as Process)?.ExitCode ?? -1; }
        catch (InvalidOperationException ex)
        { _logger.LogDebug(ex, "Exit code unavailable for instance {InstanceId}.", InstanceId); }
        // Fast failures can exit before the stderr reader sees the exception.
        // Bound the drain in case an inherited stream handle remains open.
        if (State == ServerState.Starting && !_intentionalStop && _streamReadersReady != null)
        {
            await DrainStartupOutputAsync(_streamReadersReady.Task, TimeSpan.FromSeconds(2), _logger).ConfigureAwait(false);
        }
        _operations.SetRunning(WorkingDirectory, false);
        var snapshotLines = _outputBuffer.ToArray();

        var crashContext = new ServerCrashContext(
            WorkingDirectory,
            _serverType,
            State,
            _intentionalStop,
            exitCode,
            StartTime,
            snapshotLines);

        var analysis = ServerCrashDetector.Analyze(crashContext);
        if (analysis.Category == CrashCategory.PaperclipCacheIntegrity && PaperclipRepairAttempted)
            analysis.Summary = "The verified Paperclip download failed again. Automatic recovery is paused. Check network stability, disk space, and Mojang download access before starting manually; never use an unverified replacement.";
        LastCrashAnalysis = analysis;

        if (analysis.IsCrash)
        {
            CrashContext = string.IsNullOrWhiteSpace(analysis.FullLogContext)
                ? $"--- CRASH DETECTED ({analysis.Title}) ---\n{analysis.Summary}"
                : $"--- CRASH DETECTED ({analysis.Title}) ---\n{analysis.Summary}\n\n{analysis.FullLogContext}";

            SetState(ServerState.Crashed);
            OnCrashAnalyzed?.Invoke(analysis);
            OnServerCrashed?.Invoke(CrashContext);
        }
        else
        {
            SetState(ServerState.Stopped);
        }

        CloseSessionLog();
        OnExited?.Invoke(exitCode);
    }

    internal static async Task DrainStartupOutputAsync(Task<Task> readersReady, TimeSpan timeout, ILogger logger)
    {
        try
        {
            await readersReady.Unwrap().WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            logger.LogDebug(ex, "Timed out draining startup output; continuing crash analysis with captured logs.");
        }
        catch (Exception ex)
        {
            // A reader can fail or be cancelled during shutdown. Never let a
            // fault in the drain escape an async process-exit event handler.
            logger.LogWarning(ex, "Failed draining startup output; continuing crash analysis with captured logs.");
        }
    }

    private void CloseSessionLog()
    {
        lock (_sessionLogLock)
        {
            try { _sessionLogWriter?.Dispose(); }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to close session log for instance {InstanceId}.", InstanceId);
            }
            finally { _sessionLogWriter = null; }
        }
    }

    private void SetState(ServerState newState)
    {
        if (State != newState)
        {
            State = newState;
            OnStateChanged?.Invoke(newState);
        }
    }

    public Process? GetInternalProcess() => _process;

    public async Task<bool> WaitForConsoleOutputAsync(Regex regex, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _outputWaiters.TryAdd(tcs, regex);
        using var cts = new CancellationTokenSource(timeout);
        cts.Token.Register(() => { _outputWaiters.TryRemove(tcs, out _); tcs.TrySetResult(false); });
        return await tcs.Task;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            CloseSessionLog();
            Kill();
            _process?.Dispose();
            _stdinLock.Dispose();
        }
    }
}

