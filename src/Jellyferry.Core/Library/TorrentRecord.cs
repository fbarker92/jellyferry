using System.Collections.Generic;

namespace Jellyferry.Core.Library;

/// <summary>
/// What is remembered about a torrent between syncs.
/// </summary>
/// <param name="Name">The torrent's name.</param>
/// <param name="Files">The playable files, or null if they were never read.</param>
/// <param name="MissedSyncs">How many complete listings in a row did not contain the torrent.</param>
public sealed record TorrentRecord(string Name, IReadOnlyList<DebridFile>? Files, int MissedSyncs);
