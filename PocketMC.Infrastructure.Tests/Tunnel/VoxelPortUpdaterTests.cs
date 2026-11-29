using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public sealed class VoxelPortUpdaterTests : IDisposable
{
    private const string Channel = "https://cli.voxelport.in/agent/v1";
    private readonly string _root = Directory.CreateTempSubdirectory("vp-update-").FullName;
    private readonly ECDsa _current = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _spare = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _stranger = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private byte[] _manifest = Array.Empty<byte>();
    private byte[] _signature = Array.Empty<byte>();
    private readonly Dictionary<string, string> _files = new();
    private readonly HashSet<string> _silent = new();
    private int _downloads;
    private bool _offline;

    public void Dispose()
    {
        _current.Dispose();
        _spare.Dispose();
        _stranger.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private void Publish(string version, string program, ECDsa? key = null, int protocol = 1, string? url = null, string? sha = null, long? size = null)
    {
        url ??= $"{Channel}/{version}/voxelport-agent.exe";
        _files[url] = program;
        byte[] bytes = Encoding.UTF8.GetBytes(program);
        _manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version,
            protocol,
            url,
            sha256 = sha ?? Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            size = size ?? bytes.Length,
        });
        _signature = (key ?? _current).SignData(_manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    private VoxelPortRuntime Runtime() => new(
        async (url, destination, _, _, token) =>
        {
            Interlocked.Increment(ref _downloads);
            await Task.Delay(30, token);
            await File.WriteAllTextAsync(destination, _files[url], token);
        },
        (url, _) => _offline
            ? throw new HttpRequestException("offline")
            : Task.FromResult(url.EndsWith(".sig", StringComparison.Ordinal) ? _signature : _manifest),
        // the program "says hello" with the version written in it, unless it is a broken one
        (path, _) =>
        {
            string program = File.ReadAllText(path);
            return Task.FromResult(_silent.Contains(program) ? null : ((int Protocol, string Version)?)(1, program.Split(' ')[^1]));
        },
        new[] { Key(_current), Key(_spare) });

    private static string Key(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

    private string Installed() => File.ReadAllText(VoxelPortRuntime.ExecutableIn(_root));

    [Fact]
    public async Task InstallsASignedRelease_AndThenAsksForNothing()
    {
        Publish("1.0.0", "agent 1.0.0");
        VoxelPortRuntime runtime = Runtime();
        Assert.False(runtime.IsInstalled(_root));

        await runtime.EnsureInstalledAsync(_root);
        _offline = true;
        await runtime.EnsureInstalledAsync(_root);

        Assert.True(runtime.IsInstalled(_root));
        Assert.Equal("agent 1.0.0", Installed());
        Assert.Equal("1.0.0", runtime.InstalledVersion(_root));
        Assert.Equal(1, _downloads);
    }

    [Fact]
    public async Task UpdatesToAHigherVersion_SignedByEitherKey()
    {
        Publish("1.0.0", "agent 1.0.0");
        VoxelPortRuntime runtime = Runtime();
        await runtime.EnsureInstalledAsync(_root);
        string first = VoxelPortRuntime.ExecutableIn(_root);

        Publish("1.10.0", "agent 1.10.0", _spare);
        Assert.True(await runtime.CheckForUpdateAsync(_root));

        Assert.Equal("agent 1.10.0", Installed());
        Assert.True(File.Exists(first), "a running tunnel still has its program");
        Assert.False(await runtime.CheckForUpdateAsync(_root));
    }

    [Theory]
    [InlineData("stranger")]
    [InlineData("tampered")]
    [InlineData("hash")]
    [InlineData("size")]
    [InlineData("protocol")]
    [InlineData("http")]
    [InlineData("older")]
    [InlineData("version")]
    public async Task RefusesWhatItShould_AndKeepsWhatItHas(string wrong)
    {
        Publish("1.1.0", "agent 1.1.0");
        VoxelPortRuntime runtime = Runtime();
        await runtime.EnsureInstalledAsync(_root);
        switch (wrong)
        {
            case "stranger": Publish("1.2.0", "agent 1.2.0", _stranger); break;
            case "tampered": Publish("1.2.0", "agent 1.2.0"); _manifest[^2] ^= 1; break;
            case "hash": Publish("1.2.0", "agent 1.2.0", sha: new string('0', 64)); break;
            case "size": Publish("1.2.0", "agent 1.2.0", size: 3); break;
            case "protocol": Publish("1.2.0", "agent 1.2.0", protocol: 2); break;
            case "http": Publish("1.2.0", "agent 1.2.0", url: "http://cli.voxelport.in/a.exe"); break;
            case "older": Publish("1.0.9", "agent 1.0.9"); break;
            default: Publish("../../x", "agent x"); break;
        }

        try
        {
            Assert.False(await runtime.CheckForUpdateAsync(_root));
        }
        catch (CryptographicException)
        {
        }

        Assert.Equal("agent 1.1.0", Installed());
        Assert.Equal("1.1.0", runtime.InstalledVersion(_root));
    }

    [Fact]
    public async Task ANewVersionThatDoesNotSayHello_IsNotSwitchedTo()
    {
        Publish("1.0.0", "agent 1.0.0");
        VoxelPortRuntime runtime = Runtime();
        await runtime.EnsureInstalledAsync(_root);

        Publish("1.0.1", "broken 1.0.1");
        _silent.Add("broken 1.0.1");

        Assert.False(await runtime.CheckForUpdateAsync(_root));
        Assert.Equal("agent 1.0.0", Installed());
    }

    [Fact]
    public async Task Offline_KeepsTheInstalledOne_AndAFirstInstallSaysSo()
    {
        _offline = true;
        VoxelPortRuntime runtime = Runtime();
        await Assert.ThrowsAsync<HttpRequestException>(() => runtime.EnsureInstalledAsync(_root));

        _offline = false;
        Publish("1.0.0", "agent 1.0.0");
        await runtime.EnsureInstalledAsync(_root);
        _offline = true;

        await Assert.ThrowsAsync<HttpRequestException>(() => runtime.CheckForUpdateAsync(_root));
        Assert.Equal("agent 1.0.0", Installed());
    }

    [Fact]
    public async Task AProgramRemovedByAntivirus_IsFetchedAgain_ButNeverAnOlderOne()
    {
        Publish("1.1.0", "agent 1.1.0");
        VoxelPortRuntime runtime = Runtime();
        await runtime.EnsureInstalledAsync(_root);
        File.Delete(VoxelPortRuntime.ExecutableIn(_root));
        Assert.False(runtime.IsInstalled(_root));

        await runtime.EnsureInstalledAsync(_root);
        Assert.Equal("agent 1.1.0", Installed());

        File.Delete(VoxelPortRuntime.ExecutableIn(_root));
        Publish("1.0.0", "agent 1.0.0");
        await Assert.ThrowsAnyAsync<Exception>(() => runtime.EnsureInstalledAsync(_root));
    }

    [Fact]
    public async Task TwoServersStartingAtOnce_DownloadOnce()
    {
        Publish("1.0.0", "agent 1.0.0");
        VoxelPortRuntime runtime = Runtime();

        await Task.WhenAll(runtime.EnsureInstalledAsync(_root), runtime.EnsureInstalledAsync(_root));

        Assert.Equal(1, _downloads);
    }

    [Fact]
    public async Task ADownloadCutHalfWay_LeavesNothingToRun()
    {
        Publish("1.0.0", "agent 1.0.0");
        var runtime = new VoxelPortRuntime(
            async (_, destination, _, _, _) =>
            {
                await File.WriteAllTextAsync(destination, "age");
                throw new IOException("connection reset");
            },
            (url, _) => Task.FromResult(url.EndsWith(".sig", StringComparison.Ordinal) ? _signature : _manifest),
            (_, _) => Task.FromResult<(int, string)?>((1, "1.0.0")),
            new[] { Key(_current) });

        await Assert.ThrowsAsync<IOException>(() => runtime.EnsureInstalledAsync(_root));

        Assert.False(runtime.IsInstalled(_root));
        Assert.Empty(Directory.GetFiles(_root, "*.exe", SearchOption.AllDirectories));
    }

    [Fact]
    public void TheBuiltInChannelAndKeysAreReal()
    {
        Assert.Equal("https://cli.voxelport.in/agent/v1", VoxelPortRuntime.Channel);
        Assert.Equal(2, VoxelPortRuntime.PublicKeys.Count);
        foreach (string key in VoxelPortRuntime.PublicKeys)
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            Assert.Equal(256, ecdsa.KeySize);
        }
    }
}
