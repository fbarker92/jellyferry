using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Wraps Jellyfin's media source manager so relayed sources are not marked as remote, and are probed only once.
/// </summary>
/// <remarks>
/// Jellyfin ignores bitrate limits for remote sources, so the mark must go before it picks a play method.
/// It also probes every version of a .strm item each time one is played, even if it already knows the details.
/// A dynamic proxy is used so that new members in a Jellyfin update do not break the plugin.
/// </remarks>
public class LocalSourceProxy : DispatchProxy
{
    private static readonly TimeSpan _probeRetryInterval = TimeSpan.FromHours(6);

    private readonly ConcurrentDictionary<string, DateTime> _probed = new(StringComparer.Ordinal);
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
        if (targetMethod.Name == nameof(IMediaSourceManager.GetPlaybackMediaSources)
            && args is [BaseItem { IsShortcut: true } item, var user, true, bool substitute, CancellationToken cancellationToken])
        {
            return GetPlaybackSourcesAsync(item, (User?)user, substitute, cancellationToken);
        }

        var result = targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        return result switch
        {
            IReadOnlyList<MediaSourceInfo> sources => MarkLocal(sources),
            Task<IReadOnlyList<MediaSourceInfo>> sources => MarkLocalAsync(sources),
            Task<MediaSourceInfo> source => MarkLocalAsync(source),
            _ => result
        };
    }

    private async Task<IReadOnlyList<MediaSourceInfo>> GetPlaybackSourcesAsync(BaseItem item, User? user, bool substitute, CancellationToken cancellationToken)
    {
        var known = await _inner!.GetPlaybackMediaSources(item, user, false, substitute, cancellationToken).ConfigureAwait(false);
        return MarkLocal(NeedsProbe(item, known)
            ? await _inner.GetPlaybackMediaSources(item, user, true, substitute, cancellationToken).ConfigureAwait(false)
            : known);
    }

    private bool NeedsProbe(BaseItem item, IReadOnlyList<MediaSourceInfo> sources)
    {
        if (sources.Count == 0 || !sources.All(s => IsRelay(s)))
        {
            return true;
        }

        var unknown = sources.Where(s => s.MediaStreams?.Any(m => m.Type == MediaStreamType.Video) != true).Select(s => s.Id).ToList();
        if (unknown.Count == 0)
        {
            return false;
        }

        // Always probe for the version that plays. One broken other version must not slow down every start.
        var now = DateTime.UtcNow;
        var isDue = unknown.Contains(item.Id.ToString("N"), StringComparer.OrdinalIgnoreCase)
            || unknown.Any(id => !_probed.TryGetValue(id, out var last) || now - last > _probeRetryInterval);
        if (isDue)
        {
            unknown.ForEach(id => _probed[id] = now);
        }

        return isDue;
    }

    private static bool IsRelay(MediaSourceInfo? source) => source is not null && RelayController.IsRelayPath(source.Path);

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
        if (IsRelay(source))
        {
            source!.IsRemote = false;
        }
    }
}
