using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public sealed class PlayitPartnerProvisioningClientTests
{
    private static PlayitPartnerCreateAgentRequest Request() => new()
    {
        SetupCode = "test-setup-code",
        AgentVersion = new PlayitPartnerAgentVersion { VersionMajor = 1 }
    };

    private static PlayitPartnerProvisioningClient Client(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sender,
        bool handleHealth = false,
        IReadOnlyList<string>? proxyUrls = null)
    {
        return new PlayitPartnerProvisioningClient(
            proxyUrls ?? new[] { "https://primary.test", "https://secondary.test" },
            NullLogger<PlayitPartnerProvisioningClient>.Instance,
            new HttpClient(new DelegateHttpMessageHandler((message, token) =>
                !handleHealth && message.Method == HttpMethod.Get
                    ? Task.FromResult(Reply(HttpStatusCode.OK, "{}"))
                    : sender(message, token))));
    }

    private static HttpResponseMessage Reply(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task UnhealthyPrimaryUsesHealthyBackupBeforeSendingSetupCode()
    {
        var calls = new List<(HttpMethod Method, string Host)>();
        var client = Client((message, _) =>
        {
            calls.Add((message.Method, message.RequestUri!.Host));
            if (message.Method == HttpMethod.Get)
            {
                Assert.Equal("/health", message.RequestUri.AbsolutePath);
                Assert.Null(message.Content);
                return Task.FromResult(Reply(calls.Count == 1
                    ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, "{}"));
            }
            return Task.FromResult(Reply(HttpStatusCode.OK,
                """{"agentId":"test-agent","agentSecretKey":"test-secret"}"""));
        }, handleHealth: true);
        var result = await client.CreateAgentAsync(Request());
        Assert.True(result.Success);
        Assert.Equal(new[] { HttpMethod.Get, HttpMethod.Get, HttpMethod.Post }, calls.Select(c => c.Method));
        Assert.Equal("primary.test", calls[0].Host);
        Assert.Equal("secondary.test", calls[1].Host);
        Assert.Equal(calls[1].Host, calls[2].Host);
    }

    [Fact]
    public async Task NoHealthyProxyMeansNoSetupCodeIsSubmitted()
    {
        int healthCalls = 0;
        var client = Client((message, _) =>
        {
            Assert.Equal(HttpMethod.Get, message.Method);
            healthCalls++;
            return Task.FromResult(Reply(HttpStatusCode.ServiceUnavailable, "{}"));
        }, handleHealth: true);
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(ProvisioningFailure.Unavailable, result.Failure);
        Assert.Equal(2, healthCalls);
    }

    [Fact]
    public async Task OnlyConfiguredProxyIsCheckedWhenItsHealthFails()
    {
        int calls = 0;
        var client = Client((message, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Get, message.Method);
            Assert.Equal("only-proxy.test", message.RequestUri!.Host);
            return Task.FromResult(Reply(HttpStatusCode.ServiceUnavailable, "{}"));
        }, handleHealth: true, proxyUrls: new[] { "https://only-proxy.test" });

        Assert.True(client.IsConfigured);
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(ProvisioningFailure.Unavailable, result.Failure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EmptyProxyListDoesNotSendAnyRequests()
    {
        var client = Client((_, _) => throw new InvalidOperationException("Unexpected request"),
            handleHealth: true, proxyUrls: Array.Empty<string>());

        Assert.False(client.IsConfigured);
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(ProvisioningFailure.Configuration, result.Failure);
    }

    [Fact]
    public async Task SuccessfulProvisioningReturnsCredentialsAndDoesNotReplay()
    {
        int calls = 0;
        var client = Client((message, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, message.Method);
            Assert.True(message.Headers.Contains("X-Request-ID"));
            return Task.FromResult(Reply(HttpStatusCode.OK,
                """{"agentId":"test-agent","agentSecretKey":"test-secret"}"""));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.True(result.Success);
        Assert.Equal("test-agent", result.Response?.AgentId);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, """{"error":"upstream_error","message":"SetupCodeNotFound"}""", ProvisioningFailure.SetupCodeRejected)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"setup_code_expired"}""", ProvisioningFailure.SetupCodeRejected)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":"rate_limited"}""", ProvisioningFailure.RateLimited)]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"authentication_error"}""", ProvisioningFailure.Authentication)]
    [InlineData(HttpStatusCode.InternalServerError, """{"error":"server_error","message":"sensitive-token"}""", ProvisioningFailure.OutcomeUnknown)]
    [InlineData(HttpStatusCode.BadGateway, "malformed response sensitive-token", ProvisioningFailure.OutcomeUnknown)]
    [InlineData(HttpStatusCode.OK, """{"agentId":"partial","message":"sensitive-token"}""", ProvisioningFailure.OutcomeUnknown)]
    public async Task HttpResultIsNeverReplayedAndMessagesAreRedacted(HttpStatusCode status,
        string json, ProvisioningFailure failure)
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(Reply(status, json));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.False(result.Success);
        Assert.Equal(failure, result.Failure);
        Assert.DoesNotContain("sensitive-token", result.ErrorMessage!);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExplicitPreSubmissionConfigurationFailureAllowsFallback()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? Reply(HttpStatusCode.ServiceUnavailable, """{"error":"configuration_error","outcome":"not_submitted"}""")
                : Reply(HttpStatusCode.OK, """{"agentId":"test-agent","agentSecretKey":"test-secret"}"""));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.True(result.Success);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"configuration_error","outcome":"not_submitted"}""", ProvisioningFailure.Configuration)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"upstream_error","outcome":"not_submitted"}""", ProvisioningFailure.Unavailable)]
    public async Task OtherNotSubmittedResponsesAreNotReplayed(HttpStatusCode status, string json, ProvisioningFailure failure)
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(Reply(status, json));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(failure, result.Failure);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("2d2e2de1-0973-4257-b6da-70870ca68c3a", "2d2e2de109734257b6da70870ca68c3a")]
    [InlineData("secret-token-not-a-guid", null)]
    public async Task OnlyValidProxyCorrelationIdsAreReturned(string proxyId, string? expected)
    {
        string? requestId = null;
        var client = Client((message, _) =>
        {
            requestId = message.Headers.GetValues("X-Request-ID").Single();
            return Task.FromResult(Reply(HttpStatusCode.BadRequest,
                $$"""{"error":"setup_code_not_found","correlationId":"{{proxyId}}"}"""));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(expected ?? requestId, result.CorrelationId);
        Assert.DoesNotContain("secret-token", result.ErrorMessage!);
    }

    [Fact]
    public async Task ExhaustedSafeFallbackPreservesFirstFailureAndCorrelation()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            if (calls == 1)
                return Task.FromResult(Reply(HttpStatusCode.ServiceUnavailable,
                    """{"error":"configuration_error","outcome":"not_submitted","correlationId":"2d2e2de1-0973-4257-b6da-70870ca68c3a"}"""));
            throw new HttpRequestException(HttpRequestError.NameResolutionError, "unresolved");
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(ProvisioningFailure.Configuration, result.Failure);
        Assert.Equal("2d2e2de109734257b6da70870ca68c3a", result.CorrelationId);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task AmbiguousTypedOutcomeOverridesRateLimitAndDoesNotReplay()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(Reply(HttpStatusCode.TooManyRequests,
                """{"error":"rate_limited","outcome":"ambiguous"}"""));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(ProvisioningFailure.OutcomeUnknown, result.Failure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task LostResponseIsAmbiguousAndNeverReplayed()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            throw new HttpRequestException("lost successful response, secret test-secret");
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.Equal(ProvisioningFailure.OutcomeUnknown, result.Failure);
        Assert.DoesNotContain("test-secret", result.ErrorMessage!);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellationBeforeDispatchNeverSubmits()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(Reply(HttpStatusCode.OK, "{}"));
        });
        using var token = new CancellationTokenSource();
        token.Cancel();
        var result = await client.CreateAgentAsync(Request(), token.Token);
        Assert.Equal(ProvisioningFailure.Cancelled, result.Failure);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task CancellationAfterDispatchIsAmbiguous()
    {
        int calls = 0;
        using var token = new CancellationTokenSource();
        var client = Client((_, _) =>
        {
            calls++;
            token.Cancel();
            throw new OperationCanceledException(token.Token);
        });
        var result = await client.CreateAgentAsync(Request(), token.Token);
        Assert.Equal(ProvisioningFailure.OutcomeUnknown, result.Failure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task EmptySetupCodeDoesNotSubmit()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(Reply(HttpStatusCode.OK, "{}"));
        });
        var result = await client.CreateAgentAsync(new PlayitPartnerCreateAgentRequest());
        Assert.Equal(ProvisioningFailure.InvalidInput, result.Failure);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task DnsFailureAllowsOnlyPreSubmissionFallback()
    {
        int calls = 0;
        var client = Client((_, _) =>
        {
            calls++;
            if (calls == 1)
                throw new HttpRequestException(HttpRequestError.NameResolutionError, "unresolved");
            return Task.FromResult(Reply(HttpStatusCode.OK,
                """{"agentId":"test-agent","agentSecretKey":"test-secret"}"""));
        });
        var result = await client.CreateAgentAsync(Request());
        Assert.True(result.Success);
        Assert.Equal(2, calls);
    }
}
