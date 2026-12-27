using System.IO;
using System.Text;

namespace PocketMC.Infrastructure.Instances.Updates;

/// <summary>Recognizes a single local Forge/NeoForge installation without changing the server or metadata.
/// Multiple installed argument-file candidates are deliberately ambiguous.</summary>
public static class InstalledLoaderVersionDetector
{
    public static string? TryDetect(string serverDirectory, string serverType, string minecraftVersion)
    {
        bool forge = string.Equals(serverType, "Forge", StringComparison.OrdinalIgnoreCase);
        bool neoForge = string.Equals(serverType, "NeoForge", StringComparison.OrdinalIgnoreCase);
        if ((!forge && !neoForge) || string.IsNullOrWhiteSpace(serverDirectory) ||
            string.IsNullOrWhiteSpace(minecraftVersion))
            return null;

        try
        {
            // Do not scan worlds, mods, backups, or downloaded installers. Only the
            // canonical loader-library layout with a generated launch argument file is evidence.
            string root = Path.Combine(serverDirectory, "libraries", "net",
                forge ? "minecraftforge" : "neoforged", forge ? "forge" : "neoforge");
            if (!Directory.Exists(root)) return null;

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = false
            };
            string? candidate = null;
            int inspected = 0;
            foreach (string directory in Directory.EnumerateDirectories(root, "*", options))
            {
                if (++inspected > 256) return null;
                var arguments = new FileInfo(Path.Combine(directory, "win_args.txt"));
                if (!arguments.Exists || arguments.Length <= 0) continue;
                if (candidate != null) return null;
                candidate = directory;
            }
            if (candidate == null) return null;

            string version = Path.GetFileName(candidate);
            if (forge)
            {
                string prefix = minecraftVersion.Trim() + "-";
                if (!version.StartsWith(prefix, StringComparison.Ordinal)) return null;
                version = version[prefix.Length..];
            }
            else
            {
                // NeoForge library version names do not encode Minecraft's version.
                // Require an explicitly matching Minecraft version in the generated args.
                var file = new FileInfo(Path.Combine(candidate, "win_args.txt"));
                if (file.Length > 64 * 1024) return null;
                using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length <= 0 || stream.Length > 64 * 1024) return null;
                byte[] bytes = new byte[(int)stream.Length];
                stream.ReadExactly(bytes);
                string[] tokens = Encoding.UTF8.GetString(bytes).Split((char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries);
                int mcFlag = Array.IndexOf(tokens, "--fml.mcVersion");
                if (mcFlag < 0 || mcFlag + 1 >= tokens.Length ||
                    !string.Equals(tokens[mcFlag + 1].Trim('"'), minecraftVersion.Trim(), StringComparison.Ordinal))
                    return null;
            }

            // Treat malformed or placeholder directory names as undetected.
            return version.Length is > 0 and <= 80 && char.IsAsciiDigit(version[0]) &&
                version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+')
                ? version : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
