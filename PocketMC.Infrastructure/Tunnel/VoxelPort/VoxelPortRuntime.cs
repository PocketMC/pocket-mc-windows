using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Tunnel.VoxelPort;

/// <summary>
/// The VoxelPort agent PocketMC runs. VoxelPort publishes releases to a channel; a release is only installed when its
/// manifest is signed with one of the keys below, it is not older than what is here, and the program says hello with
/// the protocol this app speaks. Each version has its own folder, so an update never touches a running tunnel.
/// </summary>
public sealed class VoxelPortRuntime
{
    public const string ExecutableName = "voxelport-agent.exe";
    public const string Channel = "https://cli.voxelport.in/agent/v1";
    public const int Protocol = 1;
    private const long LargestProgram = 100 * 1024 * 1024;

    /// <summary>The release key in use, and a spare for replacing it. Their private halves are VoxelPort's alone.</summary>
    public static IReadOnlyList<string> PublicKeys { get; } = new[]
    {
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEP/fi+UdTsJMUuB9SgFOLzvf2doB5t1TD/7vMMzcUMDoiTWWG9tCTxhPfIeDNbcrOZ+MvqdVfLka97Pjw9x5o8w==",
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEYdk4phUODRswWDbZZvC/7HfWHsp5S6whI0eWJlo/mpAPlCIWpOXw20gytQq2je3l2q8mb6CErsv+Z6/SIiH8IQ==",
    };

    public delegate Task Download(string url, string destinationPath, string expectedSha256, IProgress<DownloadProgress>? progress, CancellationToken token);

    private sealed record Release(string Version, string Url, string Sha256, long Size);
    private sealed record Current(string Version, string Sha256);

    private readonly Download _download;
    private readonly Func<string, CancellationToken, Task<byte[]>> _fetch;
    private readonly Func<string, CancellationToken, Task<(int Protocol, string Version)?>> _hello;
    private readonly IReadOnlyList<string> _keys;
    private readonly SemaphoreSlim _installing = new(1, 1);

    public VoxelPortRuntime(
        Download download,
        Func<string, CancellationToken, Task<byte[]>> fetch,
        Func<string, CancellationToken, Task<(int Protocol, string Version)?>>? hello = null,
        IReadOnlyList<string>? publicKeys = null)
    {
        _download = download;
        _fetch = fetch;
        _hello = hello ?? SayHelloAsync;
        _keys = publicKeys ?? PublicKeys;
    }

    public static string FolderIn(string appRootPath) => Path.Combine(appRootPath, "tunnel");

    /// <summary>Where the agent keeps its sign-in and each server's identity. Updates leave it alone.</summary>
    public static string DataIn(string appRootPath) => Path.Combine(FolderIn(appRootPath), "voxelport");

    private static string AgentFolder(string appRootPath) => Path.Combine(FolderIn(appRootPath), "agent");

    private static string CurrentFile(string appRootPath) => Path.Combine(AgentFolder(appRootPath), "current.json");

    private static string ProgramPath(string appRootPath, string version) => Path.Combine(AgentFolder(appRootPath), version, ExecutableName);

    private static Current? ReadCurrent(string appRootPath)
    {
        try
        {
            Current? current = JsonSerializer.Deserialize<Current>(File.ReadAllText(CurrentFile(appRootPath)));
            return current != null && IsVersion(current.Version) ? current : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool IsVersion(string? text) => text != null && Regex.IsMatch(text, @"^\d{1,5}\.\d{1,5}\.\d{1,5}$", RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <summary>The program of the current version; a path that does not exist when nothing is installed.</summary>
    public static string ExecutableIn(string appRootPath) => ProgramPath(appRootPath, ReadCurrent(appRootPath)?.Version ?? "none");

    public string? InstalledVersion(string appRootPath) => IsInstalled(appRootPath) ? ReadCurrent(appRootPath)?.Version : null;

    public bool IsInstalled(string appRootPath)
    {
        Current? current = ReadCurrent(appRootPath);
        return current != null && Matches(ProgramPath(appRootPath, current.Version), current.Sha256);
    }

    private static bool Matches(string path, string sha256)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        using FileStream stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Installs the published agent if there is none. With one installed, nothing is asked of the network.</summary>
    public async Task EnsureInstalledAsync(string appRootPath, IProgress<DownloadProgress>? progress = null, CancellationToken token = default)
    {
        await _installing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!IsInstalled(appRootPath) && !await InstallLatestAsync(appRootPath, progress, token).ConfigureAwait(false))
            {
                throw new InvalidOperationException("VoxelPort could not be installed: the published version did not start or is not usable.");
            }
        }
        finally
        {
            _installing.Release();
        }
    }

    /// <summary>True when a newer agent was installed. It is used from the next tunnel start.</summary>
    public async Task<bool> CheckForUpdateAsync(string appRootPath, CancellationToken token = default)
    {
        await _installing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await InstallLatestAsync(appRootPath, null, token).ConfigureAwait(false);
        }
        finally
        {
            _installing.Release();
        }
    }

    private async Task<Release> ReadChannelAsync(CancellationToken token)
    {
        byte[] manifest = await _fetch(Channel + "/stable.json", token).ConfigureAwait(false);
        byte[] signature = await _fetch(Channel + "/stable.json.sig", token).ConfigureAwait(false);
        if (!_keys.Any(key => Signed(manifest, signature, key)))
        {
            throw new CryptographicException("The VoxelPort release is not signed by VoxelPort.");
        }

        using JsonDocument document = JsonDocument.Parse(manifest);
        JsonElement root = document.RootElement;
        string version = root.GetProperty("version").GetString() ?? string.Empty;
        string url = root.GetProperty("url").GetString() ?? string.Empty;
        string sha256 = root.GetProperty("sha256").GetString() ?? string.Empty;
        long size = root.GetProperty("size").GetInt64();
        if (root.GetProperty("protocol").GetInt32() != Protocol || !IsVersion(version) ||
            !url.StartsWith("https://", StringComparison.Ordinal) || size <= 0 || size > LargestProgram)
        {
            throw new CryptographicException("The VoxelPort release description is not one this app can use.");
        }

        return new Release(version, url, sha256, size);
    }

    private static bool Signed(byte[] data, byte[] signature, string publicKey)
    {
        using ECDsa key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    private async Task<bool> InstallLatestAsync(string appRootPath, IProgress<DownloadProgress>? progress, CancellationToken token)
    {
        Release release = await ReadChannelAsync(token).ConfigureAwait(false);
        Current? current = ReadCurrent(appRootPath);
        if (current != null)
        {
            // Never go back; the same version only replaces a program that is missing or damaged.
            int order = Version.Parse(release.Version).CompareTo(Version.Parse(current.Version));
            if (order < 0 || (order == 0 && IsInstalled(appRootPath)))
            {
                return false;
            }
        }

        string target = ProgramPath(appRootPath, release.Version);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string staged = Path.Combine(Path.GetDirectoryName(target)!, $"{Guid.NewGuid():N}.download");
        try
        {
            await _download(release.Url, staged, release.Sha256, progress, token).ConfigureAwait(false);
            if (new FileInfo(staged).Length != release.Size || !Matches(staged, release.Sha256))
            {
                throw new CryptographicException("The downloaded VoxelPort program did not match its checksum.");
            }

            File.Move(staged, target, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }

        (int Protocol, string Version)? hello = await _hello(target, token).ConfigureAwait(false);
        if (hello is not (Protocol, var said) || said != release.Version)
        {
            File.Delete(target);
            return false;
        }

        string written = CurrentFile(appRootPath) + ".tmp";
        await File.WriteAllTextAsync(written, JsonSerializer.Serialize(new Current(release.Version, release.Sha256)), token).ConfigureAwait(false);
        File.Move(written, CurrentFile(appRootPath), overwrite: true);
        Tidy(appRootPath, release.Version, current?.Version);
        return true;
    }

    /// <summary>Keeps the current and the previous version; one still running cannot be removed and is left.</summary>
    private static void Tidy(string appRootPath, string current, string? previous)
    {
        foreach (string folder in Directory.GetDirectories(AgentFolder(appRootPath)))
        {
            string name = Path.GetFileName(folder);
            if (name == current || name == previous || !IsVersion(name))
            {
                continue;
            }

            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<(int Protocol, string Version)?> SayHelloAsync(string path, CancellationToken token)
    {
        var info = new ProcessStartInfo(path);
        info.ArgumentList.Add("version");
        (int, string)? hello = null;
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            using var run = new VoxelPortShare(
                info,
                e =>
                {
                    if (e.Event == "hello" && e.Protocol is int protocol && e.Version is string version)
                    {
                        hello = (protocol, version);
                    }
                },
                () => ended.TrySetResult());
            run.Start();
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(15), token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or TimeoutException)
        {
            return null;
        }

        return hello;
    }
}

public enum VoxelPortAccountCommand
{
    Status,
    SignIn,
    SignOut,
}

public sealed record VoxelPortAccountStatus(bool SignedIn, bool Allowed, string? Name, string? Id = null, string? Rank = null);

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
                    status = new VoxelPortAccountStatus(e.SignedIn, e.Allowed, e.Name, e.Id, e.Rank);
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
