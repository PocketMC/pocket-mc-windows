using System.Net;
using System.Net.Http;
using System.Text;
using PocketMC.Infrastructure.Instances.Providers;

namespace PocketMC.Infrastructure.Tests.Instances.Providers;

public sealed class MavenInstallerIntegrityTests
{
    [Theory]
    [InlineData("B19BE6ABED292CDA06426133243F99E461AC4A0F", "b19be6abed292cda06426133243f99e461ac4a0f")]
    [InlineData("  B19BE6ABED292CDA06426133243F99E461AC4A0F  ", "b19be6abed292cda06426133243f99e461ac4a0f")]
    [InlineData("not-a-digest", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("B19BE6ABED292CDA06426133243F99E461AC4A0", null)]
    public void NormalizeSha1_ValidatesAndLowercasesDigests(string? raw, string? expected)
    {
        Assert.Equal(expected, MavenInstallerIntegrity.NormalizeSha1(raw));
    }

    [Fact]
    public async Task ResolveInstallerSha1Async_ReturnsDigestWhenSidecarIsServed()
    {
        var handler = new FixedBodyHandler(HttpStatusCode.OK, "B19BE6ABED292CDA06426133243F99E461AC4A0F\n");

        string? sha1 = await MavenInstallerIntegrity.ResolveInstallerSha1Async(
            new HttpClient(handler), "https://maven.example/net/forge/1.20.1-47.3.1/forge-1.20.1-47.3.1-installer.jar");

        Assert.Equal("b19be6abed292cda06426133243f99e461ac4a0f", sha1);
        Assert.EndsWith(".sha1", handler.LastRequestedUri);
    }

    [Fact]
    public async Task ResolveInstallerSha1Async_ReturnsNullWhenSidecarIsMissingOrMalformed()
    {
        Assert.Null(await MavenInstallerIntegrity.ResolveInstallerSha1Async(
            new HttpClient(new FixedBodyHandler(HttpStatusCode.NotFound, "404 not found")),
            "https://maven.example/net/forge/x/jar"));

        Assert.Null(await MavenInstallerIntegrity.ResolveInstallerSha1Async(
            new HttpClient(new FixedBodyHandler(HttpStatusCode.OK, "not a hex digest")),
            "https://maven.example/net/forge/x/jar"));
    }

    private sealed class FixedBodyHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;
        private string? _lastUri;

        public string? LastRequestedUri => _lastUri;

        public FixedBodyHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _lastUri = request.RequestUri?.ToString();
            return Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8)
            });
        }
    }
}
