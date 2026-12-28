namespace Jellyferry.Core.Library;

/// <summary>
/// A file of the account with everything that decides which title it belongs to.
/// </summary>
/// <param name="File">The file.</param>
/// <param name="TorrentName">The name of its torrent.</param>
/// <param name="Match">The title, or null if nobody knows it.</param>
/// <param name="IsChosen">Whether a user chose the title of this file, instead of it being read from the name.</param>
/// <param name="Origin">The title before a user corrected it. Null if the title was chosen for this file alone.</param>
/// <param name="Fix">The correction of its title, if one applies.</param>
public sealed record ArrangedFile(DebridFile File, string TorrentName, MediaMatch? Match, bool IsChosen = false, LibraryTitle? Origin = null, TitleFix? Fix = null);
