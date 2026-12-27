namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// A version of a title that is in the library.
/// </summary>
/// <param name="Id">Jellyfin's ID for it.</param>
/// <param name="Name">The label.</param>
/// <param name="TorrentId">The torrent it comes from.</param>
public sealed record SourceVersion(string Id, string Name, string? TorrentId);
