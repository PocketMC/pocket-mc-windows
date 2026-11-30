using System;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Polly;
using Polly.Extensions.Http;

namespace PocketMC.Infrastructure.Http
{
    public static class HttpClientBuilderExtensions
    {
        public static IHttpClientBuilder AddStandardResilience(this IHttpClientBuilder builder)
        {
            return builder
                .AddPolicyHandler(GetRetryPolicy())
                .AddPolicyHandler(GetCircuitBreakerPolicy());
        }

        /// <summary>
        /// Transient-failure retry WITHOUT a circuit breaker. Use this for clients that are
        /// also wired to a manual URL/mirror fallback loop (e.g. <see cref="DownloadMirrorHandler"/>):
        /// a global circuit breaker would open on the first proxy's 5xx/timeout and then short-circuit
        /// the fallback attempts to the next proxy with a BrokenCircuitException. The fallback logic
        /// owns advancing to the next URL; the retry policy just smooths single-URL transients.
        /// </summary>
        public static IHttpClientBuilder AddTransientResilience(this IHttpClientBuilder builder)
        {
            return builder.AddPolicyHandler(GetRetryPolicy());
        }

        private static IAsyncPolicy<HttpResponseMessage> GetRetryPolicy()
        {
            return HttpPolicyExtensions
                .HandleTransientHttpError()
                .WaitAndRetryAsync(3, retryAttempt => TimeSpan.FromSeconds(Math.Pow(2, retryAttempt)));
        }

        private static IAsyncPolicy<HttpResponseMessage> GetCircuitBreakerPolicy()
        {
            return HttpPolicyExtensions
                .HandleTransientHttpError()
                .CircuitBreakerAsync(5, TimeSpan.FromSeconds(30));
        }
    }
}
