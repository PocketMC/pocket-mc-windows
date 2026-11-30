using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Domain.Security;



using PocketMC.Infrastructure.Networking;
using PocketMC.Infrastructure.Instances;
using PocketMC.Domain.Models;

using PocketMC.Infrastructure;

namespace PocketMC.Infrastructure.Tunnel
{
    /// <summary>
    /// Handles the low-level lifecycle of the playit.exe process,
    /// including pipe redirection and job object association.
    /// </summary>
    public sealed class PlayitAgentProcessManager : IDisposable
    {
        private readonly JobObject _jobObject;
        private readonly ILogger<PlayitAgentProcessManager> _logger;
        private Process? _process;
        private StreamWriter? _logWriter;
        private CancellationTokenSource? _readerCts;
        private bool _isDisposed;

        public event Action<string>? OnOutputLineReceived;
        public event Action<string>? OnErrorLineReceived;
        public event Action<int>? OnProcessExited;

        public PlayitAgentProcessManager(JobObject jobObject, ILogger<PlayitAgentProcessManager> logger)
        {
            _jobObject = jobObject;
            _logger = logger;
        }

        public bool IsRunning => _process != null && !_process.HasExited;
        public int? ProcessId => _process?.Id;

        public void Start(string executablePath, string logFilePath, string? arguments = null)
        {
            if (IsRunning) return;

            // Ensure log directory exists
            string? logDir = Path.GetDirectoryName(logFilePath);
            if (!string.IsNullOrEmpty(logDir))
                Directory.CreateDirectory(logDir);

            _logWriter?.Dispose();
            _logWriter = new StreamWriter(logFilePath, append: true, encoding: Encoding.UTF8) { AutoFlush = true };

            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _process.Exited += (s, e) => OnProcessExited?.Invoke(_process?.ExitCode ?? -1);

            if (!_process.Start())
            {
                throw new InvalidOperationException("Failed to start playit.exe process.");
            }

            try { _jobObject.AddProcess(_process.Handle); }
            catch (Exception ex) { _logger.LogWarning(ex, "Failed to assign playit.exe to job object."); }

            // Readers are cancellable so a silent/stuck agent cannot park fire-and-forget
            // reader threads forever; Stop/Dispose cancel them.
            _readerCts = new CancellationTokenSource();
            CancellationToken readerToken = _readerCts.Token;
            Task.Run(() => ReadStreamAsync(_process.StandardOutput, OnOutputLineReceived, readerToken));
            Task.Run(() => ReadStreamAsync(_process.StandardError, OnErrorLineReceived, readerToken));
        }

        public void Stop()
        {
            if (_process == null) return;

            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error killing playit process.");
            }
            finally
            {
                _readerCts?.Cancel();
                _process.Dispose();
                _process = null;
                _logWriter?.Dispose();
                _logWriter = null;
            }
        }

        public async Task StopAsync(CancellationToken token = default)
        {
            if (_process == null)
                return;

            // A stuck process must not hang shutdown: bound the exit-wait. If it times out,
            // the Job Object reaps the process on app close.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (token == default || !token.IsCancellationRequested)
            {
                cts.CancelAfter(TimeSpan.FromSeconds(5));
            }

            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync(cts.Token);
                }
            }
            catch (OperationCanceledException) when (cts.Token.IsCancellationRequested)
            {
                // Bounded wait expired — the job object guarantees process reaping.
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error killing playit process.");
            }
            finally
            {
                _readerCts?.Cancel();
                _process.Dispose();
                _process = null;
                _logWriter?.Dispose();
                _logWriter = null;
            }
        }

        public void Log(string message)
        {
            string timestamped = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] {message}";
            try { _logWriter?.WriteLine(timestamped); }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to write line to playit.exe agent log file.");
            }
        }

        private async Task ReadStreamAsync(StreamReader reader, Action<string>? onLine, CancellationToken cancellation)
        {
            try
            {
                string? line;
                while (!cancellation.IsCancellationRequested &&
                       (line = await reader.ReadLineAsync(cancellation)) != null)
                {
                    onLine?.Invoke(line);
                }
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or OperationCanceledException)
            {
                // Process ending or reader cancelled
                if (ex is OperationCanceledException)
                {
                    _logger.LogDebug("Playit agent log reader was cancelled.");
                }
            }
        }

        public void Dispose()
        {
            if (!_isDisposed)
            {
                Stop();
                _readerCts?.Dispose();
                _readerCts = null;
                _isDisposed = true;
            }
        }
    }
}

