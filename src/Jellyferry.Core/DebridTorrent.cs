using System.Collections.Generic;

namespace Jellyferry.Core;

/// <summary>
/// A finished torrent in a debrid account.
/// </summary>
/// <param name="Id">The torrent ID.</param>
/// <param name="Name">The release name.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="Files">The files, if the service lists them along with the torrents.</param>
public sealed record DebridTorrent(string Id, string Name, long Size, IReadOnlyList<DebridFile>? Files = null);
