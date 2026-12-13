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

        /// <summary>Maximum size of the on-disk agent log; older content is truncated on start.</summary>
        internal const long MaxAgentLogBytes = 2L * 1024 * 1024;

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

        public void Start(string executablePath, string logFilePath, params string[] arguments)
        {
            if (IsRunning) return;

            // Ensure log directory exists
            string? logDir = Path.GetDirectoryName(logFilePath);
            if (!string.IsNullOrEmpty(logDir))
                Directory.CreateDirectory(logDir);

            // Keep the on-disk agent log bounded: an agent that runs for days would otherwise
            // grow playit-agent.log without limit.
            RotateAgentLogIfLarge(logFilePath);

            _logWriter?.Dispose();
            _logWriter = new StreamWriter(logFilePath, append: true, encoding: Encoding.UTF8) { AutoFlush = true };

            var psi = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            // ArgumentList (not a pre-quoted Arguments string) so paths with spaces or
            // non-ASCII characters are passed through as intact argv entries.
            foreach (string argument in arguments)
            {
                psi.ArgumentList.Add(argument);
            }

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

        /// <summary>
        /// Truncates the on-disk agent log to the most recent content when it grows beyond
        /// <see cref="MaxAgentLogBytes"/>, so an agent that runs for days cannot grow
        /// playit-agent.log without bound. Best-effort: a locked/unreadable log is left
        /// untouched rather than blocking agent startup.
        /// </summary>
        internal static void RotateAgentLogIfLarge(string logPath)
        {
            try
            {
                if (!File.Exists(logPath))
                {
                    return;
                }

                var info = new FileInfo(logPath);
                if (info.Length <= MaxAgentLogBytes)
                {
                    return;
                }

                // Keep the newest lines (enough to stay under the cap) and rewrite the file.
                IReadOnlyList<string> recent = PocketMC.Domain.Storage.LogTailReader.ReadTailLines(logPath, 2000);
                string rejoined = string.Join(Environment.NewLine, recent);
                PocketMC.Domain.Storage.FileUtils.AtomicWriteAllText(logPath, rejoined + Environment.NewLine);
            }
            catch (Exception ex)
            {
                // Rotation is best-effort; never block agent startup on a log-rotation failure.
                Debug.WriteLine($"PocketMC Playit agent log rotation failed for {logPath}: {ex.Message}");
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

