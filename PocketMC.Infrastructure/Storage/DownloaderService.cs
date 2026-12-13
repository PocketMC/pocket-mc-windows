using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using PocketMC.Domain.Models;
using PocketMC.Domain.Storage;
using PocketMC.Infrastructure.Tunnel;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Buffers;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;
using Microsoft.Extensions.Logging;
using PocketMC.Infrastructure.Storage;


namespace PocketMC.Infrastructure.Instances;

public class DownloaderService
{
    private const string DownloadClientName = "PocketMC.Downloads";
    public const string CloudflaredVersion = "2026.8.1";

    private static string PlayitDownloadUrl => PlayitRuntimeManifest.DownloadUrl;
    private static string? PlayitExpectedSha256 => PlayitRuntimeManifest.ExpectedSha256;
    private static string CloudflaredDownloadUrl => PocketMC.Infrastructure.Configuration.AppConfig.BinaryCloudflaredDownloadUrl;
    private static bool _cloudflaredExpectedSha256IsOverridden;
    private static string? _cloudflaredExpectedSha256Override;
    public static string? CloudflaredExpectedSha256
    {
        get => _cloudflaredExpectedSha256IsOverridden
            ? _cloudflaredExpectedSha256Override
            : PocketMC.Infrastructure.Configuration.AppConfig.BinaryCloudflaredSha256;
        set
        {
            _cloudflaredExpectedSha256IsOverridden = true;
            _cloudflaredExpectedSha256Override = value;
        }
    }

    // Keeps concurrent file downloads within the user-configured budget.
    private static readonly DownloadConcurrencyLimiter ConcurrencyLimiter = new();

    private sealed class LockEntry
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public int Users;
    }

    // Serialises writers per destination so overlapping requests cannot share ".partial" files.
    // Idle entries are dropped so the table stays bounded no matter how many files are downloaded.
    private static readonly Dictionary<string, LockEntry> DestinationLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object DestinationLocksGate = new();

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DownloaderService> _logger;

    public DownloaderService(IHttpClientFactory httpClientFactory, ILogger<DownloaderService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public Task DownloadFileAsync(
        string url,
        string destinationPath,
        string? expectedHash = null,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return DownloadFileAsync(url, destinationPath, expectedHash, null, progress, cancellationToken);
    }

    public async Task DownloadFileAsync(
        string url,
        string destinationPath,
        string? expectedHash,
        string? expectedHashType,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool bypassMirrors = false)
    {
        string destinationKey = Path.GetFullPath(destinationPath);
        LockEntry destinationEntry = RentDestinationLock(destinationKey);
        bool gateTaken = false;
        try
        {
            await destinationEntry.Gate.WaitAsync(cancellationToken);
            gateTaken = true;
            using IDisposable slot = await ConcurrencyLimiter.AcquireAsync(cancellationToken);
            await DownloadFileCoreAsync(url, destinationPath, expectedHash, expectedHashType, progress, cancellationToken, bypassMirrors);
        }
        finally
        {
            // A cancellation while queued must still return the gate and drop the entry.
            if (gateTaken)
            {
                destinationEntry.Gate.Release();
            }

            ReturnDestinationLock(destinationKey, destinationEntry);
        }
    }

    internal static int DestinationLockCount
    {
        get
        {
            lock (DestinationLocksGate)
            {
                return DestinationLocks.Count;
            }
        }
    }

    private static LockEntry RentDestinationLock(string key)
    {
        lock (DestinationLocksGate)
        {
            if (!DestinationLocks.TryGetValue(key, out LockEntry? entry))
            {
                entry = new LockEntry();
                DestinationLocks[key] = entry;
            }

            entry.Users++;
            return entry;
        }
    }

    private static void ReturnDestinationLock(string key, LockEntry entry)
    {
        lock (DestinationLocksGate)
        {
            if (--entry.Users > 0)
            {
                return;
            }

            DestinationLocks.Remove(key);
            entry.Gate.Dispose();
        }
    }

    private async Task DownloadFileCoreAsync(
        string url,
        string destinationPath,
        string? expectedHash,
        string? expectedHashType,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        bool bypassMirrors)
    {
        string partialPath = destinationPath + ".partial";
        string identityPath = partialPath + ".identity";
        ResumeIdentity identity = ReadIdentity(identityPath);
        if (!string.Equals(identity.Url, url, StringComparison.Ordinal))
        {
            TryDeleteFile(partialPath);
            identity = new ResumeIdentity(url, null, null, null);
            WriteIdentity(identityPath, identity);
        }
        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Validate the digest spec up front so an unsupported type fails fast instead of after a full download.
        string? hashType = string.IsNullOrEmpty(expectedHash) ? null : NormalizeHashType(expectedHash, expectedHashType);

        const int maxAttempts = 4;
        Exception? lastException = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using HttpClient client = _httpClientFactory.CreateClient(DownloadClientName);
                long existingBytes = GetExistingPartialLength(partialPath);

                // Segmented transfer is only safe from byte zero; resumes stay on the single-stream path.
                if (existingBytes == 0 && DownloadTuning.Threads > 1 &&
                    await TrySegmentedDownloadAsync(client, url, partialPath, progress, cancellationToken, bypassMirrors))
                {
                    existingBytes = 0;
                }
                else
                {
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                ApplyMirrorBypass(request, bypassMirrors);
                // A digest binds resumed bytes to the requested object. Without one, restart.
                if (existingBytes > 0 && string.IsNullOrEmpty(expectedHash)) { TryDeleteFile(partialPath); existingBytes = 0; }
                if (existingBytes > 0)
                {
                    request.Headers.Range = new RangeHeaderValue(existingBytes, null);
                    // If the object changed since the partial was written, the server sends a full 200 instead of a 206.
                    if (identity.ETag is string etag && EntityTagHeaderValue.TryParse(etag, out EntityTagHeaderValue? parsedTag))
                    {
                        request.Headers.IfRange = new RangeConditionHeaderValue(parsedTag);
                    }
                    else if (identity.LastModified is string lastModified &&
                             DateTimeOffset.TryParse(lastModified, CultureInfo.InvariantCulture,
                                 DateTimeStyles.AssumeUniversal, out DateTimeOffset modifiedAt))
                    {
                        request.Headers.IfRange = new RangeConditionHeaderValue(modifiedAt);
                    }
                }

                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (existingBytes > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    _logger.LogInformation("Server rejected resume for {Url}; restarting download from scratch.", url);
                    TryDeleteFile(partialPath);
                    existingBytes = 0;
                    using HttpRequestMessage restartRequest = new(HttpMethod.Get, url);
                    ApplyMirrorBypass(restartRequest, bypassMirrors);
                    using HttpResponseMessage restartResponse = await client.SendAsync(restartRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    restartResponse.EnsureSuccessStatusCode();
                    // The restart fetches the whole object, so its validators replace the stale ones.
                    identity = CreateIdentity(url, restartResponse);
                    WriteIdentity(identityPath, identity);
                    await DownloadToPartialAsync(restartResponse, partialPath, existingBytes, progress, cancellationToken);
                }
                else
                {
                    response.EnsureSuccessStatusCode();

                    bool isResuming = existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                    bool rangeIsUsable = response.StatusCode != HttpStatusCode.PartialContent ||
                        (response.Content.Headers.ContentRange?.From == existingBytes &&
                         response.Content.Headers.ContentRange?.To is long lastByte &&
                         response.Content.Headers.ContentRange?.Length is long objectLength &&
                         lastByte == objectLength - 1 &&
                         (identity.Length is not long knownLength || objectLength == knownLength));

                    if (rangeIsUsable)
                    {
                        identity = MergeIdentity(identity, response);
                        WriteIdentity(identityPath, identity);
                    }

                    if (!rangeIsUsable)
                    {
                        // Some CDNs clamp or rewrite ranges; one bad 206 should not kill the download.
                        _logger.LogWarning("Server returned an unexpected range for {Url}; restarting from scratch.", url);
                        TryDeleteFile(partialPath);
                        existingBytes = 0;
                        using HttpRequestMessage restartRequest = new(HttpMethod.Get, url);
                        ApplyMirrorBypass(restartRequest, bypassMirrors);
                        using HttpResponseMessage restartResponse = await client.SendAsync(
                            restartRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                        restartResponse.EnsureSuccessStatusCode();
                        identity = CreateIdentity(url, restartResponse);
                        WriteIdentity(identityPath, identity);
                        await DownloadToPartialAsync(restartResponse, partialPath, existingBytes, progress, cancellationToken);
                    }
                    else
                    {
                        if (existingBytes > 0 && !isResuming)
                        {
                            _logger.LogInformation("Resume is not supported for {Url}; restarting download from scratch.", url);
                            TryDeleteFile(partialPath);
                            existingBytes = 0;
                        }

                        await DownloadToPartialAsync(response, partialPath, existingBytes, progress, cancellationToken);
                    }
                }
                }

                if (new FileInfo(partialPath).Length == 0) throw new InvalidDataException("Downloaded artifact is empty.");
                if (hashType is not null)
                {
                    _logger.LogInformation("Verifying {HashType} hash for {DestinationPath}...", hashType, destinationPath);
                    bool isValid = await VerifyHashAsync(partialPath, expectedHash!, hashType, cancellationToken);
                    if (!isValid)
                    {
                        // A mirror may serve a truncated or stale copy: drop both files so the retry starts clean.
                        TryDeleteFile(partialPath);
                        TryDeleteFile(identityPath);
                        throw new CryptographicException($"{hashType} verification failed for {url}. Expected {expectedHash}, but file content mismatched.");
                    }
                    _logger.LogInformation("{HashType} verification passed for {DestinationPath}.", hashType, destinationPath);
                }

                await PromoteCompletedDownloadAsync(partialPath, destinationPath, cancellationToken);
                TryDeleteFile(identityPath);
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (IsRetryable(ex) && attempt < maxAttempts)
            {
                lastException = ex;
                _logger.LogWarning(ex, "Download attempt {Attempt}/{MaxAttempts} failed for {Url}. Retrying...", attempt, maxAttempts, url);
                await Task.Delay(GetRetryDelay(attempt), cancellationToken);
            }
            catch (Exception ex)
            {
                lastException = ex;
                break;
            }
        }

        throw new InvalidOperationException($"Failed to download '{url}'. The download was aborted.", lastException);
    }

    /// <summary>
    /// Downloads the artifact as parallel HTTP range segments. Returns false when the server
    /// does not honour ranges or the artifact is too small, letting the caller fall back.
    /// </summary>
    private async Task<bool> TrySegmentedDownloadAsync(
        HttpClient client,
        string url,
        string partialPath,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        bool bypassMirrors)
    {
        const long minSegmentBytes = 512 * 1024;
        int requestedThreads = DownloadTuning.Threads;
        if (requestedThreads <= 1)
        {
            return false;
        }

        long totalBytes;
        EntityTagHeaderValue? probeTag;
        DateTimeOffset? probeModified;
        using (HttpRequestMessage probe = new(HttpMethod.Get, url))
        using (HttpResponseMessage probeResponse = await client.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
        {
            ApplyMirrorBypass(probe, bypassMirrors);
            if (probeResponse.StatusCode != HttpStatusCode.OK ||
                probeResponse.Content.Headers.ContentLength is not long length ||
                length < minSegmentBytes * 2)
            {
                return false;
            }

            totalBytes = length;
            probeTag = probeResponse.Headers.ETag;
            probeModified = probeResponse.Content.Headers.LastModified;
        }

        // Without a validator a mirror could swap the object mid-transfer and no segment would notice.
        if (probeTag == null && probeModified == null)
        {
            _logger.LogDebug("Segmented download skipped for {Url}: the server exposes no validator.", url);
            return false;
        }

        // Every segment is pinned to the probe's validator so a replaced object aborts the transfer
        // instead of stitching bytes from two different builds into one file.
        RangeConditionHeaderValue? versionCondition =
            probeTag != null ? new RangeConditionHeaderValue(probeTag) :
            probeModified.HasValue ? new RangeConditionHeaderValue(probeModified.Value) : null;

        int threads = (int)Math.Clamp(Math.Min(requestedThreads, totalBytes / minSegmentBytes), 1, DownloadTuning.MaxThreads);
        if (threads <= 1)
        {
            return false;
        }

        long segmentSize = totalBytes / threads;
        long writtenBytes = 0;
        long[] lastReportTick = { 0 };
        using var segmentCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        List<Task>? segments = null;

        try
        {
            using FileStream file = new(partialPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 4096, useAsync: true);
            file.SetLength(totalBytes);
            SafeFileHandle handle = file.SafeFileHandle;

            segments = new List<Task>(threads);
            for (int index = 0; index < threads; index++)
            {
                long start = index * segmentSize;
                long end = index == threads - 1 ? totalBytes - 1 : start + segmentSize - 1;
                segments.Add(DownloadSegmentAsync(
                    client, url, handle, start, end, totalBytes, versionCondition, probeTag, probeModified, segmentCts.Token,
                    bytes => ReportThrottled(progress, Interlocked.Add(ref writtenBytes, bytes), totalBytes, lastReportTick),
                    cancellationToken,
                    bypassMirrors));
            }

            await Task.WhenAll(segments);
            await file.FlushAsync(cancellationToken);

            if (new FileInfo(partialPath).Length != totalBytes)
            {
                throw new IOException("Segmented download produced an unexpected length.");
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryDeleteFile(partialPath);
            throw;
        }
        catch (RangeNotSupportedException)
        {
            segmentCts.Cancel();
            await DrainSegmentsAsync(segments).ConfigureAwait(false);
            _logger.LogInformation("Server rejected ranged segments for {Url}; falling back to a single stream.", url);
            TryDeleteFile(partialPath);
            return false;
        }
        catch (Exception ex)
        {
            segmentCts.Cancel();
            await DrainSegmentsAsync(segments).ConfigureAwait(false);
            _logger.LogWarning(ex, "Segmented download failed for {Url}; falling back to a single stream.", url);
            TryDeleteFile(partialPath);
            return false;
        }
    }

    /// <summary>
    /// Cancelled segments keep writing to the shared handle until they observe the token, so the
    /// caller waits for them before deleting or reusing the partial file.
    /// </summary>
    private static async Task DrainSegmentsAsync(List<Task>? segments)
    {
        if (segments is null) return;
        try { await Task.WhenAll(segments).ConfigureAwait(false); }
        catch { /* one segment already failed; the rest were cancelled */ }
    }

    private async Task DownloadSegmentAsync(
        HttpClient client,
        string url,
        SafeFileHandle handle,
        long start,
        long end,
        long totalBytes,
        RangeConditionHeaderValue? versionCondition,
        EntityTagHeaderValue? probeTag,
        DateTimeOffset? probeModified,
        CancellationToken segmentToken,
        Action<long> addBytes,
        CancellationToken cancellationToken,
        bool bypassMirrors)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        ApplyMirrorBypass(request, bypassMirrors);
        request.Headers.Range = new RangeHeaderValue(start, end);
        if (versionCondition != null)
        {
            request.Headers.IfRange = versionCondition;
        }
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, segmentToken);

        if (response.StatusCode != HttpStatusCode.PartialContent ||
            response.Content.Headers.ContentRange is not { } range ||
            range.From != start ||
            range.To != end ||
            range.Length != totalBytes)
        {
            throw new RangeNotSupportedException();
        }

        // A mirror can serve a different build that still honours ranges; refuse to mix its bytes in.
        if (probeTag is not null &&
            (response.Headers.ETag is not { } segmentTag || !segmentTag.Equals(probeTag)))
        {
            throw new RangeNotSupportedException();
        }

        if (probeTag is null && probeModified is { } expectedModified &&
            (response.Content.Headers.LastModified is not { } segmentModified || segmentModified != expectedModified))
        {
            throw new RangeNotSupportedException();
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            await using Stream stream = await response.Content.ReadAsStreamAsync(segmentToken);
            long position = start;
            int read;
            while ((read = await stream.ReadAsync(buffer, segmentToken)) > 0)
            {
                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, read), position, cancellationToken);
                position += read;
                addBytes(read);
            }

            if (position != end + 1)
            {
                throw new IOException("Segmented download range ended prematurely.");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ReportThrottled(IProgress<DownloadProgress>? progress, long bytesRead, long totalBytes, long[] lastReportTick)
    {
        if (progress == null)
        {
            return;
        }

        long now = Environment.TickCount64;
        long previous = Volatile.Read(ref lastReportTick[0]);
        if (now - previous < 100 && bytesRead < totalBytes)
        {
            return;
        }

        Interlocked.Exchange(ref lastReportTick[0], now);
        progress.Report(new DownloadProgress { BytesRead = bytesRead, TotalBytes = totalBytes });
    }

    private sealed class RangeNotSupportedException : Exception { }

    private static string NormalizeHashType(string expectedHash, string? expectedHashType)
    {
        if (!string.IsNullOrWhiteSpace(expectedHashType))
        {
            string declared = expectedHashType.Replace("-", "", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
            int expectedLength = declared switch
            {
                "SHA1" => 40,
                "SHA256" => 64,
                "SHA512" => 128,
                _ => throw new NotSupportedException($"Unsupported hash type '{expectedHashType}'.")
            };

            if (expectedHash.Length != expectedLength)
            {
                throw new ArgumentException(
                    $"A {declared} digest must be {expectedLength} hex characters, but '{expectedHash.Length}' were supplied.",
                    nameof(expectedHash));
            }

            return declared;
        }

        return expectedHash.Length switch
        {
            40 => "SHA1",
            64 => "SHA256",
            128 => "SHA512",
            _ => throw new NotSupportedException($"Unsupported hash length '{expectedHash.Length}'.")
        };
    }

    private async Task<bool> VerifyHashAsync(string filePath, string expectedHash, string hashType, CancellationToken cancellationToken)
    {
        using HashAlgorithm hasher = hashType switch
        {
            "SHA1" => SHA1.Create(),
            "SHA256" => SHA256.Create(),
            "SHA512" => SHA512.Create(),
            _ => throw new NotSupportedException($"Unsupported hash type '{hashType}'.")
        };
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

        byte[] hashBytes = await hasher.ComputeHashAsync(stream, cancellationToken);
        string actualHash = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();

        return string.Equals(actualHash, expectedHash.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Downloads or repairs the Playit runtime under the configured app root.
    /// The current executable remains untouched until the staged candidate is verified.
    /// </summary>
    public async Task EnsurePlayitDownloadedAsync(
        string appRootPath,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default,
        Func<CancellationToken, Task>? beforeReplace = null)
    {
        string tunnelDir = Path.Combine(appRootPath, "tunnel");
        string playitPath = Path.Combine(tunnelDir, PlayitRuntimeManifest.ExecutableName);

        if (File.Exists(playitPath))
        {
            if (await IsPlayitExecutableCompatibleAsync(playitPath, cancellationToken))
            {
                _logger.LogInformation("Installed Playit runtime {PlayitPath} is compatible.", playitPath);
                return;
            }

            _logger.LogWarning("Installed Playit runtime at {PlayitPath} is missing, corrupt, or below the supported version.", playitPath);
        }

        Directory.CreateDirectory(tunnelDir);

        string stagedPath = Path.Combine(tunnelDir, $"playit-{PlayitRuntimeManifest.TargetVersion}-{Guid.NewGuid():N}.candidate.exe");
        string backupPath = Path.Combine(tunnelDir, $"playit-{Guid.NewGuid():N}.backup.exe");
        bool originalMovedToBackup = false;
        try
        {
            await DownloadFileAsync(
                PlayitDownloadUrl,
                stagedPath,
                PlayitExpectedSha256,
                PlayitExpectedSha256 == null ? null : "SHA256",
                progress,
                cancellationToken);

            if (!await IsPlayitExecutableCompatibleAsync(stagedPath, cancellationToken))
            {
                throw new CryptographicException("Downloaded Playit agent failed version, signature, or checksum validation.");
            }

            if (beforeReplace != null)
            {
                await beforeReplace(cancellationToken);
            }

            for (int attempt = 1; attempt <= 5; attempt++)
            {
                try
                {
                    if (File.Exists(playitPath))
                    {
                        File.SetAttributes(playitPath, FileAttributes.Normal);
                        File.Replace(stagedPath, playitPath, backupPath, ignoreMetadataErrors: true);
                        originalMovedToBackup = true;
                    }
                    else
                    {
                        File.Move(stagedPath, playitPath);
                    }
                    break;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 5)
                {
                    _logger.LogDebug(ex, "Transient lock replacing Playit runtime (attempt {Attempt}/5); retrying.", attempt);
                    await Task.Delay(150 * attempt, cancellationToken);
                }
            }

            if (!await IsPlayitExecutableCompatibleAsync(playitPath, cancellationToken))
            {
                throw new CryptographicException("Playit runtime verification failed after installation.");
            }

            if (originalMovedToBackup)
            {
                TryDeleteFile(backupPath);
                _logger.LogInformation("Replaced and independently verified Playit runtime at {PlayitPath}.", playitPath);
            }
            else
            {
                _logger.LogInformation("Installed and independently verified Playit runtime at {PlayitPath}.", playitPath);
            }
        }
        catch
        {
            if (originalMovedToBackup && File.Exists(backupPath))
            {
                try
                {
                    File.Replace(backupPath, playitPath, null, ignoreMetadataErrors: true);
                    _logger.LogWarning("Restored the previous Playit runtime after replacement verification failed.");
                }
                catch (Exception restoreException)
                {
                    _logger.LogCritical(restoreException, "Failed to restore the previous Playit runtime from {BackupPath}.", backupPath);
                }
            }

            TryDeleteFile(stagedPath);
            TryDeleteFile(stagedPath + ".partial");
            throw;
        }
    }

    public async Task<bool> IsPlayitExecutableCompatibleAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath) || new FileInfo(filePath).Length == 0)
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        // A configured pin is authoritative: never accept a binary that fails it.
        if (!string.IsNullOrWhiteSpace(PlayitExpectedSha256))
        {
            return await VerifyHashAsync(filePath, PlayitExpectedSha256, "SHA256", cancellationToken);
        }

        Version? actualVersion = PlayitRuntimeManifest.GetExecutableVersion(filePath);
        if (actualVersion == null || !PlayitRuntimeManifest.IsCompatibleVersion(actualVersion))
        {
            _logger.LogWarning("Playit executable {FilePath} has unsupported or unreadable version {Version}.", filePath, actualVersion);
            return false;
        }

        try
        {
            using X509Certificate certificate = X509Certificate.CreateFromSignedFile(filePath);
            bool signed = !string.IsNullOrWhiteSpace(certificate.Subject);
            if (!signed)
            {
                _logger.LogWarning("Compatible Playit executable {FilePath} has no signer certificate.", filePath);
            }

            return signed;
        }
        catch (Exception ex) when (ex is CryptographicException or FileNotFoundException or ArgumentException)
        {
            _logger.LogWarning(ex, "Compatible-version Playit executable failed signature inspection: {FilePath}", filePath);
            return false;
        }
    }

    /// <summary>
    /// Downloads cloudflared.exe into &lt;appRoot&gt;/tunnel/cloudflared.exe if not already present.
    /// The executable is staged before promotion so failed downloads do not replace a working binary.
    /// </summary>
    public async Task EnsureCloudflaredDownloadedAsync(string appRootPath, IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        string tunnelDir = Path.Combine(appRootPath, "tunnel");
        string cloudflaredPath = Path.Combine(tunnelDir, "cloudflared.exe");

        if (File.Exists(cloudflaredPath))
        {
            if (CloudflaredExpectedSha256 == null ||
                await VerifyHashAsync(cloudflaredPath, CloudflaredExpectedSha256, "SHA256", cancellationToken))
            {
                return;
            }

            _logger.LogWarning("Existing cloudflared binary failed the pinned digest; re-downloading it.");
            TryDeleteFile(cloudflaredPath);
        }

        Directory.CreateDirectory(tunnelDir);
        string stagedPath = Path.Combine(tunnelDir, $"cloudflared-{Guid.NewGuid():N}.exe");

        try
        {
            await DownloadFileAsync(
                CloudflaredDownloadUrl,
                stagedPath,
                CloudflaredExpectedSha256,
                CloudflaredExpectedSha256 == null ? null : "SHA256",
                progress,
                cancellationToken);

            if (!File.Exists(stagedPath) || new FileInfo(stagedPath).Length == 0)
            {
                throw new InvalidOperationException("Downloaded cloudflared executable is empty.");
            }

            await PromoteCompletedDownloadAsync(stagedPath, cloudflaredPath, cancellationToken);
        }
        catch
        {
            TryDeleteFile(stagedPath);
            TryDeleteFile(stagedPath + ".partial");
            throw;
        }
    }

    public Task ExtractZipAsync(string zipPath, string extractPath, IProgress<DownloadProgress>? progress = null)
    {
        return SafeZipExtractor.ExtractAsync(
            zipPath,
            extractPath,
            (entriesExtracted, totalEntries) =>
            {
                progress?.Report(new DownloadProgress
                {
                    BytesRead = entriesExtracted,
                    TotalBytes = totalEntries
                });
            });
    }

    private static bool IsRetryable(Exception ex)
    {
        // Corrupted payloads and empty responses are usually served by one bad mirror, so a retry can recover.
        if (ex is InvalidDataException or CryptographicException) return true;
        if (ex is HttpRequestException httpRequestException &&
            httpRequestException.StatusCode is HttpStatusCode statusCode)
        {
            int numericStatus = (int)statusCode;
            return statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
                   numericStatus >= 500;
        }

        return ex is HttpRequestException
            or IOException
            or TaskCanceledException;
    }

    private static long GetExistingPartialLength(string partialPath)
    {
        try
        {
            return File.Exists(partialPath) ? new FileInfo(partialPath).Length : 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PocketMC failed to check existing partial length for {partialPath}: {ex}");
            return 0;
        }
    }

    private static long GetTotalBytes(HttpContentHeaders headers, long existingBytes, bool isResuming)
    {
        if (isResuming && headers.ContentRange?.Length is long rangedLength && rangedLength > 0)
        {
            return rangedLength;
        }

        if (headers.ContentLength is long contentLength && contentLength > 0)
        {
            return isResuming ? existingBytes + contentLength : contentLength;
        }

        return -1;
    }

    private static async Task DownloadToPartialAsync(
        HttpResponseMessage response,
        string partialPath,
        long existingBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        bool isResuming = existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        long totalBytes = GetTotalBytes(response.Content.Headers, existingBytes, isResuming);
        FileMode fileMode = isResuming ? FileMode.Append : FileMode.Create;

        progress?.Report(new DownloadProgress
        {
            BytesRead = existingBytes,
            TotalBytes = totalBytes
        });

        await using Stream contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using FileStream fileStream = new(partialPath, fileMode, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long totalRead = existingBytes;
        int bytesRead;

        while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            totalRead += bytesRead;

            progress?.Report(new DownloadProgress
            {
                BytesRead = totalRead,
                TotalBytes = totalBytes
            });
        }

        await fileStream.FlushAsync(cancellationToken);
        if (totalBytes >= 0 && totalRead != totalBytes) throw new IOException("Downloaded artifact has an unexpected length.");
    }

    private static async Task PromoteCompletedDownloadAsync(string partialPath, string destinationPath, CancellationToken cancellationToken)
    {
        const int maxPromotionAttempts = 5;

        for (int attempt = 1; attempt <= maxPromotionAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                FileUtils.PromoteFile(partialPath, destinationPath);
                return;
            }
            catch (Exception ex) when (attempt < maxPromotionAttempts && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken);
            }
        }

        FileUtils.PromoteFile(partialPath, destinationPath);
    }

    private static TimeSpan GetRetryDelay(int attempt) => attempt switch
    {
        1 => TimeSpan.FromSeconds(2),
        2 => TimeSpan.FromSeconds(5),
        3 => TimeSpan.FromSeconds(10),
        _ => TimeSpan.FromSeconds(15)
    };

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PocketMC failed to delete file {path}: {ex}");
        }
    }

    /// <summary>Resume state kept beside the partial file so stale bytes are never appended.</summary>
    private static void ApplyMirrorBypass(HttpRequestMessage request, bool bypassMirrors)
    {
        if (bypassMirrors)
        {
            request.Options.Set(DownloadMirrorHandler.ByPassMirrorsOptionKey, true);
        }
    }

    private sealed record ResumeIdentity(string Url, string? ETag, string? LastModified, long? Length);

    private static ResumeIdentity ReadIdentity(string identityPath)
    {
        try
        {
            if (!File.Exists(identityPath))
            {
                return new ResumeIdentity(string.Empty, null, null, null);
            }

            string text = File.ReadAllText(identityPath).Trim();
            if (text.StartsWith('{'))
            {
                return JsonSerializer.Deserialize<ResumeIdentity>(text)
                    ?? new ResumeIdentity(string.Empty, null, null, null);
            }

            // Legacy identity files only stored the URL; the missing validators force a fresh download.
            return new ResumeIdentity(text, null, null, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new ResumeIdentity(string.Empty, null, null, null);
        }
    }

    private static void WriteIdentity(string identityPath, ResumeIdentity identity)
    {
        try
        {
            FileUtils.AtomicWriteAllText(identityPath, JsonSerializer.Serialize(identity));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"PocketMC failed to persist resume identity {identityPath}: {ex}");
        }
    }

    /// <summary>Captures validators from a full response, replacing anything stored for the previous object.</summary>
    private static ResumeIdentity CreateIdentity(string url, HttpResponseMessage response) => new(
        url,
        response.Headers.ETag?.ToString(),
        response.Content.Headers.LastModified?.ToString("R"),
        response.StatusCode == HttpStatusCode.PartialContent
            ? response.Content.Headers.ContentRange?.Length
            : response.Content.Headers.ContentLength);

    /// <summary>Keeps known validators when a response omits them, so a resumed download can still be validated.</summary>
    private static ResumeIdentity MergeIdentity(ResumeIdentity identity, HttpResponseMessage response) => identity with
    {
        ETag = response.Headers.ETag?.ToString() ?? identity.ETag,
        LastModified = response.Content.Headers.LastModified?.ToString("R") ?? identity.LastModified,
        Length = response.StatusCode == HttpStatusCode.PartialContent
            ? response.Content.Headers.ContentRange?.Length ?? identity.Length
            : response.Content.Headers.ContentLength ?? identity.Length
    };
}

