namespace Jellyferry.Core.Library;

/// <summary>
/// A file as the pages show it.
/// </summary>
/// <param name="Id">The file ID.</param>
/// <param name="Path">The path in its torrent.</param>
/// <param name="TorrentName">The name of its torrent.</param>
/// <param name="Season">The season, or null for a movie or an unknown file.</param>
/// <param name="Episode">The episode, or null for a movie or an unknown file.</param>
public sealed record LibraryFile(string Id, string Path, string TorrentName, int? Season, int? Episode);
