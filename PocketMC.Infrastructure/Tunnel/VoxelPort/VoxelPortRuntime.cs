using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Tunnel.VoxelPort;

/// <summary>
/// The VoxelPort program PocketMC runs: one exact file, downloaded under the app folder and checked against its
/// SHA-256 before it is ever started. Updating it means changing the address and the hash here together.
/// </summary>
public sealed class VoxelPortRuntime
{
    public const string ExecutableName = "voxelport-tui.exe";
    public const string DownloadUrl = "https://cli.voxelport.in/pocketmc/1/voxelport-tui.exe";
    public const string ExpectedSha256 = "7ddb89124773e0b3dfdf877a644f4b89d1b3d688810ce56dbe0a67141d291ea5";

    public delegate Task Download(string url, string destinationPath, string expectedSha256, IProgress<DownloadProgress>? progress, CancellationToken token);

    private readonly Download _download;
    private readonly string _url;
    private readonly string _sha256;
    private readonly SemaphoreSlim _installing = new(1, 1);

    public VoxelPortRuntime(Download download, string url = DownloadUrl, string sha256 = ExpectedSha256)
    {
        _download = download;
        _url = url;
        _sha256 = sha256;
    }

    public static string FolderIn(string appRootPath) => Path.Combine(appRootPath, "tunnel");

    public static string ExecutableIn(string appRootPath) => Path.Combine(FolderIn(appRootPath), ExecutableName);

    /// <summary>Where the program keeps its sign-in and each server's identity.</summary>
    public static string DataIn(string appRootPath) => Path.Combine(FolderIn(appRootPath), "voxelport");

    public bool IsInstalled(string appRootPath) => Matches(ExecutableIn(appRootPath));

    private bool Matches(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        using FileStream stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), _sha256, StringComparison.OrdinalIgnoreCase);
    }

    public async Task EnsureInstalledAsync(string appRootPath, IProgress<DownloadProgress>? progress = null, CancellationToken token = default)
    {
        await _installing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (IsInstalled(appRootPath))
            {
                return;
            }

            Directory.CreateDirectory(FolderIn(appRootPath));
            string staged = Path.Combine(FolderIn(appRootPath), $"voxelport-{Guid.NewGuid():N}.download");
            try
            {
                await _download(_url, staged, _sha256, progress, token).ConfigureAwait(false);
                if (!Matches(staged))
                {
                    throw new CryptographicException("The downloaded VoxelPort program did not match its checksum.");
                }

                File.Move(staged, ExecutableIn(appRootPath), overwrite: true);
            }
            finally
            {
                File.Delete(staged);
            }
        }
        finally
        {
            _installing.Release();
        }
    }
}

public enum VoxelPortAccountCommand
{
    Status,
    SignIn,
    SignOut,
}

public sealed record VoxelPortAccountStatus(bool SignedIn, bool Allowed, string? Name, string? Id = null);

/// <summary>Asks the VoxelPort program about its account, and signs in or out with it.</summary>
public sealed class VoxelPortAccount
{
    private readonly Func<IReadOnlyList<string>, ProcessStartInfo> _startInfo;

    public VoxelPortAccount(Func<IReadOnlyList<string>, ProcessStartInfo> startInfo) => _startInfo = startInfo;

    /// <summary>The real program installed under <paramref name="appRootPath"/>.</summary>
    public static Func<IReadOnlyList<string>, ProcessStartInfo> Installed(Func<string> appRootPath) => arguments =>
    {
        var info = new ProcessStartInfo(VoxelPortRuntime.ExecutableIn(appRootPath()));
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    };

    public async Task<VoxelPortAccountStatus> RunAsync(
        string dataDirectory,
        VoxelPortAccountCommand command,
        Action<string>? onSignInUrl = null,
        CancellationToken token = default)
    {
        string verb = command switch
        {
            VoxelPortAccountCommand.SignIn => "sign-in",
            VoxelPortAccountCommand.SignOut => "sign-out",
            _ => "status",
        };
        VoxelPortAccountStatus? status = null;
        string? error = null;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var run = new VoxelPortShare(
            _startInfo(new[] { "--data", dataDirectory, "account", verb }),
            e =>
            {
                if (e.Event == "sign_in" && e.Url != null)
                {
                    onSignInUrl?.Invoke(e.Url);
                }
                else if (e.Event == "account")
                {
                    status = new VoxelPortAccountStatus(e.SignedIn, e.Allowed, e.Name, e.Id);
                }
                else if (e.Event == "error")
                {
                    error = e.Message;
                }
            },
            () => ended.TrySetResult());
        run.Start();
        try
        {
            await ended.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await run.StopAsync().ConfigureAwait(false);
            throw;
        }

        return status ?? throw new InvalidOperationException(error ?? "VoxelPort did not answer.");
    }
}
