using PocketMC.Infrastructure.Configuration;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using PocketMC.Infrastructure.Instances;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Shell;

using PocketMC.Application.Interfaces;
using PocketMC.Infrastructure.OS;

namespace PocketMC.Infrastructure.Telemetry;

public sealed class TelemetryService : ITelemetryService, IDisposable
{
    private readonly SettingsManager _settingsManager;
    private readonly ServerProcessManager _processManager;
    private readonly InstanceRegistry _instanceRegistry;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TelemetryService> _logger;

    private readonly CancellationTokenSource _cts = new();
    private Task? _backgroundTask;
    private bool _disposed;
    private string _cachedCountry = "Unknown";
    private bool _hasFetchedCountry = false;

    public TelemetryService(
        SettingsManager settingsManager,
        ServerProcessManager processManager,
        InstanceRegistry instanceRegistry,
        IHttpClientFactory httpClientFactory,
        ILogger<TelemetryService> logger)
    {
        _settingsManager = settingsManager;
        _processManager = processManager;
        _instanceRegistry = instanceRegistry;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public void Initialize()
    {
        _logger.LogInformation("Initializing TelemetryService...");
        var settings = _settingsManager.Load();

        // Ensure Client ID exists. Use the atomic Update primitive so the mutation is parsed and
        // persisted against the current on-disk file, never a stale in-memory snapshot.
        if (settings.TelemetryClientId == null || settings.TelemetryClientId == Guid.Empty)
        {
            AppSettings withClientId = _settingsManager.Update(s =>
            {
                s.TelemetryClientId = Guid.NewGuid();
                return s;
            });
            settings = _settingsManager.Load();
            _logger.LogInformation("Generated new Telemetry ClientId: {ClientId}", settings.TelemetryClientId);
        }

        // Hook into process state changes to send real-time updates
        _processManager.OnInstanceStateChanged += OnInstanceStateChanged;

        // Start background reporting loop
        _backgroundTask = Task.Run(ReportingLoopAsync);
    }

    public void Shutdown()
    {
        _logger.LogInformation("Shutting down TelemetryService...");
        _processManager.OnInstanceStateChanged -= OnInstanceStateChanged;

        // Send a final heartbeat to tell the backend the app is closed
        try
        {
            var settings = _settingsManager.Load();
            if (settings.EnableTelemetry)
            {
                Task.Run(() => SendHeartbeatAsync(settings, isAppClosed: true)).Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to send final telemetry heartbeat: {ex}");
        }

        try
        {
            _cts.Cancel();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to cancel telemetry background task: {ex}");
        }

        WaitForBackgroundTaskToStop();
    }

    private void OnInstanceStateChanged(Guid instanceId, ServerState state)
    {
        var settings = _settingsManager.Load();
        if (settings.EnableTelemetry)
        {
            // Fire-and-forget sending the updated heartbeat
            _ = Task.Run(() => SendHeartbeatAsync(settings));
        }
    }

    private async Task EnsureCountryFetchedAsync()
    {
        if (_hasFetchedCountry && _cachedCountry != "Unknown")
        {
            return;
        }

        // Required for the one-time installation report; also reused by optional heartbeats.
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(5);
            var res = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("https://ipapi.co/json/", _cts.Token);
            if (res.TryGetProperty("country_name", out var cc) && cc.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var country = cc.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(country) && !country.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedCountry = country;
                    _hasFetchedCountry = true;
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to fetch country from ipapi.co.");
        }

        // Attempt 2: HTTPS fallback via ipapi.co
        try
        {
            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(5);
            var country = await client.GetStringAsync("https://ipapi.co/country_name/", _cts.Token);
            if (!string.IsNullOrWhiteSpace(country) && !country.Contains("error", StringComparison.OrdinalIgnoreCase))
            {
                _cachedCountry = country.Trim();
                _hasFetchedCountry = true;
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to fetch country from ipapi.co fallback.");
        }
    }

    private async Task ReportingLoopAsync()
    {
        // Attempt the required installation report immediately, retrying failures on later passes.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        while (!_cts.Token.IsCancellationRequested)
        {
            try
            {
                await ReportOnceAsync();
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to run periodic telemetry heartbeat.");
            }

            try
            {
                await timer.WaitForNextTickAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    internal async Task ReportOnceAsync()
    {
        _cts.Token.ThrowIfCancellationRequested();
        await EnsureInstallReportedAsync();

        // The usage setting controls ongoing reports, independently of the installation report.
        var settings = _settingsManager.Load();
        if (settings.EnableTelemetry)
        {
            await EnsureCountryFetchedAsync();
            await SendHeartbeatAsync(settings);
        }
    }

    private async Task EnsureInstallReportedAsync()
    {
        var settings = _settingsManager.Load();
        if (settings.HasReportedInstall)
        {
            return;
        }

        try
        {
            _logger.LogInformation("Reporting installation/upgrade to telemetry backend...");

            if (_cachedCountry == "Unknown")
            {
                await EnsureCountryFetchedAsync();
            }

            // Check if there are pre-existing configurations or servers in the app root to detect upgrade
            bool isUpgrade = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(settings.AppRootPath) && Directory.Exists(settings.AppRootPath))
                {
                    var files = Directory.GetFileSystemEntries(settings.AppRootPath);
                    isUpgrade = files.Length > 0;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to inspect app root for upgrades; defaulting isUpgrade to false.");
            }

            var payload = new
            {
                clientId = settings.TelemetryClientId.ToString(),
                machineId = DeviceIdentifier.GetMachineId(),
                appVersion = AppConfig.AppVersion,
                isUpgrade = isUpgrade,
                country = _cachedCountry
            };

            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            using var response = await PostTelemetryAsJsonAsync(client, "/api/telemetry/install", payload, _cts.Token);
            if (response.IsSuccessStatusCode)
            {
                // Mark the install as reported against the current on-disk file so preferences
                // changed while the network request was in flight are never clobbered.
                _settingsManager.Update(s =>
                {
                    s.HasReportedInstall = true;
                    return s;
                });
                _logger.LogInformation("Installation/upgrade reported successfully.");
            }
            else
            {
                _logger.LogWarning("Failed to report install to telemetry server. Status code: {StatusCode}", response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error reporting installation/upgrade.");
        }
    }

    private async Task SendHeartbeatAsync(AppSettings settings, bool isAppClosed = false)
    {
        if (!_settingsManager.Load().EnableTelemetry) return;
        try
        {
            var activeProcesses = isAppClosed ? new System.Collections.Generic.List<ServerProcess>() : _processManager.ActiveProcesses.Values
                .Where(p => p.State == ServerState.Online ||
                            p.State == ServerState.Starting ||
                            p.State == ServerState.Stopping)
                .ToList();

            var activeServerTypes = activeProcesses
                .Select(p => _instanceRegistry.GetById(p.InstanceId)?.ServerType)
                .Where(type => !string.IsNullOrEmpty(type))
                .Cast<string>()
                .Distinct()
                .ToList();

            var version = AppConfig.AppVersion;

            var payload = new
            {
                clientId = settings.TelemetryClientId.ToString(),
                machineId = DeviceIdentifier.GetMachineId(),
                isAppOpen = !isAppClosed,
                isServerRunning = activeProcesses.Count > 0,
                activeServerCount = activeProcesses.Count,
                activeServerTypes = activeServerTypes,
                appVersion = version,
                country = _cachedCountry
            };

            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            var response = await PostTelemetryAsJsonAsync(client, "/api/telemetry/report", payload, _cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Failed to post telemetry heartbeat. Status code: {StatusCode}", response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error posting telemetry heartbeat.");
        }
    }

    public async Task ReportServerActionAsync(string action)
    {
        try
        {
            var settings = _settingsManager.Load();
            if (!settings.EnableTelemetry) return;

            var payload = new
            {
                clientId = settings.TelemetryClientId.ToString(),
                machineId = DeviceIdentifier.GetMachineId(),
                action = action
            };

            using var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(15);

            var response = await PostTelemetryAsJsonAsync(client, "/api/telemetry/server-action", payload, _cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Failed to post telemetry server action. Status code: {StatusCode}", response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error posting telemetry server action.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Shutdown();
        _cts.Dispose();
    }

    private void WaitForBackgroundTaskToStop()
    {
        var task = _backgroundTask;
        if (task == null || task.IsCompleted)
        {
            return;
        }

        try
        {
            task.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex) when (ex.InnerExceptions.All(inner => inner is OperationCanceledException))
        {
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Telemetry background task did not stop cleanly during shutdown.");
        }
    }

    private async Task<HttpResponseMessage> PostTelemetryAsJsonAsync<TValue>(HttpClient client, string path, TValue payload, CancellationToken ct = default)
    {
        var proxies = AppConfig.TelemetryProxies;
        Exception? lastException = null;

        foreach (var proxy in proxies)
        {
            if (string.IsNullOrWhiteSpace(proxy)) continue;

            try
            {
                var response = await client.PostAsJsonAsync($"{proxy.TrimEnd('/')}{path}", payload, ct);
                if (response.IsSuccessStatusCode)
                    return response;

                if (proxy == proxies[proxies.Count - 1]) return response;
                response.Dispose();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                _logger.LogDebug(ex, "Proxy {Proxy} request failed, trying next...", proxy);
                lastException = ex;
            }
        }

        if (lastException != null) throw lastException;
        throw new HttpRequestException("All telemetry proxies failed.");
    }
}

