using System;
using System.Collections.Generic;
using System.Linq;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Puts the version that should play first. Clients play the first one unless the viewer picks another.
/// </summary>
public static class VersionOrder
{
    /// <summary>
    /// Sorts the versions of one title.
    /// </summary>
    /// <param name="sources">The versions, with their relay URLs.</param>
    /// <param name="resolution">The wanted resolution in lines.</param>
    /// <param name="getPreferred">Finds when a user changed to a torrent.</param>
    /// <returns>The sorted versions. If one of them is an ordinary file, the order stays as it is.</returns>
    public static IReadOnlyList<MediaSourceInfo> Sort(IReadOnlyList<MediaSourceInfo> sources, int resolution, Func<string, DateTimeOffset?> getPreferred)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return sources.Count < 2 || !sources.All(s => RelayController.IsRelayPath(s.Path))
            ? sources
            : sources
                .OrderBy(s => ReleasePicker.GetDistance(GetResolution(s), resolution))
                .ThenByDescending(s => GetTorrentId(s) is { } id ? getPreferred(id) : null)
                .ToArray();
    }

    /// <summary>
    /// Gets the torrent that a version comes from.
    /// </summary>
    /// <param name="source">The version.</param>
    /// <returns>The torrent ID, or null.</returns>
    public static string? GetTorrentId(MediaSourceInfo source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return RelayController.GetFileId(source.Path) is { } fileId && FileId.TryParse(fileId, out var torrentId, out _) ? torrentId : null;
    }

    private static int GetResolution(MediaSourceInfo source)
    {
        // The label comes from the release name. A wide picture has fewer lines than its resolution says.
        var named = ReleasePicker.ReadResolution(source.Name);
        return named > 0 ? named : source.MediaStreams?.FirstOrDefault(m => m.Type == MediaStreamType.Video)?.Width switch
        {
            null or 0 => 0,
            >= 3000 => 2160,
            >= 1800 => 1080,
            >= 1200 => 720,
            _ => 480
        };
    }
}
