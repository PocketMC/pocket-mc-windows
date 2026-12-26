using PocketMC.Infrastructure.Configuration;
using PocketMC.Application.Services.Shell;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;



namespace PocketMC.Infrastructure.Tunnel;

public sealed class PlayitPartnerAgentVersion
{
    [JsonPropertyName("versionMajor")]
    public int VersionMajor { get; set; }

    [JsonPropertyName("versionMinor")]
    public int VersionMinor { get; set; }

    [JsonPropertyName("versionPatch")]
    public int VersionPatch { get; set; }

    public override string ToString() => $"{VersionMajor}.{VersionMinor}.{VersionPatch}";
}

public sealed class PlayitPartnerCreateAgentRequest
{
    [JsonPropertyName("setupCode")]
    public string SetupCode { get; set; } = string.Empty;

    [JsonPropertyName("agentName")]
    public string AgentName { get; set; } = "PocketMC";

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "windows";

    [JsonPropertyName("agentVersion")]
    public PlayitPartnerAgentVersion AgentVersion { get; set; } = new();
}

public sealed class PlayitPartnerCreateAgentResponse
{
    [JsonPropertyName("accountId")]
    public long? AccountId { get; set; }

    [JsonPropertyName("agentId")]
    public string AgentId { get; set; } = string.Empty;

    [JsonPropertyName("agentSecretKey")]
    public string AgentSecretKey { get; set; } = string.Empty;

    [JsonPropertyName("agentOverLimit")]
    public bool AgentOverLimit { get; set; }

    [JsonPropertyName("connectedEmail")]
    public string? ConnectedEmail { get; set; }
}

public enum ProvisioningFailure
{
    None, InvalidInput, SetupCodeRejected, Configuration, RateLimited,
    Authentication, Unavailable, OutcomeUnknown, AlreadyInProgress, Cancelled
}

public sealed class PlayitPartnerCreateAgentResult
{
    public bool Success { get; set; }
    public PlayitPartnerCreateAgentResponse? Response { get; set; }
    public string? ErrorMessage { get; set; }
    public ProvisioningFailure Failure { get; set; }
    public string? CorrelationId { get; set; }

    public static PlayitPartnerCreateAgentResult Failed(ProvisioningFailure failure, string? correlationId = null) => new()
    {
        Failure = failure,
        CorrelationId = correlationId,
        ErrorMessage = failure switch
        {
            ProvisioningFailure.InvalidInput => "Enter a Playit setup code first.",
            ProvisioningFailure.SetupCodeRejected => "Playit did not accept this setup code. Generate a fresh code on the Playit setup page, select Other, then connect again.",
            ProvisioningFailure.Configuration => "PocketMC's Playit provisioning service is not configured correctly. Please report this issue or use the standalone Playit app.",
            ProvisioningFailure.Authentication => "Playit provisioning authentication failed. Please report this issue or use the standalone Playit app.",
            ProvisioningFailure.RateLimited => "Playit is limiting provisioning requests. Wait before trying again, and generate a fresh code if needed.",
            ProvisioningFailure.Unavailable => "Unable to reach Playit provisioning services. Check your internet connection and try again.",
            ProvisioningFailure.OutcomeUnknown => "The connection was interrupted and Playit may already have created an agent. Check your agents on playit.gg before generating a new code.",
            ProvisioningFailure.AlreadyInProgress => "Playit provisioning is already in progress.",
            ProvisioningFailure.Cancelled => "Playit provisioning was cancelled before the request was submitted.",
            _ => "Could not provision the Playit agent."
        }
    };
}

public sealed class PlayitPartnerProvisioningClient
{
    private readonly Func<IReadOnlyList<string>> _getBackendUrls;
    private readonly HttpClient _httpClient;
    private readonly ILogger<PlayitPartnerProvisioningClient> _logger;

    public PlayitPartnerProvisioningClient(
        ApplicationState applicationState,
        SettingsManager settingsManager,
        ILogger<PlayitPartnerProvisioningClient> logger,
        HttpClient? httpClient = null)
        : this(() => settingsManager.GetPlayitPartnerBackendUrls(applicationState.Settings), logger, httpClient)
    {
    }

    // Isolated fixture seam: tests supply a fixed list, independent of the global
    // remote configuration (which other tests exercise) or process environment.
    internal PlayitPartnerProvisioningClient(
        IReadOnlyList<string> backendUrls,
        ILogger<PlayitPartnerProvisioningClient> logger,
        HttpClient httpClient)
        : this(() => backendUrls, logger, httpClient)
    {
    }

    private PlayitPartnerProvisioningClient(
        Func<IReadOnlyList<string>> getBackendUrls,
        ILogger<PlayitPartnerProvisioningClient> logger,
        HttpClient? httpClient)
    {
        _getBackendUrls = getBackendUrls;
        _logger = logger;
        _httpClient = httpClient ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    }

    public bool IsConfigured => _getBackendUrls().Count > 0;

    public Uri? GetSetupPageUri()
    {
        string setupUrl = PocketMC.Infrastructure.Configuration.AppConfig.LinkPlayitSetup;
        return Uri.TryCreate(setupUrl, UriKind.Absolute, out var uri)
            ? uri
            : null;
    }

    public async Task<PlayitPartnerCreateAgentResult> CreateAgentAsync(
        PlayitPartnerCreateAgentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.SetupCode))
            return PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.InvalidInput);

        var urls = _getBackendUrls();
        if (urls.Count == 0)
            return PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.Configuration);

        bool attempted = false;
        PlayitPartnerCreateAgentResult? firstSafeFailure = null;
        foreach (string url in urls)
        {
            if (cancellationToken.IsCancellationRequested)
                return PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.Cancelled);
            if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
                || baseUri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(baseUri.UserInfo))
                continue;
            attempted = true;
            // Health is a read-only preflight. A failed or unhealthy proxy can
            // safely be skipped without ever transmitting the one-use setup code.
            if (!await IsProxyHealthyAsync(baseUri, cancellationToken))
            {
                if (cancellationToken.IsCancellationRequested)
                    return PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.Cancelled);
                firstSafeFailure ??= PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.Unavailable);
                continue;
            }

            // This POST can consume a setup code and create an agent. Never replay it
            // just because a proxy returns an HTTP failure or the response is lost.
            var endpoint = new Uri(baseUri, "api/playit/partner/create-agent");
            var correlationId = Guid.NewGuid().ToString("N");
            bool responseReceived = false;
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = JsonContent.Create(request)
                };
                message.Headers.TryAddWithoutValidation("X-Request-ID", correlationId);
                using HttpResponseMessage response = await _httpClient.SendAsync(message,
                    HttpCompletionOption.ResponseHeadersRead, requestTimeout.Token);
                responseReceived = true;
                if (!response.IsSuccessStatusCode)
                {
                    var (failure, notSubmitted, proxyCorrelationId) = await ClassifyFailureAsync(response, requestTimeout.Token);
                    correlationId = proxyCorrelationId ?? correlationId;
                    _logger.LogWarning("Playit provisioning rejected or uncertain: {Status}, {Failure}, request {RequestId}.",
                        (int)response.StatusCode, failure, correlationId);
                    // Only a trusted proxy's explicit pre-submission configuration
                    // failure is eligible for another configured proxy. Never retry
                    // an authentication/rate limit/rejected setup code response.
                    if (notSubmitted)
                    {
                        firstSafeFailure ??= PlayitPartnerCreateAgentResult.Failed(failure, correlationId);
                        continue;
                    }
                    return PlayitPartnerCreateAgentResult.Failed(failure, correlationId);
                }

                if (response.Headers.TryGetValues("X-Request-ID", out var responseIds))
                {
                    foreach (var responseId in responseIds)
                    {
                        correlationId = ValidCorrelationId(responseId) ?? correlationId;
                        break;
                    }
                }
                var payload = await response.Content.ReadFromJsonAsync<PlayitPartnerCreateAgentResponse>(cancellationToken: requestTimeout.Token);
                if (payload == null || string.IsNullOrWhiteSpace(payload.AgentId) ||
                    string.IsNullOrWhiteSpace(payload.AgentSecretKey))
                    return PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.OutcomeUnknown, correlationId);

                return new PlayitPartnerCreateAgentResult { Success = true, Response = payload, CorrelationId = correlationId };
            }
            catch (HttpRequestException ex) when (!responseReceived && ex.HttpRequestError == HttpRequestError.NameResolutionError)
            {
                // DNS resolution failed before a request could have reached this proxy.
                _logger.LogWarning("Playit provisioning proxy DNS resolution failed; request {RequestId}.", correlationId);
                firstSafeFailure ??= PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.Unavailable, correlationId);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or System.IO.IOException or NotSupportedException)
            {
                // Do not log exception bodies/URLs: upstream responses may contain credentials.
                _logger.LogWarning("Playit provisioning outcome uncertain ({FailureType}); request {RequestId}.",
                    ex.GetType().Name, correlationId);
                return PlayitPartnerCreateAgentResult.Failed(ProvisioningFailure.OutcomeUnknown, correlationId);
            }
        }

        return firstSafeFailure ?? PlayitPartnerCreateAgentResult.Failed(attempted
            ? ProvisioningFailure.Unavailable : ProvisioningFailure.Configuration);
    }

    private async Task<bool> IsProxyHealthyAsync(Uri baseUri, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var correlationId = Guid.NewGuid().ToString("N");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "health"));
            request.Headers.TryAddWithoutValidation("X-Request-ID", correlationId);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.IsSuccessStatusCode)
                return true;
            _logger.LogWarning("Playit provisioning health check failed: {Status}; request {RequestId}.",
                (int)response.StatusCode, correlationId);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.IO.IOException)
        {
            _logger.LogWarning("Playit provisioning health check failed ({FailureType}); request {RequestId}.",
                ex.GetType().Name, correlationId);
        }
        return false;
    }

    private static async Task<(ProvisioningFailure Failure, bool NotSubmitted, string? CorrelationId)> ClassifyFailureAsync(HttpResponseMessage response, CancellationToken token)
    {
        // Recognize legacy exact codes and typed proxy errors without displaying response bodies.
        string? error = null;
        string? upstream = null;
        string? outcome = null;
        string? correlationId = null;
        if (response.Headers.TryGetValues("X-Request-ID", out var headerValues))
        {
            foreach (var value in headerValues)
            {
                correlationId = ValidCorrelationId(value);
                break;
            }
        }
        try
        {
            if (response.Content.Headers.ContentLength is <= 4096 || response.Content.Headers.ContentLength is null)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                var buffer = new byte[4097];
                int total = 0;
                while (total < buffer.Length)
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(total), token);
                    if (n == 0) break;
                    total += n;
                }
                if (total <= 4096)
                {
                    using var document = JsonDocument.Parse(buffer.AsMemory(0, total));
                    if (document.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        error = ReadString(document.RootElement, "error");
                        upstream = ReadString(document.RootElement, "message");
                        outcome = ReadString(document.RootElement, "outcome");
                        correlationId = ValidCorrelationId(ReadString(document.RootElement, "correlationId")) ?? correlationId;
                    }
                }
            }
        }
        catch (JsonException) { }

        if (outcome == "ambiguous" || error == "ambiguous_outcome")
            return (ProvisioningFailure.OutcomeUnknown, false, correlationId);
        if ((error == "upstream_error" && upstream == "SetupCodeNotFound") ||
            error is "setup_code_not_found" or "setup_code_rejected" or "invalid_setup_code" or "setup_code_expired" or "setup_code_consumed")
            return (ProvisioningFailure.SetupCodeRejected, false, correlationId);
        if (error is "configuration_error" or "partner_configuration_error")
            return (ProvisioningFailure.Configuration, error == "configuration_error" && outcome == "not_submitted" && (int)response.StatusCode >= 500, correlationId);
        if (error is "authentication_error" or "partner_authentication_error" ||
            response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return (ProvisioningFailure.Authentication, false, correlationId);
        if (error == "rate_limited" || response.StatusCode == HttpStatusCode.TooManyRequests)
            return (ProvisioningFailure.RateLimited, false, correlationId);
        if (error == "upstream_error" && outcome == "not_submitted")
            return (ProvisioningFailure.Unavailable, false, correlationId);

        return (ProvisioningFailure.OutcomeUnknown, false, correlationId);
    }

    private static string? ValidCorrelationId(string? value) =>
        value is { Length: 32 or 36 } && Guid.TryParse(value, out var id)
            ? id.ToString("N") : null;

    private static string? ReadString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() : null;
}
