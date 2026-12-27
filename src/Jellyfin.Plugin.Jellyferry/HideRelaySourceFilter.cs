using System;
using System.Collections.Generic;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Presents relayed sources to clients as ordinary server files.
/// </summary>
/// <remarks>
/// Jellyfin marks a .strm source as remote and sends its URL to clients. Some clients, such as Android TV,
/// then open that URL themselves, which fails for a server-local address. Seen as a file, every client
/// asks Jellyfin's own video endpoint instead, and the relay URL never leaves the server.
/// </remarks>
public sealed class HideRelaySourceFilter : IResultFilter
{
    /// <inheritdoc />
    public void OnResultExecuting(ResultExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        switch ((context.Result as ObjectResult)?.Value)
        {
            case PlaybackInfoResponse playback:
                Hide(playback.MediaSources);
                break;
            case BaseItemDto item:
                Hide(item.MediaSources);
                break;
            case QueryResult<BaseItemDto> result:
                HideAll(result.Items);
                break;
            case IReadOnlyCollection<BaseItemDto> items:
                HideAll(items);
                break;
        }
    }

    /// <inheritdoc />
    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    private static void HideAll(IEnumerable<BaseItemDto> items)
    {
        foreach (var item in items)
        {
            Hide(item.MediaSources);
        }
    }

    private static void Hide(IReadOnlyList<MediaSourceInfo>? sources)
    {
        foreach (var source in sources ?? [])
        {
            if (RelayController.IsRelayPath(source.Path))
            {
                source.Path = "/jellyferry/" + source.Id;
                source.Protocol = MediaProtocol.File;
                source.IsRemote = false;
            }
        }
    }
}
