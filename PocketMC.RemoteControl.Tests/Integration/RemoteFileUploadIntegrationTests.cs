using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Services.Instances;
using PocketMC.Application.Services.Shell;
using PocketMC.Domain.Models;
using PocketMC.Infrastructure.Instances;
using PocketMC.RemoteControl.Hosting;
using PocketMC.RemoteControl.Services;
using PocketMC.RemoteControl.Tunnels;

namespace PocketMC.RemoteControl.Tests.Integration;

public sealed class RemoteFileUploadIntegrationTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PocketMC-Remote-Upload-" + Guid.NewGuid().ToString("N"));
    private readonly ApplicationState _state = new();
    private readonly RemoteAuthenticationService _auth = new();
    private readonly Mock<IServerLifecycleService> _lifecycle = new();
    private readonly RemoteControlUser _user;
    private readonly InstanceMetadata _metadata = new() { Id = Guid.NewGuid(), ServerType = "Paper", Name = "UploadTarget" };
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _client;
    private readonly RemoteDashboardHost _host;
    private readonly string _serverDir;
    private readonly int _port;

    public RemoteFileUploadIntegrationTests()
    {
        _serverDir = Path.Combine(_root, "servers", "upload-target");
        Directory.CreateDirectory(_serverDir);
        _state.Settings.AppRootPath = _root;

        var settings = _state.Settings.RemoteControl;
        settings.Enabled = true;
        settings.RequireAuthentication = true;
        settings.AccessMode = RemoteAccessMode.LanOnly;
        settings.Username = "owner";
        settings.PasswordHash = _auth.HashPassword("owner-pass");

        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        settings.Port = _port;

        _user = new RemoteControlUser
        {
            Username = "uploader",
            PasswordHash = _auth.HashPassword("upload-pass"),
            AllowAllInstances = true,
            AllowRemoteFileManager = true,
            AllowRemoteServerSettings = false
        };
        settings.Users.Add(_user);

        var paths = new InstancePathService(_state);
        var registry = new InstanceRegistry(paths, NullLogger<InstanceRegistry>.Instance);
        registry.Register(_metadata, _serverDir);
        var manager = new InstanceManager(registry, paths, _state, Mock.Of<IAssetProvider>(), NullLogger<InstanceManager>.Instance, Mock.Of<IServiceProvider>());
        var detector = new GeyserDetector(new PocketMC.Infrastructure.Marketplace.AddonManifestService());
        var audit = new RemoteAuditLogService();
        var address = new PocketMC.RemoteControl.Services.LocalNetworkAddressService();

        _host = new RemoteDashboardHost(
            _state,
            new RemoteStatusService(registry, _lifecycle.Object, null!, address, _state, null!, detector),
            new RemoteInstanceControlService(registry, _lifecycle.Object),
            new RemotePlayerActionService(_state, registry, _lifecycle.Object, audit),
            new RemoteConsoleWebSocketHandler(_lifecycle.Object),
            audit,
            new RemoteRequestLimiter(),
            _lifecycle.Object,
            new RemoteTunnelManager(_state, Array.Empty<IRemoteTunnelProvider>()),
            address,
            _auth,
            NullLogger<RemoteDashboardHost>.Instance,
            registry,
            new ServerConfigurationService(manager, detector));

        _client = new HttpClient(new HttpClientHandler { CookieContainer = _cookies })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}")
        };
    }

    public async Task InitializeAsync()
    {
        await _host.StartAsync();
        using var login = await _client.PostAsJsonAsync("/api/login", new { username = "uploader", password = "upload-pass" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.StopAsync();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public async Task DirectUpload_SavesRegularAndZeroByteFilesInSubfolder()
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent("plugins/custom"), "path");

        var jarContent = new ByteArrayContent(Encoding.UTF8.GetBytes("jar-bytes"));
        jarContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        content.Add(jarContent, "files", "my-plugin.jar");

        var emptyContent = new ByteArrayContent(Array.Empty<byte>());
        emptyContent.Headers.ContentType = MediaTypeHeaderValue.Parse("application/octet-stream");
        content.Add(emptyContent, "files", "empty.marker");

        using var response = await _client.PostAsync($"/api/instances/{_metadata.Id}/files/upload", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("jar-bytes", File.ReadAllText(Path.Combine(_serverDir, "plugins", "custom", "my-plugin.jar")));
        string markerPath = Path.Combine(_serverDir, "plugins", "custom", "empty.marker");
        Assert.True(File.Exists(markerPath));
        Assert.Equal(0, new FileInfo(markerPath).Length);
    }

    [Fact]
    public async Task DirectUpload_BlocksProtectedRootFileWithoutSettingsPermission()
    {
        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(string.Empty), "path");
        content.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("online-mode=false")), "files", "server.properties");

        using var response = await _client.PostAsync($"/api/instances/{_metadata.Id}/files/upload", content);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(File.Exists(Path.Combine(_serverDir, "server.properties")));
    }

    [Fact]
    public async Task ChunkedUpload_ReassemblesMultiPartFileByteForByte()
    {
        byte[] part0 = Encoding.UTF8.GetBytes("FIRST-CHUNK-DATA|");
        byte[] part1 = Encoding.UTF8.GetBytes("SECOND-CHUNK-DATA|");
        byte[] part2 = Encoding.UTF8.GetBytes("FINAL-CHUNK");
        byte[][] parts = { part0, part1, part2 };
        string uploadId = Guid.NewGuid().ToString("N");

        for (int i = 0; i < parts.Length; i++)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("worlds"), "path");
            form.Add(new StringContent("archive.zip"), "fileName");
            form.Add(new StringContent(uploadId), "uploadId");
            form.Add(new StringContent(i.ToString()), "chunkIndex");
            form.Add(new StringContent(parts.Length.ToString()), "totalChunks");
            form.Add(new ByteArrayContent(parts[i]), "chunk", "archive.zip");

            using var res = await _client.PostAsync($"/api/instances/{_metadata.Id}/files/upload/chunk", form);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }

        string finalPath = Path.Combine(_serverDir, "worlds", "archive.zip");
        Assert.True(File.Exists(finalPath));
        Assert.Equal("FIRST-CHUNK-DATA|SECOND-CHUNK-DATA|FINAL-CHUNK", File.ReadAllText(finalPath));
    }

    [Fact]
    public async Task ChunkedUpload_RejectsOutOfOrderChunkAndProtectedFile()
    {
        string uploadId = Guid.NewGuid().ToString("N");
        using var skippedForm = new MultipartFormDataContent();
        skippedForm.Add(new StringContent("plugins"), "path");
        skippedForm.Add(new StringContent("test.jar"), "fileName");
        skippedForm.Add(new StringContent(uploadId), "uploadId");
        skippedForm.Add(new StringContent("1"), "chunkIndex");
        skippedForm.Add(new StringContent("2"), "totalChunks");
        skippedForm.Add(new ByteArrayContent(new byte[] { 1, 2, 3 }), "chunk", "test.jar");

        using var outOfOrder = await _client.PostAsync($"/api/instances/{_metadata.Id}/files/upload/chunk", skippedForm);
        Assert.Equal(HttpStatusCode.Conflict, outOfOrder.StatusCode);

        using var protectedForm = new MultipartFormDataContent();
        protectedForm.Add(new StringContent(string.Empty), "path");
        protectedForm.Add(new StringContent(".pocket-mc.json"), "fileName");
        protectedForm.Add(new StringContent(Guid.NewGuid().ToString("N")), "uploadId");
        protectedForm.Add(new StringContent("0"), "chunkIndex");
        protectedForm.Add(new StringContent("1"), "totalChunks");
        protectedForm.Add(new ByteArrayContent(Encoding.UTF8.GetBytes("{}")), "chunk", ".pocket-mc.json");

        using var forbidden = await _client.PostAsync($"/api/instances/{_metadata.Id}/files/upload/chunk", protectedForm);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
