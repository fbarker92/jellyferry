using System;
using Jellyferry.Core.Library;

namespace Jellyferry.Core.Browse;

/// <summary>
/// A release that a user added.
/// </summary>
/// <param name="TorrentId">The torrent ID at the debrid service.</param>
/// <param name="Name">The release name.</param>
/// <param name="Pick">The chosen title.</param>
/// <param name="Added">When it was added.</param>
/// <param name="State">How far it is.</param>
/// <param name="Percent">The progress in percent.</param>
/// <param name="Problem">Why it failed.</param>
/// <param name="IsOurs">Whether Jellyferry added the torrent, rather than finding it in the account.</param>
public sealed record AddedRelease(string TorrentId, string Name, PickedTitle Pick, DateTimeOffset Added, TorrentState State, double Percent, string? Problem, bool IsOurs);
