using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Interfaces.AI;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.AI;
using PocketMC.Infrastructure.AI.Providers;
using Xunit;

namespace PocketMC.Infrastructure.Tests.AI;

public class LlmProviderFactoryTests
{
    private sealed class CapturingHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _responder;
        public string LastRequestBody { get; private set; } = string.Empty;

        public CapturingHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content != null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            return await _responder(request);
        }
    }

    [Fact]
    public void GetProvider_ResolvesCorrectProvider()
    {
        // Arrange
        var services = new ServiceCollection();

        var mockGemini = new Mock<ILlmProvider>();
        mockGemini.Setup(p => p.ProviderType).Returns(AiProviderType.Gemini);

        var mockOpenAi = new Mock<ILlmProvider>();
        mockOpenAi.Setup(p => p.ProviderType).Returns(AiProviderType.OpenAI);

        services.AddSingleton(mockGemini.Object);
        services.AddSingleton(mockOpenAi.Object);

        var serviceProvider = services.BuildServiceProvider();
        var factory = new LlmProviderFactory(serviceProvider);

        // Act
        var result = factory.GetProvider(AiProviderType.OpenAI);

        // Assert
        Assert.Equal(AiProviderType.OpenAI, result.ProviderType);
    }

    [Theory]
    [InlineData(AiProviderType.Gemini, "gemini-3.8-flash")]
    [InlineData(AiProviderType.OpenAI, "gpt-6-luna")]
    [InlineData(AiProviderType.Claude, "claude-haiku-5-5")]
    [InlineData(AiProviderType.Mistral, "mistral-large-latest")]
    [InlineData(AiProviderType.Groq, "openai/gpt-oss-20b")]
    [InlineData(AiProviderType.Ollama, "qwen3:8b")]
    public void GetProviderDefaults_ReturnsExpectedActiveDefaults(AiProviderType providerType, string expectedModel)
    {
        var factory = new LlmProviderFactory(new ServiceCollection().BuildServiceProvider());

        var (defaultModel, defaultEndpoint) = factory.GetProviderDefaults(providerType);

        Assert.Equal(expectedModel, defaultModel);
        Assert.False(string.IsNullOrWhiteSpace(defaultEndpoint));
    }

    [Fact]
    public async Task OpenAiProvider_Gpt6Model_UsesMaxCompletionTokensAndOmitsTemperature()
    {
        var handler = new CapturingHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""")
        }));

        var provider = new OpenAiProvider(new HttpClient(handler), NullLogger<OpenAiProvider>.Instance);
        var result = await provider.GenerateCompletionAsync("test-key", "gpt-6-luna", "", "sys", "user");

        Assert.True(result.Success);
        using var doc = JsonDocument.Parse(handler.LastRequestBody);
        Assert.Equal("gpt-6-luna", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(4096, doc.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("max_tokens", out _));
        Assert.False(doc.RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task OpenAiProvider_LegacyGpt4Model_UsesLegacySamplingParameters()
    {
        var handler = new CapturingHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""")
        }));

        var provider = new OpenAiProvider(new HttpClient(handler), NullLogger<OpenAiProvider>.Instance);
        var result = await provider.GenerateCompletionAsync("test-key", "gpt-4o-mini", "", "sys", "user");

        Assert.True(result.Success);
        using var doc = JsonDocument.Parse(handler.LastRequestBody);
        Assert.Equal("gpt-4o-mini", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(4096, doc.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("temperature", out _));
    }

    [Fact]
    public async Task ClaudeProvider_SkipsThinkingBlockAndReturnsTextBlock()
    {
        var handler = new CapturingHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
            {
              "content": [
                { "type": "thinking", "thinking": "Internal reasoning trace" },
                { "type": "text", "text": "Final answer" }
              ]
            }
            """)
        }));

        var provider = new ClaudeProvider(new HttpClient(handler), NullLogger<ClaudeProvider>.Instance);
        var result = await provider.GenerateCompletionAsync("test-key", "claude-opus-5-5", "", "sys", "user");

        Assert.True(result.Success);
        Assert.Equal("Final answer", result.Content);
    }

    [Fact]
    public async Task GeminiProvider_SkipsThoughtPartAndReturnsAnswerPart()
    {
        var handler = new CapturingHttpHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
            {
              "candidates": [
                {
                  "content": {
                    "parts": [
                      { "thought": true, "text": "Internal thought summary" },
                      { "text": "Final Gemini answer" }
                    ]
                  }
                }
              ]
            }
            """)
        }));

        var provider = new GeminiProvider(new HttpClient(handler), NullLogger<GeminiProvider>.Instance);
        var result = await provider.GenerateCompletionAsync("test-key", "gemini-4-hydrogen", "", "", "user");

        Assert.True(result.Success);
        Assert.Equal("Final Gemini answer", result.Content);
    }
}