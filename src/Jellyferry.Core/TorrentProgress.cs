using System.Collections.Generic;

namespace Jellyferry.Core;

/// <summary>
/// How far the debrid service is with a torrent.
/// </summary>
/// <param name="State">The state.</param>
/// <param name="Percent">The progress in percent.</param>
/// <param name="Files">All files, whether or not they are selected.</param>
public sealed record TorrentProgress(TorrentState State, double Percent, IReadOnlyList<DebridFile> Files);
