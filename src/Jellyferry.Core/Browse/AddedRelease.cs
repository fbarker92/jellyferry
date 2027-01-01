using System;
using System.Collections.Generic;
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
/// <param name="Request">What it was added for. Null for releases from before version 0.6.</param>
/// <param name="Preferred">When a user changed to this release. The latest one plays first.</param>
/// <param name="AddedBy">The ID of the user who added it. Null for releases from before version 0.9.</param>
/// <param name="LibraryId">The torrent ID in the library, if the service gave the finished torrent another one.</param>
/// <param name="Libraries">The users whose own libraries it goes to. An empty ID, or null, stands for the libraries that are not anybody's own.</param>
public sealed record AddedRelease(string TorrentId, string Name, PickedTitle Pick, DateTimeOffset Added, TorrentState State, double Percent, string? Problem, bool IsOurs, ReleaseRequest? Request = null, DateTimeOffset? Preferred = null, Guid? AddedBy = null, string? LibraryId = null, IReadOnlyList<Guid>? Libraries = null);
