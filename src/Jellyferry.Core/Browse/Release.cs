using System;

namespace Jellyferry.Core.Browse;

/// <summary>
/// One release that a source offers. The magnet and link stay on the server.
/// </summary>
/// <param name="Name">The release name.</param>
/// <param name="Size">The size in bytes, if known.</param>
/// <param name="Seeders">The number of seeders, if known.</param>
/// <param name="Source">The source's display name.</param>
/// <param name="InfoHash">The torrent's hash in lower case, if known.</param>
/// <param name="Magnet">The magnet link, or null when only <paramref name="Link"/> is known.</param>
/// <param name="Link">Where the source serves the torrent file or a redirect to a magnet link.</param>
public sealed record Release(string Name, long? Size, int? Seeders, string Source, string? InfoHash, string? Magnet, Uri? Link)
{
    /// <summary>
    /// Gets what tells this release from others in later searches.
    /// </summary>
    public string Key => InfoHash ?? Name;
}
