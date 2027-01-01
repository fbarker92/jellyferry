using System;
using System.Collections.Generic;

namespace Jellyferry.Core.Library;

/// <summary>
/// Whose libraries a torrent was added for.
/// </summary>
/// <param name="Users">The users. An empty ID stands for the libraries that are not anybody's own.</param>
/// <param name="WasThere">Whether the torrent was in the account before Jellyferry added it for somebody.</param>
public sealed record TorrentLibraries(IReadOnlyList<Guid> Users, bool WasThere);
