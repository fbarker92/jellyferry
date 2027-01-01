using System.Collections.Generic;

namespace Jellyferry.Core;

/// <summary>
/// How far the debrid service is with a torrent.
/// </summary>
/// <param name="State">The state.</param>
/// <param name="Percent">The progress in percent.</param>
/// <param name="Files">All files, whether or not they are selected. Empty if the service does not say.</param>
/// <param name="LibraryId">The ID under which the account lists the finished torrent, if it is another one.</param>
public sealed record TorrentProgress(TorrentState State, double Percent, IReadOnlyList<DebridFile> Files, string? LibraryId = null);
