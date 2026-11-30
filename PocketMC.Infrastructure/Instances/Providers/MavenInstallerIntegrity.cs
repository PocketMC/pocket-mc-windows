using System.Net.Http;
using System.Text;

namespace PocketMC.Infrastructure.Instances.Providers;

/// <summary>
/// Resolves first-party published SHA-1 digests for Forge / NeoForge installer jars so a
/// downloaded installer can be verified before it is executed. Maven artifacts publish a
/// <c>&lt;artifact&gt;.sha1</c> sidecar; fetching it from the origin host (never the user's
/// third-party mirror) gives an authoritative digest. A null result means the digest is
/// unavailable and the caller MUST fail closed rather than run an unpinned installer.
/// </summary>
public static class MavenInstallerIntegrity
{
    /// <summary>
    /// Returns the lowercase hex SHA-1 digest for <paramref name="installerUrl"/>, or null when
    /// the sidecar is missing, the response fails, or the content is not a 40-char hex digest.
    /// </summary>
    public static async Task<string?> ResolveInstallerSha1Async(
        HttpClient http,
        string installerUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(installerUrl))
        {
            return null;
        }

        string sidecarUrl = installerUrl + ".sha1";
        try
        {
            using HttpResponseMessage response = await http
                .GetAsync(sidecarUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string raw = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return NormalizeSha1(raw);
        }
        catch
        {
            // Network errors / malformed bodies: treat as "no digest available".
            return null;
        }
    }

    /// <summary>Trims and validates a SHA-1 hex digest; returns lowercase or null.</summary>
    public static string? NormalizeSha1(string? raw)
    {
        string? digest = raw?.Trim();
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        // Drop any trailing whitespace/newline already handled by Trim; maven sidecars are
        // a bare hex string. Validate strictly.
        if (digest.Length != 40)
        {
            return null;
        }

        foreach (char c in digest)
        {
            bool isHex = (c is >= '0' and <= '9') || (c is >= 'a' and <= 'f') || (c is >= 'A' and <= 'F');
            if (!isHex)
            {
                return null;
            }
        }

        return digest.ToLowerInvariant();
    }
}
