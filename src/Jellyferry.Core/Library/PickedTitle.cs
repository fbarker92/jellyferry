using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyferry.Core.Library;

/// <summary>
/// The title a user chose for a torrent. It is more reliable than the release name.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Year">The year.</param>
/// <param name="IsShow">Whether it is a show.</param>
/// <param name="Season">The chosen season.</param>
/// <param name="Episode">The chosen episode, or null for a whole season.</param>
public sealed record PickedTitle(string Title, int? Year, bool IsShow, int? Season, int? Episode)
{
    /// <summary>
    /// Corrects the matches of one torrent.
    /// </summary>
    /// <param name="pick">The user's choice, if there is one.</param>
    /// <param name="torrentName">The torrent's name.</param>
    /// <param name="files">The files with the matches read from their names.</param>
    /// <returns>The files with corrected matches.</returns>
    public static IEnumerable<(DebridFile File, MediaMatch? Match)> Apply(PickedTitle? pick, string torrentName, IReadOnlyList<(DebridFile File, MediaMatch? Match)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (pick is null || files.Count == 0)
        {
            return files;
        }

        if (pick.IsShow)
        {
            return files.Select(f => (f.File, f.Match is { IsEpisode: true }
                ? f.Match with { Title = pick.Title, Year = pick.Year }
                : files.Count == 1 && pick.Episode is not null
                    ? new MediaMatch(pick.Title, pick.Year, pick.Season, pick.Episode, null, GetQuality(torrentName, f.Match))
                    : f.Match));
        }

        // In a collection only the names can tell the movies apart.
        return files.Count > 1 ? files : files.Select(f => (f.File, (MediaMatch?)new MediaMatch(pick.Title, pick.Year, null, null, null, GetQuality(torrentName, f.Match))));
    }

    /// <summary>
    /// Gets the description of a version, even if the title could not be read.
    /// </summary>
    /// <param name="torrentName">The torrent's name.</param>
    /// <param name="match">The match of the file.</param>
    /// <returns>The description.</returns>
    internal static string GetQuality(string torrentName, MediaMatch? match) => match?.Quality ?? ReleaseMatcher.MatchName(torrentName)?.Quality ?? string.Empty;
}
