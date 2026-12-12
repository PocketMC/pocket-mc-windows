using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PocketMC.Infrastructure.Mods;

namespace PocketMC.Infrastructure.Marketplace;

public sealed record DataPackLocalMetadata(
    byte[]? IconBytes,
    int? PackFormat,
    int? MinPackFormat,
    int? MaxPackFormat,
    string? MinecraftVersionRange,
    string? Description,
    long SizeBytes,
    DateTime LastModifiedLocal,
    bool IsArchiveValid,
    bool HasRootPackMcmeta,
    bool HasNestedPackMcmeta,
    bool HasDataDirectory,
    bool HasAssetsDirectory);

public sealed record DataPackCompatibilityResult(
    bool IsIncompatible,
    string? BadgeLabel,
    string? Reason);

public sealed record DataPackInnerIdentity(
    string? PackId,
    string? BundledModId,
    string? BundledDisplayName,
    IReadOnlyList<string> Namespaces,
    IReadOnlyList<string> RequiredDependencies,
    IReadOnlyList<string> OptionalDependencies);

/// <summary>
/// Safely reads <c>pack.png</c>, <c>pack.mcmeta</c> (<c>pack_format</c>, <c>supported_formats</c>,
/// <c>min_format</c>/<c>max_format</c>), and structure from a data pack archive or directory.
/// </summary>
public static class DataPackMetadataReader
{
    private const int MaxIconBytes = 2 * 1024 * 1024;
    private const int MaxMcMetaBytes = 64 * 1024;

    public static DataPackLocalMetadata Read(string path, bool isFolder)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Empty(isArchiveValid: false);
        }

        try
        {
            return isFolder ? ReadFromDirectory(path) : ReadFromZip(path);
        }
        catch
        {
            return Empty(isArchiveValid: false);
        }
    }

    public static int? GetDataPackFormatForMinecraftVersion(string? mcVersion)
    {
        if (string.IsNullOrWhiteSpace(mcVersion) || mcVersion == "*")
        {
            return null;
        }

        string trimmed = mcVersion.Trim().TrimStart('v', 'V');
        int dashIdx = trimmed.IndexOf('-');
        if (dashIdx > 0) trimmed = trimmed[..dashIdx];
        int spaceIdx = trimmed.IndexOf(' ');
        if (spaceIdx > 0) trimmed = trimmed[..spaceIdx];

        string[] parts = trimmed.Split('.');
        if (parts.Length < 2 || !int.TryParse(parts[0], out int major) || !int.TryParse(parts[1], out int minor))
        {
            return null;
        }

        int patch = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;

        if (major != 1)
        {
            return null;
        }

        return (minor, patch) switch
        {
            (13, _) or (14, _) => 4,
            (15, _) => 5,
            (16, <= 1) => 5,
            (16, >= 2) => 6,
            (17, _) => 7,
            (18, <= 1) => 8,
            (18, 2) => 9,
            (19, <= 3) => 10,
            (19, >= 4) => 12,
            (20, <= 1) => 15,
            (20, 2) => 18,
            (20, 3 or 4) => 26,
            (20, >= 5) => 41,
            (21, <= 1) => 48,
            (21, 2 or 3) => 57,
            (21, 4) => 61,
            (21, 5) => 71,
            (21, 6) => 80,
            (21, 7 or 8) => 81,
            (21, 9 or 10) => 88,
            (21, 11) => 94,
            _ => null
        };
    }

    public static string? FormatPackFormatToMinecraftRange(int? packFormat) => packFormat switch
    {
        4 => "1.13–1.14.4",
        5 => "1.15–1.16.1",
        6 => "1.16.2–1.16.5",
        7 => "1.17–1.17.1",
        8 => "1.18–1.18.1",
        9 => "1.18.2",
        10 => "1.19–1.19.3",
        12 => "1.19.4",
        15 => "1.20–1.20.1",
        18 => "1.20.2",
        26 => "1.20.3–1.20.4",
        41 => "1.20.5–1.20.6",
        48 => "1.21–1.21.1",
        57 => "1.21.2–1.21.3",
        61 => "1.21.4",
        71 => "1.21.5",
        80 => "1.21.6",
        81 => "1.21.7–1.21.8",
        88 => "1.21.9–1.21.10",
        94 => "1.21.11",
        _ => null
    };

    public static DataPackCompatibilityResult CheckCompatibility(DataPackLocalMetadata meta, string? serverMinecraftVersion)
    {
        if (!meta.IsArchiveValid)
        {
            return new DataPackCompatibilityResult(
                true,
                "Corrupt Archive",
                "Corrupt or unreadable data pack .zip archive.");
        }

        if (!meta.HasRootPackMcmeta)
        {
            if (meta.HasNestedPackMcmeta)
            {
                return new DataPackCompatibilityResult(
                    true,
                    "Nested Folder",
                    "pack.mcmeta is inside a subfolder instead of the archive root, so Minecraft will not load this data pack.");
            }

            if (meta.HasAssetsDirectory && !meta.HasDataDirectory)
            {
                return new DataPackCompatibilityResult(
                    true,
                    "Resource Pack",
                    "This archive contains assets/ (a resource pack) rather than a data pack.");
            }

            return new DataPackCompatibilityResult(
                true,
                "Missing pack.mcmeta",
                "No valid pack.mcmeta was found at the root of this data pack.");
        }

        int? expectedFormat = GetDataPackFormatForMinecraftVersion(serverMinecraftVersion);
        if (expectedFormat.HasValue && meta.MinPackFormat.HasValue && meta.MaxPackFormat.HasValue)
        {
            if (expectedFormat.Value < meta.MinPackFormat.Value)
            {
                string targetRange = FormatMinecraftRange(meta.MinPackFormat, meta.MaxPackFormat) ?? $"format {meta.MinPackFormat.Value}";
                return new DataPackCompatibilityResult(
                    true,
                    "Version Incompatible",
                    $"Targets Minecraft {targetRange} (format {meta.MinPackFormat.Value}+), but this server is running {serverMinecraftVersion} (format {expectedFormat.Value}).");
            }

            if (expectedFormat.Value > meta.MaxPackFormat.Value)
            {
                string targetRange = FormatMinecraftRange(meta.MinPackFormat, meta.MaxPackFormat) ?? $"format {meta.MaxPackFormat.Value}";
                return new DataPackCompatibilityResult(
                    true,
                    "Version Incompatible",
                    $"Made for Minecraft {targetRange} (up to format {meta.MaxPackFormat.Value}), which may be outdated for {serverMinecraftVersion} (format {expectedFormat.Value}).");
            }
        }

        return new DataPackCompatibilityResult(false, null, null);
    }

    private static readonly HashSet<string> SharedLibraryNamespaces = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "c", "forge", "neoforge", "fabric", "quilt", "smithed", "global", "tags"
    };

    /// <summary>
    /// Reads non-filename identity signals (pack.mcmeta "id", custom data namespaces, bundled loader mod IDs)
    /// and any declared dependencies from a data pack archive or folder.
    /// </summary>
    public static DataPackInnerIdentity ReadInnerIdentity(string path, bool isFolder)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return EmptyIdentity;
        }

        try
        {
            string? packId = null;
            var namespaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reqDeps = new List<string>();
            var optDeps = new List<string>();
            bool hasBundledModMetadata = false;

            if (isFolder)
            {
                if (!Directory.Exists(path)) return EmptyIdentity;

                string mcmetaPath = Path.Combine(path, "pack.mcmeta");
                if (File.Exists(mcmetaPath) && new FileInfo(mcmetaPath).Length <= MaxMcMetaBytes)
                {
                    ReadIdentityFromMcMeta(File.ReadAllText(mcmetaPath), out packId, reqDeps, optDeps);
                }

                string dataPath = Path.Combine(path, "data");
                if (Directory.Exists(dataPath))
                {
                    foreach (string dir in Directory.EnumerateDirectories(dataPath))
                    {
                        AddCustomNamespace(namespaces, Path.GetFileName(dir));
                    }
                }
            }
            else
            {
                if (!File.Exists(path)) return EmptyIdentity;

                using var archive = ZipFile.OpenRead(path);
                foreach (var entry in archive.Entries)
                {
                    string fullName = entry.FullName.TrimStart('/', '\\').Replace('\\', '/');
                    if (fullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
                    {
                        string remainder = fullName["data/".Length..];
                        int slashIdx = remainder.IndexOf('/');
                        if (slashIdx > 0)
                        {
                            AddCustomNamespace(namespaces, remainder[..slashIdx]);
                        }
                    }

                    if (fullName.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase) &&
                        entry.Length > 0 && entry.Length <= MaxMcMetaBytes)
                    {
                        byte[]? bytes = ReadCappedBytes(entry, MaxMcMetaBytes);
                        if (bytes != null)
                        {
                            ReadIdentityFromMcMeta(Encoding.UTF8.GetString(bytes), out packId, reqDeps, optDeps);
                        }
                    }
                    else if (fullName.Equals("fabric.mod.json", StringComparison.OrdinalIgnoreCase) ||
                             fullName.Equals("quilt.mod.json", StringComparison.OrdinalIgnoreCase) ||
                             fullName.Equals("META-INF/mods.toml", StringComparison.OrdinalIgnoreCase) ||
                             fullName.Equals("META-INF/neoforge.mods.toml", StringComparison.OrdinalIgnoreCase) ||
                             fullName.Equals("mcmod.info", StringComparison.OrdinalIgnoreCase))
                    {
                        hasBundledModMetadata = true;
                    }
                }
            }

            string? bundledModId = null;
            string? bundledDisplayName = null;
            if (hasBundledModMetadata && !isFolder)
            {
                var modMeta = JavaModMetadataService.ScanJar(path);
                if (!modMeta.IsCorrupt)
                {
                    bundledModId = string.IsNullOrWhiteSpace(modMeta.ModId) ? null : modMeta.ModId.Trim();
                    bundledDisplayName = string.IsNullOrWhiteSpace(modMeta.DisplayName) ? null : modMeta.DisplayName.Trim();
                    AddDistinct(reqDeps, modMeta.RequiredDependencies);
                    AddDistinct(optDeps, modMeta.OptionalDependencies);
                }
            }

            return new DataPackInnerIdentity(
                packId,
                bundledModId,
                bundledDisplayName,
                namespaces.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                reqDeps,
                optDeps);
        }
        catch
        {
            return EmptyIdentity;
        }
    }

    public static bool AreSamePackIdentity(DataPackInnerIdentity candidate, DataPackInnerIdentity installed, out string matchReason)
    {
        if (!string.IsNullOrWhiteSpace(candidate.PackId) &&
            !string.IsNullOrWhiteSpace(installed.PackId) &&
            candidate.PackId.Equals(installed.PackId, StringComparison.OrdinalIgnoreCase))
        {
            matchReason = $"same pack ID '{installed.PackId}'";
            return true;
        }

        if (!string.IsNullOrWhiteSpace(candidate.BundledModId) &&
            !string.IsNullOrWhiteSpace(installed.BundledModId) &&
            candidate.BundledModId.Equals(installed.BundledModId, StringComparison.OrdinalIgnoreCase))
        {
            matchReason = $"same bundled mod ID '{installed.BundledModId}'";
            return true;
        }

        if (candidate.Namespaces.Count > 0 && installed.Namespaces.Count > 0 &&
            candidate.Namespaces.Count == installed.Namespaces.Count &&
            candidate.Namespaces.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(installed.Namespaces))
        {
            matchReason = $"same data namespace ({string.Join(", ", installed.Namespaces)})";
            return true;
        }

        matchReason = string.Empty;
        return false;
    }

    private static DataPackInnerIdentity EmptyIdentity =>
        new(null, null, null, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

    private static void AddCustomNamespace(HashSet<string> target, string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns)) return;
        string trimmed = ns.Trim();
        if (!SharedLibraryNamespaces.Contains(trimmed))
        {
            target.Add(trimmed);
        }
    }

    private static void AddDistinct(List<string> target, IEnumerable<string> items)
    {
        foreach (string item in items)
        {
            if (string.IsNullOrWhiteSpace(item)) continue;
            string trimmed = item.Trim();
            if (!target.Any(t => t.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                target.Add(trimmed);
            }
        }
    }

    private static void ReadIdentityFromMcMeta(string json, out string? packId, List<string> reqDeps, List<string> optDeps)
    {
        packId = null;
        try
        {
            json = json.TrimStart('\uFEFF');
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;

            if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            {
                string? val = idEl.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(val)) packId = val;
            }

            if (doc.RootElement.TryGetProperty("dependencies", out var depsEl))
            {
                ExtractMcMetaDependencyList(depsEl, reqDeps, optDeps);
            }
        }
        catch
        {
            // Ignore malformed JSON during best-effort identity inspection.
        }
    }

    private static void ExtractMcMetaDependencyList(JsonElement depsEl, List<string> reqDeps, List<string> optDeps)
    {
        if (depsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in depsEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    AddDistinct(reqDeps, new[] { item.GetString() ?? "" });
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    string? id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : null;
                    bool optional = item.TryGetProperty("optional", out var optEl) && optEl.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        AddDistinct(optional ? optDeps : reqDeps, new[] { id });
                    }
                }
            }
        }
        else if (depsEl.ValueKind == JsonValueKind.Object)
        {
            if (depsEl.TryGetProperty("required", out var reqEl)) ExtractMcMetaDependencyList(reqEl, reqDeps, optDeps);
            if (depsEl.TryGetProperty("optional", out var optEl) && optEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in optEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                        AddDistinct(optDeps, new[] { item.GetString() ?? "" });
                }
            }
        }
    }

    private static DataPackLocalMetadata Empty(bool isArchiveValid) =>
        new(null, null, null, null, null, null, 0, DateTime.MinValue, isArchiveValid, false, false, false, false);

    private static DataPackLocalMetadata ReadFromDirectory(string dirPath)
    {
        if (!Directory.Exists(dirPath))
        {
            return Empty(isArchiveValid: false);
        }

        var di = new DirectoryInfo(dirPath);
        long size = 0;
        try
        {
            size = di.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch
        {
            // Ignore unreadable nested entries during size calculation.
        }

        byte[]? iconBytes = null;
        string iconPath = Path.Combine(dirPath, "pack.png");
        if (File.Exists(iconPath))
        {
            var fi = new FileInfo(iconPath);
            if (fi.Length > 0 && fi.Length <= MaxIconBytes)
            {
                iconBytes = File.ReadAllBytes(iconPath);
            }
        }

        ParsedMcMeta parsed = default;
        string mcmetaPath = Path.Combine(dirPath, "pack.mcmeta");
        bool hasRootMcmeta = false;
        if (File.Exists(mcmetaPath))
        {
            var fi = new FileInfo(mcmetaPath);
            if (fi.Length > 0 && fi.Length <= MaxMcMetaBytes)
            {
                parsed = ParseMcMeta(File.ReadAllText(mcmetaPath));
                hasRootMcmeta = parsed.HasPackObject;
            }
        }

        bool hasData = Directory.Exists(Path.Combine(dirPath, "data"));
        bool hasAssets = Directory.Exists(Path.Combine(dirPath, "assets"));
        bool hasNestedMcmeta = false;
        if (!hasRootMcmeta)
        {
            try
            {
                hasNestedMcmeta = Directory.EnumerateFiles(dirPath, "pack.mcmeta", SearchOption.AllDirectories).Any();
            }
            catch
            {
                // Ignore enumeration errors.
            }
        }

        return new DataPackLocalMetadata(
            iconBytes,
            parsed.PackFormat,
            parsed.MinFormat,
            parsed.MaxFormat,
            FormatMinecraftRange(parsed.MinFormat, parsed.MaxFormat),
            parsed.Description,
            size,
            di.LastWriteTime,
            IsArchiveValid: true,
            HasRootPackMcmeta: hasRootMcmeta,
            HasNestedPackMcmeta: hasNestedMcmeta,
            HasDataDirectory: hasData,
            HasAssetsDirectory: hasAssets);
    }

    private static DataPackLocalMetadata ReadFromZip(string zipPath)
    {
        if (!File.Exists(zipPath))
        {
            return Empty(isArchiveValid: false);
        }

        var fi = new FileInfo(zipPath);
        byte[]? iconBytes = null;
        ParsedMcMeta parsed = default;
        bool isArchiveValid = false;
        bool hasRootMcmeta = false;
        bool hasNestedMcmeta = false;
        bool hasData = false;
        bool hasAssets = false;

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
            isArchiveValid = true;
            foreach (var entry in archive.Entries)
            {
                string fullName = entry.FullName.TrimStart('/', '\\').Replace('\\', '/');
                if (fullName.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
                {
                    hasData = true;
                }
                else if (fullName.StartsWith("assets/", StringComparison.OrdinalIgnoreCase))
                {
                    hasAssets = true;
                }

                if (fullName.Equals("pack.png", StringComparison.OrdinalIgnoreCase) &&
                    entry.Length > 0 && entry.Length <= MaxIconBytes)
                {
                    iconBytes = ReadCappedBytes(entry, MaxIconBytes);
                }
                else if (fullName.Equals("pack.mcmeta", StringComparison.OrdinalIgnoreCase) &&
                         entry.Length > 0 && entry.Length <= MaxMcMetaBytes)
                {
                    byte[]? metaBytes = ReadCappedBytes(entry, MaxMcMetaBytes);
                    if (metaBytes != null)
                    {
                        parsed = ParseMcMeta(Encoding.UTF8.GetString(metaBytes));
                        hasRootMcmeta = parsed.HasPackObject;
                    }
                }
                else if (fullName.EndsWith("/pack.mcmeta", StringComparison.OrdinalIgnoreCase))
                {
                    hasNestedMcmeta = true;
                }
            }
        }
        catch
        {
            // Keep file size and timestamp even if the archive cannot be opened.
        }

        return new DataPackLocalMetadata(
            iconBytes,
            parsed.PackFormat,
            parsed.MinFormat,
            parsed.MaxFormat,
            FormatMinecraftRange(parsed.MinFormat, parsed.MaxFormat),
            parsed.Description,
            fi.Length,
            fi.LastWriteTime,
            isArchiveValid,
            hasRootMcmeta,
            hasNestedMcmeta,
            hasData,
            hasAssets);
    }

    private static string? FormatMinecraftRange(int? minFormat, int? maxFormat)
    {
        if (!minFormat.HasValue && !maxFormat.HasValue)
        {
            return null;
        }

        int low = minFormat ?? maxFormat!.Value;
        int high = maxFormat ?? minFormat!.Value;
        string? lowLabel = FormatPackFormatToMinecraftRange(low);
        if (low == high)
        {
            return lowLabel;
        }

        string? highLabel = FormatPackFormatToMinecraftRange(high);
        if (lowLabel == null || highLabel == null)
        {
            return lowLabel ?? highLabel;
        }

        string startVer = lowLabel.Split('–')[0];
        string[] highParts = highLabel.Split('–');
        string endVer = highParts[^1];
        return startVer == endVer ? startVer : $"{startVer}–{endVer}";
    }

    private static byte[]? ReadCappedBytes(ZipArchiveEntry entry, int maxBytes)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                return null;
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private readonly record struct ParsedMcMeta(
        bool HasPackObject,
        int? PackFormat,
        int? MinFormat,
        int? MaxFormat,
        string? Description);

    private static ParsedMcMeta ParseMcMeta(string json)
    {
        try
        {
            json = json.TrimStart('\uFEFF');
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!doc.RootElement.TryGetProperty("pack", out var packEl) || packEl.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            int? packFormat = TryReadFormatMajor(packEl, "pack_format");
            int? minBound = TryReadFormatMajor(packEl, "min_format");
            int? maxBound = TryReadFormatMajor(packEl, "max_format");

            (int? supMin, int? supMax) = TryReadFormatsValue(packEl, "supported_formats");

            int? minFormat = CombineMin(packFormat, CombineMin(minBound, supMin));
            int? maxFormat = CombineMax(packFormat, CombineMax(maxBound, supMax));

            if (doc.RootElement.TryGetProperty("overlays", out var overlaysEl) &&
                overlaysEl.ValueKind == JsonValueKind.Object &&
                overlaysEl.TryGetProperty("entries", out var entriesEl) &&
                entriesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var entryEl in entriesEl.EnumerateArray())
                {
                    if (entryEl.ValueKind != JsonValueKind.Object) continue;
                    (int? ovMin, int? ovMax) = TryReadFormatsValue(entryEl, "formats");
                    int? ovMinBound = TryReadFormatMajor(entryEl, "min_format");
                    int? ovMaxBound = TryReadFormatMajor(entryEl, "max_format");
                    minFormat = CombineMin(minFormat, CombineMin(ovMin, ovMinBound));
                    maxFormat = CombineMax(maxFormat, CombineMax(ovMax, ovMaxBound));
                }
            }

            int? effectivePrimary = packFormat ?? minBound ?? supMin;

            string? description = packEl.TryGetProperty("description", out var descEl)
                ? ExtractDescriptionText(descEl)
                : null;

            return new ParsedMcMeta(true, effectivePrimary, minFormat, maxFormat, description);
        }
        catch
        {
            return default;
        }
    }

    private static int? TryReadFormatMajor(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int num))
        {
            return num;
        }

        if (el.ValueKind == JsonValueKind.Array && el.GetArrayLength() > 0 && el[0].TryGetInt32(out int first))
        {
            return first;
        }

        return null;
    }

    private static (int? Min, int? Max) TryReadFormatsValue(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var el))
        {
            return (null, null);
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int single))
        {
            return (single, single);
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            int? min = null;
            int? max = null;
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int val))
                {
                    min = min.HasValue ? Math.Min(min.Value, val) : val;
                    max = max.HasValue ? Math.Max(max.Value, val) : val;
                }
            }
            return (min, max);
        }

        if (el.ValueKind == JsonValueKind.Object)
        {
            int? minInc = el.TryGetProperty("min_inclusive", out var minEl) && minEl.TryGetInt32(out int mi) ? mi : null;
            int? maxInc = el.TryGetProperty("max_inclusive", out var maxEl) && maxEl.TryGetInt32(out int ma) ? ma : null;
            return (minInc ?? maxInc, maxInc ?? minInc);
        }

        return (null, null);
    }

    private static int? CombineMin(int? a, int? b) => (a, b) switch
    {
        (int x, int y) => Math.Min(x, y),
        (int x, null) => x,
        (null, int y) => y,
        _ => null
    };

    private static int? CombineMax(int? a, int? b) => (a, b) switch
    {
        (int x, int y) => Math.Max(x, y),
        (int x, null) => x,
        (null, int y) => y,
        _ => null
    };

    private static string? ExtractDescriptionText(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                return el.GetString();
            case JsonValueKind.Object:
                {
                    var sb = new StringBuilder();
                    if (el.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(textEl.GetString());
                    }
                    if (el.TryGetProperty("extra", out var extraEl) && extraEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var child in extraEl.EnumerateArray())
                        {
                            string? childText = ExtractDescriptionText(child);
                            if (!string.IsNullOrEmpty(childText)) sb.Append(childText);
                        }
                    }
                    return sb.Length > 0 ? sb.ToString() : null;
                }
            case JsonValueKind.Array:
                {
                    var sb = new StringBuilder();
                    foreach (var child in el.EnumerateArray())
                    {
                        string? childText = ExtractDescriptionText(child);
                        if (!string.IsNullOrEmpty(childText)) sb.Append(childText);
                    }
                    return sb.Length > 0 ? sb.ToString() : null;
                }
            default:
                return null;
        }
    }
}
