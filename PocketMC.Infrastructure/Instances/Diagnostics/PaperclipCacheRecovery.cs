using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using PocketMC.Application.Services.Instances;
using PocketMC.Domain.Models;

namespace PocketMC.Infrastructure.Instances.Diagnostics;

/// <summary>
/// Repairs only the per-instance original Mojang jar described by Paperclip's
/// embedded META-INF/download-context. Paperclip itself downloads and verifies
/// the replacement, so we never substitute an unverified download.
/// </summary>
internal static class PaperclipCacheRecovery
{
    private static readonly Regex FileName = new(@"\Amojang_[a-zA-Z0-9][a-zA-Z0-9._-]*\.jar\z", RegexOptions.CultureInvariant);
    private static readonly Regex Failure = new(@"\A(?:Exception in thread ""main"" )?java\.lang\.IllegalStateException: Hash check failed for downloaded file (mojang_[a-zA-Z0-9][a-zA-Z0-9._-]*\.jar)\z", RegexOptions.CultureInvariant);

    internal static string? FindFailedFile(ServerCrashContext context)
    {
        if (context.IntentionalStop || context.StateBeforeExit != ServerState.Starting ||
            !(string.Equals(context.ServerType, "Paper", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(context.ServerType, "Purpur", StringComparison.OrdinalIgnoreCase)))
            return null;

        var files = (context.OutputBufferLines ?? Array.Empty<string>()).Select(line => Failure.Match(line.Trim()))
            .Where(match => match.Success).Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return files.Length == 1 ? files[0] : null;
    }

    internal static bool ShouldAttempt(CrashAnalysisResult? previousCrash, bool previousAttempted) =>
        previousCrash?.Category == CrashCategory.PaperclipCacheIntegrity &&
        previousCrash.PaperclipCacheFile != null && !previousAttempted;

    // Called while ServerProcess.StartAsync holds the instance coordinator's
    // exclusive requiresStopped lease. The callback is an additional fail-closed check.
    internal static string RepairWhileStopped(string instanceDir, string launchJar, string fileName, Func<bool> isStopped)
    {
        if (!isStopped() || !FileName.IsMatch(fileName))
            return "Paperclip cache recovery skipped: server is not stopped or the reported file is unsafe.";

        try
        {
            string root = Path.GetFullPath(instanceDir);
            if (HasReparseAncestor(root) || Path.GetFileName(launchJar) != launchJar ||
                !launchJar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                return "Paperclip cache recovery skipped: unsupported instance or launcher path.";

            string launcher = Path.Combine(root, launchJar);
            string cache = Path.Combine(root, "cache");
            string artifact = Path.Combine(cache, fileName);
            if (!Directory.Exists(cache) || !File.Exists(artifact))
                return "Paperclip cache file is absent; Paperclip will download it on startup.";
            if (HasReparseAncestor(cache) || IsReparse(artifact) || IsReparse(launcher))
                return "Paperclip cache recovery skipped: linked cache or launcher path.";

            // The filename and expected SHA-256 must agree with the actual launched
            // wrapper; the log alone cannot authorize deleting an arbitrary file.
            using var zip = ZipFile.OpenRead(launcher);
            var entries = zip.Entries.Where(entry => entry.FullName == "META-INF/download-context").ToArray();
            if (entries.Length != 1 || entries[0].Length > 4096)
                return "Paperclip cache recovery skipped: launcher download metadata is unavailable.";
            using var reader = new StreamReader(entries[0].Open());
            string[] fields = reader.ReadToEnd().TrimEnd('\r', '\n').Split('\t');
            if (fields.Length != 3 || fields[2] != fileName || fields[0].Length != 64 ||
                !Uri.TryCreate(fields[1], UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                return "Paperclip cache recovery skipped: launcher download metadata does not match.";
            byte[] expected = Convert.FromHexString(fields[0]);

            long length;
            byte[] actual;
            using (var stream = new FileStream(artifact, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                length = stream.Length;
                actual = SHA256.HashData(stream);
            }
            if (CryptographicOperations.FixedTimeEquals(actual, expected))
                return "Paperclip cache SHA-256 is valid; no file was removed.";

            if (!isStopped() || HasReparseAncestor(cache) || IsReparse(artifact))
                return "Paperclip cache recovery skipped: cache or server state changed.";

            File.Delete(artifact);
            return $"Removed only the SHA-256 mismatched Paperclip cache file ({length} bytes); Paperclip will download and verify its replacement.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            return "Paperclip cache recovery could not safely remove the file; inspect the cache and network connection before retrying.";
        }
    }

    private static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool HasReparseAncestor(string path)
    {
        for (DirectoryInfo? dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (IsReparse(dir.FullName)) return true;
        return false;
    }
}
