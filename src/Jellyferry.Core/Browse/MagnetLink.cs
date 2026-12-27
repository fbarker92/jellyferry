using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Reads and builds magnet links.
/// </summary>
public static partial class MagnetLink
{
    private const int MaxTrackers = 20;

    /// <summary>
    /// Builds a magnet link.
    /// </summary>
    /// <param name="infoHash">The torrent's hash.</param>
    /// <param name="trackers">The tracker addresses.</param>
    /// <returns>The link.</returns>
    public static string Create(string infoHash, IEnumerable<string> trackers)
        => "magnet:?xt=urn:btih:" + infoHash + string.Concat(trackers.Take(MaxTrackers).Select(t => "&tr=" + Uri.EscapeDataString(t)));

    /// <summary>
    /// Checks and normalises a hash.
    /// </summary>
    /// <param name="text">The hash.</param>
    /// <returns>The hash in lower case, or null if it is not one.</returns>
    public static string? ReadHash(string? text) => text is not null && Hash().IsMatch(text) ? text.ToLowerInvariant() : null;

    /// <summary>
    /// Gets the hash from a magnet link.
    /// </summary>
    /// <param name="magnet">The link.</param>
    /// <returns>The hash, or null if this is not a magnet link for a normal torrent.</returns>
    public static string? FindHash(string? magnet)
        => magnet is not null && Magnet().Match(magnet) is { Success: true } match ? ReadHash(match.Groups[1].Value) : null;

    [GeneratedRegex(@"^(?:[0-9a-f]{40}|[a-z2-7]{32})\z", RegexOptions.IgnoreCase)]
    private static partial Regex Hash();

    [GeneratedRegex(@"^magnet:\?(?:[^#]*&)?xt=urn:btih:([0-9a-z]+)(?:&|\z)", RegexOptions.IgnoreCase)]
    private static partial Regex Magnet();
}
