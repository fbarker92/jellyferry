using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Knows which devices play something from a debrid service.
/// </summary>
/// <param name="sessions">Jellyfin's session manager.</param>
/// <param name="libraryManager">Jellyfin's library manager.</param>
public class RelaySessions(ISessionManager sessions, ILibraryManager libraryManager)
{
    /// <summary>
    /// Lists the sessions that play, with the file that each of them plays.
    /// </summary>
    /// <returns>The sessions.</returns>
    public IReadOnlyList<(SessionInfo Session, string FileId)> List()
        => sessions.Sessions.Where(s => s.NowPlayingItem is not null)
            .Select(s => (Session: s, FileId: FindFile(s)!))
            .Where(s => s.FileId is not null)
            .ToList();

    // The version that plays has its own item. Its ID is that of the media source.
    private string? FindFile(SessionInfo session)
        => (Guid.TryParse(session.PlayState?.MediaSourceId, out var id) ? FindFile(id) : null) ?? FindFile(session.NowPlayingItem.Id);

    private string? FindFile(Guid itemId) => libraryManager.GetItemById(itemId) is Video { IsShortcut: true } video ? RelayController.GetFileId(video.ShortcutPath) : null;
}
