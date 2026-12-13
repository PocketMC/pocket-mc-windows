using System;
using System.Text.Json.Nodes;

namespace PocketMC.Application.Services.Mods;

/// <summary>
/// Picks the strongest digest a CurseForge file publishes that the download pipeline can verify
/// (SHA-512, then SHA-256, then SHA-1; MD5 is not supported). The returned value feeds
/// <c>DownloaderService</c>, which verifies the bytes and throws on mismatch.
/// </summary>
public static class ModpackFileHash
{
    private static readonly (int Algo, string Type)[] PreferenceOrder =
    [
        (3, "sha512"),
        (2, "sha256"),
        (1, "sha1")
    ];

    /// <summary>
    /// Returns true and the strongest supported digest when <paramref name="fileNode"/> (a
    /// CurseForge file object with a <c>hashes</c> array) exposes a verifiable hash.
    /// </summary>
    public static bool SelectPreferred(JsonNode? fileNode, out string? hash, out string? hashType)
    {
        hash = null;
        hashType = null;

        var hashes = fileNode?["hashes"]?.AsArray();
        if (hashes == null)
        {
            return false;
        }

        foreach ((int algo, string type) in PreferenceOrder)
        {
            foreach (JsonNode? entry in hashes)
            {
                if (entry == null)
                {
                    continue;
                }

                int entryAlgo = entry["algo"]?.GetValue<int>() ?? 0;
                string? value = entry["value"]?.ToString();
                if (entryAlgo == algo && !string.IsNullOrWhiteSpace(value))
                {
                    hash = value.Trim();
                    hashType = type;
                    return true;
                }
            }
        }

        return false;
    }
}
