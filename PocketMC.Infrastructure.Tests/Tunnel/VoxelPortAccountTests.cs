using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Infrastructure.Tunnel.VoxelPort;
using Xunit;

namespace PocketMC.Infrastructure.Tests.Tunnel;

public class VoxelPortAccountTests
{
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
