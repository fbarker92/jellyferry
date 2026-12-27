using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Wraps Jellyfin's media source manager so relayed sources are not marked as remote.
/// </summary>
/// <remarks>
/// Jellyfin ignores bitrate limits for remote sources, so the mark must go before it picks a play method.
/// A dynamic proxy is used so that new members in a Jellyfin update do not break the plugin.
/// </remarks>
public class LocalSourceProxy : DispatchProxy
{
    private IMediaSourceManager? _inner;

    /// <summary>
    /// Wraps a media source manager.
    /// </summary>
    /// <param name="inner">Jellyfin's own manager.</param>
    /// <returns>The wrapped manager.</returns>
    public static IMediaSourceManager Wrap(IMediaSourceManager inner)
    {
        var proxy = Create<IMediaSourceManager, LocalSourceProxy>();
        ((LocalSourceProxy)(object)proxy)._inner = inner;
        return proxy;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var result = targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        return result switch
        {
            IReadOnlyList<MediaSourceInfo> sources => MarkLocal(sources),
            Task<IReadOnlyList<MediaSourceInfo>> sources => MarkLocalAsync(sources),
            Task<MediaSourceInfo> source => MarkLocalAsync(source),
            _ => result
        };
    }

    private static async Task<IReadOnlyList<MediaSourceInfo>> MarkLocalAsync(Task<IReadOnlyList<MediaSourceInfo>> sources)
        => MarkLocal(await sources.ConfigureAwait(false));

    private static async Task<MediaSourceInfo> MarkLocalAsync(Task<MediaSourceInfo> source)
    {
        var result = await source.ConfigureAwait(false);
        MarkLocal(result);
        return result;
    }

    private static IReadOnlyList<MediaSourceInfo> MarkLocal(IReadOnlyList<MediaSourceInfo> sources)
    {
        foreach (var source in sources)
        {
            MarkLocal(source);
        }

        return sources;
    }

    private static void MarkLocal(MediaSourceInfo? source)
    {
        // The path and protocol stay, because Jellyfin itself still reads from the relay.
        if (source is not null && RelayController.IsRelayPath(source.Path))
        {
            source.IsRemote = false;
        }
    }
}
