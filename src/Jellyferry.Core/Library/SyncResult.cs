using System.Collections.Generic;

namespace Jellyferry.Core.Library;

/// <summary>
/// The outcome of a sync.
/// </summary>
/// <param name="Written">The number of .strm files created or changed.</param>
/// <param name="Removed">The number of .strm files removed.</param>
/// <param name="Total">The number of .strm files in the library now.</param>
/// <param name="UnreadTorrents">The number of torrents whose files could not be read this time.</param>
/// <param name="Unmatched">The video files that could not be matched to a title.</param>
/// <param name="ChangedFolders">The full paths of the movie and show folders that changed.</param>
/// <param name="Hidden">The number of titles that were left out.</param>
public sealed record SyncResult(
    int Written,
    int Removed,
    int Total,
    int UnreadTorrents,
    IReadOnlyList<string> Unmatched,
    IReadOnlyList<string> ChangedFolders,
    int Hidden)
{
    /// <summary>
    /// Gets what went wrong with single accounts. Their titles stayed as they were.
    /// </summary>
    public IReadOnlyList<string> Problems { get; init; } = [];
}
