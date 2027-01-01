using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Jellyferry.Core.Browse;
using MediaBrowser.Model.Dlna;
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
    private readonly StreamLimits _limits;
    private readonly Func<ClaimsPrincipal, IReadOnlyList<MediaSourceInfo>, IReadOnlyList<MediaSourceInfo>> _sort;

    /// <summary>
    /// Initializes a new instance of the <see cref="HideRelaySourceFilter"/> class.
    /// </summary>
    /// <param name="resolutions">Knows the wanted resolution.</param>
    /// <param name="adder">Knows which releases a user changed to.</param>
    /// <param name="limits">Knows whether a user may start another stream.</param>
    public HideRelaySourceFilter(Resolutions resolutions, ReleaseAdder adder, StreamLimits limits)
    {
        _sort = (user, sources) => VersionOrder.Sort(sources, resolutions.Get(user), id => adder.GetPreferred(id));
        _limits = limits;
    }

    /// <inheritdoc />
    public void OnResultExecuting(ResultExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var user = context.HttpContext.User;
        switch ((context.Result as ObjectResult)?.Value)
        {
            case PlaybackInfoResponse playback when playback.MediaSources?.Any(s => RelayController.IsRelayPath(s.Path)) == true && _limits.IsReached(user):
                playback.MediaSources = [];
                playback.ErrorCode = PlaybackErrorCode.RateLimitExceeded;
                break;
            case PlaybackInfoResponse playback:
                playback.MediaSources = _sort(user, playback.MediaSources ?? []);
                Hide(playback.MediaSources);
                break;
            case BaseItemDto item:
                HideAll(user, [item]);
                break;
            case QueryResult<BaseItemDto> result:
                HideAll(user, result.Items);
                break;
            case IReadOnlyCollection<BaseItemDto> items:
                HideAll(user, items);
                break;
        }
    }

    /// <inheritdoc />
    public void OnResultExecuted(ResultExecutedContext context)
    {
    }

    private void HideAll(ClaimsPrincipal user, IEnumerable<BaseItemDto> items)
    {
        foreach (var item in items)
        {
            if (item.MediaSources is { Length: > 1 })
            {
                item.MediaSources = _sort(user, item.MediaSources).ToArray();
            }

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
