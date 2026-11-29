using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public class VoxelPortRuntimeTests
{
    private const string Good = "the real program";
    private static readonly string GoodHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Good))).ToLowerInvariant();

    private static VoxelPortRuntime Runtime(string downloads, List<string>? asked = null) => new(
        (url, destination, hash, progress, token) =>
        {
            asked?.Add(url);
            File.WriteAllText(destination, downloads);
            return Task.CompletedTask;
        },
        "https://example.invalid/voxelport-tui.exe",
        GoodHash);

    [Fact]
    public async Task EnsureInstalled_DownloadsOnceAndThenLeavesItAlone()
    {
        using var root = new TempFolder();
        var asked = new List<string>();
        VoxelPortRuntime runtime = Runtime(Good, asked);
        Assert.False(runtime.IsInstalled(root.Path));

        await runtime.EnsureInstalledAsync(root.Path);
        await runtime.EnsureInstalledAsync(root.Path);

        Assert.Single(asked);
        Assert.True(runtime.IsInstalled(root.Path));
        Assert.Equal(Good, File.ReadAllText(Path.Combine(root.Path, "tunnel", "voxelport-tui.exe")));
    }

    [Fact]
    public async Task EnsureInstalled_ReplacesADamagedProgram()
    {
        using var root = new TempFolder();
        Directory.CreateDirectory(Path.Combine(root.Path, "tunnel"));
        File.WriteAllText(Path.Combine(root.Path, "tunnel", "voxelport-tui.exe"), "damaged");

        await Runtime(Good).EnsureInstalledAsync(root.Path);

        Assert.Equal(Good, File.ReadAllText(Path.Combine(root.Path, "tunnel", "voxelport-tui.exe")));
    }

    [Fact]
    public async Task EnsureInstalled_RefusesADownloadThatIsNotThePinnedFile()
    {
        using var root = new TempFolder();

        await Assert.ThrowsAsync<CryptographicException>(() => Runtime("something else").EnsureInstalledAsync(root.Path));

        Assert.Empty(Directory.GetFiles(Path.Combine(root.Path, "tunnel")));
    }

    [Fact]
    public void PinnedDownload_IsHttpsOnVoxelPortWithAFullHash()
    {
        Assert.StartsWith("https://cli.voxelport.in/", VoxelPortRuntime.DownloadUrl);
        Assert.Matches("^[0-9a-f]{64}$", VoxelPortRuntime.ExpectedSha256);
    }

    private static Func<IReadOnlyList<string>, ProcessStartInfo> Fake(string folder, string script) => arguments =>
    {
        string path = Path.Combine(folder, "fake.ps1");
        File.WriteAllText(path, script);
        var info = new ProcessStartInfo("powershell.exe");
        foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path })
        {
            info.ArgumentList.Add(a);
        }
        foreach (string a in arguments)
        {
            info.ArgumentList.Add(a);
        }
        return info;
    };

    [Fact]
    public async Task Account_ReportsTheSignInAddressAndTheResult()
    {
        using var folder = new TempFolder();
        var urls = new List<string>();
        var account = new VoxelPortAccount(Fake(folder.Path, """
            Write-Output '{"event":"sign_in","url":"https://accounts.voxelport.in/x"}'
            Write-Output ('{"event":"account","signed_in":true,"allowed":true,"name":"' + $args[-1] + '","id":"0123456789ab"}')
            """));

        VoxelPortAccountStatus status = await account.RunAsync(folder.Path, VoxelPortAccountCommand.SignIn, urls.Add);

        Assert.Equal(new[] { "https://accounts.voxelport.in/x" }, urls);
        Assert.True(status.SignedIn);
        Assert.True(status.Allowed);
        Assert.Equal("sign-in", status.Name);
        Assert.Equal("0123456789ab", status.Id);
    }

    [Fact]
    public async Task Account_SurfacesTheProgramsError()
    {
        using var folder = new TempFolder();
        var account = new VoxelPortAccount(Fake(folder.Path, """Write-Output '{"event":"error","message":"no network"}'"""));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => account.RunAsync(folder.Path, VoxelPortAccountCommand.Status));

        Assert.Equal("no network", error.Message);
    }

    [Fact]
    public async Task Account_CanBeCancelledWhileWaitingForTheBrowser()
    {
        using var folder = new TempFolder();
        var account = new VoxelPortAccount(Fake(folder.Path, "Start-Sleep -Seconds 120"));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => account.RunAsync(folder.Path, VoxelPortAccountCommand.SignIn, token: cancel.Token).WaitAsync(TimeSpan.FromSeconds(30)));
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vp-runtime-").FullName;
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }
}
