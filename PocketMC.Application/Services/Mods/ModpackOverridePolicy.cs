using System.IO;
using PocketMC.Domain.Security;

using PocketMC.Domain.Models;

namespace PocketMC.Application.Services.Mods;

public sealed class ModpackOverrideExtractionResult
{
    public int ExtractedOverrideCount { get; set; }
    public int SkippedOverrideCount => SkippedOverrides.Count;
    public List<ModpackSkippedOverride> SkippedOverrides { get; } = new();
}

public sealed record ModpackSkippedOverride(string Path, string Reason);

public static class ModpackOverridePolicy
{
    // Modpack overrides may replace instance files (including server.properties, ops.json,
    // executables, etc.) — this is intentional per user request. The only protection that
    // remains is that an override path must not escape the instance folder (no traversal,
    // no rooted paths). The former allow/block root, file-name and extension lists were
    // unused and have been removed so they don't mislead future maintainers into thinking
    // those filters are active.
    public static bool TryValidate(string relativePath, out string normalizedPath, out string reason)
    {
        normalizedPath = NormalizePath(relativePath);
        reason = "";

        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            reason = "Override path is empty.";
            return false;
        }

        // We MUST retain path traversal checks to prevent malicious modpacks from escaping the instance folder.
        if (PathSafety.ContainsTraversal(normalizedPath) || Path.IsPathRooted(normalizedPath))
        {
            reason = "Override path contains path traversal.";
            return false;
        }

        return true;
    }

    private static string NormalizePath(string path)
    {
        return path.Replace('\\', '/').TrimStart('/');
    }
}
