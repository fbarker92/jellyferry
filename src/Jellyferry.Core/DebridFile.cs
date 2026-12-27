namespace Jellyferry.Core;

/// <summary>
/// One file in a debrid account.
/// </summary>
/// <param name="Id">The stable file ID used in relay URLs.</param>
/// <param name="Path">The path inside the torrent.</param>
/// <param name="Size">The size in bytes.</param>
public sealed record DebridFile(string Id, string Path, long Size);
