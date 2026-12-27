namespace Jellyferry.Core;

/// <summary>
/// A finished torrent in a debrid account.
/// </summary>
/// <param name="Id">The provider's torrent ID.</param>
/// <param name="Name">The release name.</param>
/// <param name="Size">The size in bytes.</param>
public sealed record DebridTorrent(string Id, string Name, long Size);
