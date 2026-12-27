namespace Jellyferry.Core;

/// <summary>
/// How far the debrid service is with a torrent.
/// </summary>
public enum TorrentState
{
    /// <summary>The service is reading or fetching it.</summary>
    Working,

    /// <summary>The service needs to know which files to fetch.</summary>
    WaitingForSelection,

    /// <summary>It can be played.</summary>
    Ready,

    /// <summary>It will not finish.</summary>
    Failed
}
