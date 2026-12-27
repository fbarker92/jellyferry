using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Chooses releases by resolution and seeders.
/// </summary>
public static partial class ReleasePicker
{
    /// <summary>
    /// Puts the releases in the order in which to try them.
    /// </summary>
    /// <param name="releases">The releases.</param>
    /// <param name="resolution">The wanted resolution in lines.</param>
    /// <param name="isExact">Whether only that resolution will do. Otherwise the next lower ones follow, then the higher ones.</param>
    /// <returns>The releases, best first. Cinema recordings and 3D are left out.</returns>
    public static IReadOnlyList<FoundRelease> Rank(IEnumerable<FoundRelease> releases, int resolution, bool isExact)
        => releases
            .Where(r => !Unwanted().IsMatch(r.Name))
            .Where(r => !isExact || r.Resolution == resolution)
            .OrderBy(r => GetDistance(r.Resolution, resolution))
            .ThenByDescending(r => r.Seeders ?? -1)
            .ToList();

    /// <summary>
    /// Tells how far a resolution is from the wanted one.
    /// </summary>
    /// <param name="resolution">The resolution in lines, or 0 if it is not known.</param>
    /// <param name="wanted">The wanted resolution.</param>
    /// <returns>A number that is lower for a better fit.</returns>
    public static int GetDistance(int resolution, int wanted) => resolution switch
    {
        0 => 100_000,
        _ when resolution <= wanted => wanted - resolution,
        _ => 10_000 + resolution - wanted
    };

    /// <summary>
    /// Reads the resolution from a quality description such as "2160p BluRay".
    /// </summary>
    /// <param name="quality">The description.</param>
    /// <returns>The lines, or 0.</returns>
    public static int ReadResolution(string? quality)
        => Lines().Match(quality ?? string.Empty) is { Success: true } match ? int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;

    [GeneratedRegex(@"(?<![a-z0-9])(?:hd-?)?(?:cam(?:-?rip)?|ts|tc|telesync|telecine|3d|h-?sbs|h-?ou)(?![a-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex Unwanted();

    [GeneratedRegex(@"(?<!\d)(\d{3,4})p\b", RegexOptions.IgnoreCase)]
    private static partial Regex Lines();
}
