using System;
using System.Globalization;
using System.Linq;

namespace Jellyferry.Core;

/// <summary>
/// The stable ID of a Real-Debrid file: <c>rd-{torrent}-{file}</c>.
/// </summary>
public static class FileId
{
    /// <summary>
    /// Builds a file ID.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="fileIndex">The file's number inside the torrent.</param>
    /// <returns>The file ID.</returns>
    public static string Create(string torrentId, int fileIndex)
        => string.Create(CultureInfo.InvariantCulture, $"rd-{torrentId}-{fileIndex}");

    /// <summary>
    /// Splits a file ID.
    /// </summary>
    /// <param name="value">The file ID.</param>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="fileIndex">The file's number inside the torrent.</param>
    /// <returns>Whether the ID was valid.</returns>
    public static bool TryParse(string? value, out string torrentId, out int fileIndex)
    {
        torrentId = string.Empty;
        fileIndex = 0;
        var parts = value?.Split('-');
        if (parts is not ["rd", { Length: > 0 } torrent, var index]
            || !torrent.All(char.IsAsciiLetterOrDigit)
            || !int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out fileIndex))
        {
            return false;
        }

        torrentId = torrent;
        return true;
    }
}
