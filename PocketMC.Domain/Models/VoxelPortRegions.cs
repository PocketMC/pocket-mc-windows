using System.Collections.Generic;
using System.Linq;

namespace PocketMC.Domain.Models;

/// <summary>Where a VoxelPort address can be. Automatic picks the quickest from this computer.</summary>
public static class VoxelPortRegions
{
    public const string Auto = "auto";

    /// <summary>The saved value and the name shown.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Options { get; } = new[]
    {
        new KeyValuePair<string, string>(Auto, "Automatic (fastest)"),
        new KeyValuePair<string, string>("in", "India"),
        new KeyValuePair<string, string>("eu", "Europe"),
        new KeyValuePair<string, string>("la", "Los Angeles"),
    };

    /// <summary>True for a region VoxelPort has, not counting automatic.</summary>
    public static bool IsFixed(string? region) => region != Auto && Options.Any(o => o.Key == region);
}
