using System;

namespace Jellyferry.Core;

/// <summary>
/// One file in a debrid account.
/// </summary>
/// <param name="Id">The stable file ID used in relay URLs.</param>
/// <param name="Path">The path inside the torrent.</param>
/// <param name="Size">The size in bytes.</param>
public sealed record DebridFile(string Id, string Path, long Size)
{
    /// <summary>
    /// Gets what copies of the file have in common, also in other torrents and accounts: the exact size and the name.
    /// </summary>
    /// <returns>The key. It is saved with corrections, so it must not change.</returns>
    public string GetCopyKey() => FormattableString.Invariant($"{Size}/{Path[(Path.LastIndexOf('/') + 1)..]}");
}
