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
using MediaBrowser.Controller.Providers;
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

    private readonly ConcurrentDictionary<string, DateTime> _failed = new(StringComparer.OrdinalIgnoreCase);
    private IMediaSourceManager? _inner;
    private Func<BaseItem, User?, Task<bool>>? _fetchSubtitles;

    /// <summary>
    /// Wraps a media source manager.
    /// </summary>
    /// <param name="inner">Jellyfin's own manager.</param>
    /// <param name="fetchSubtitles">Gets the subtitle files of a version, and tells whether there are new ones.</param>
    /// <returns>The wrapped manager.</returns>
    public static IMediaSourceManager Wrap(IMediaSourceManager inner, Func<BaseItem, User?, Task<bool>>? fetchSubtitles = null)
    {
        var proxy = Create<IMediaSourceManager, LocalSourceProxy>();
        ((LocalSourceProxy)(object)proxy)._inner = inner;
        ((LocalSourceProxy)(object)proxy)._fetchSubtitles = fetchSubtitles;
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
        var changed = await FetchSubtitlesAsync(item, known, user).ConfigureAwait(false);
        if (changed.Count == 0 && !NeedsProbe(item, known))
        {
            return MarkLocal(known);
        }

        var names = GetNames(known);
        try
        {
            foreach (var version in changed)
            {
                await RefreshAsync(version, cancellationToken).ConfigureAwait(false);
            }

            if (changed.Count > 0)
            {
                known = await _inner.GetPlaybackMediaSources(item, user, false, substitute, cancellationToken).ConfigureAwait(false);
            }

            return MarkLocal(NeedsProbe(item, known) ? await ProbeAsync(item, user, substitute, cancellationToken).ConfigureAwait(false) : known);
        }
        finally
        {
            await RestoreNamesAsync(item, names).ConfigureAwait(false);
        }
    }

    // With its own view of the folder, because Jellyfin's would not show files that are new.
    private static Task RefreshAsync(BaseItem version, CancellationToken cancellationToken)
        => version.RefreshMetadata(
            new MetadataRefreshOptions(new DirectoryService(BaseItem.FileSystem)) { EnableRemoteContentProbe = true, MetadataRefreshMode = MetadataRefreshMode.FullRefresh },
            cancellationToken);

    private async Task<List<BaseItem>> FetchSubtitlesAsync(BaseItem item, IReadOnlyList<MediaSourceInfo> sources, User? user)
    {
        if (_fetchSubtitles is null)
        {
            return [];
        }

        var versions = sources.Where(IsRelay)
            .Select(s => Guid.TryParse(s.Id, out var id) ? id == item.Id ? item : BaseItem.LibraryManager?.GetItemById(id) : null)
            .OfType<BaseItem>()
            .ToList();
        var isNew = await Task.WhenAll(versions.Select(v => _fetchSubtitles(v, user))).ConfigureAwait(false);
        return versions.Where((_, i) => isNew[i]).ToList();
    }

    private async Task<IReadOnlyList<MediaSourceInfo>> ProbeAsync(BaseItem item, User? user, bool substitute, CancellationToken cancellationToken)
    {
        var probed = await _inner!.GetPlaybackMediaSources(item, user, true, substitute, cancellationToken).ConfigureAwait(false);

        // Jellyfin reads the item and the versions below it, but not the ones beside or above it.
        var missed = probed.Where(s => IsRelay(s) && IsUnknown(s)).ToList();
        foreach (var source in missed)
        {
            if (Guid.TryParse(source.Id, out var id) && id != item.Id && BaseItem.LibraryManager?.GetItemById(id) is { IsShortcut: true } version)
            {
                await RefreshAsync(version, cancellationToken).ConfigureAwait(false);
            }
        }

        if (missed.Count > 0)
        {
            probed = await _inner.GetPlaybackMediaSources(item, user, false, substitute, cancellationToken).ConfigureAwait(false);
        }

        foreach (var source in probed.Where(s => s.Id is not null))
        {
            if (IsUnknown(source))
            {
                _failed[source.Id] = DateTime.UtcNow;
            }
            else
            {
                _failed.TryRemove(source.Id, out _);
            }
        }

        return probed;
    }

    private static Dictionary<Guid, string> GetNames(IReadOnlyList<MediaSourceInfo> sources)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var source in sources.Where(IsRelay))
        {
            if (Guid.TryParse(source.Id, out var id) && BaseItem.LibraryManager?.GetItemById(id) is { IsShortcut: true, Name: { Length: > 0 } name })
            {
                names[id] = name;
            }
        }

        return names;
    }

    // A library can prefer the title inside a file. In a release that is often the release name, and it would replace
    // the name that Jellyfin has looked up.
    private static async Task RestoreNamesAsync(BaseItem item, Dictionary<Guid, string> names)
    {
        foreach (var (id, name) in names)
        {
            if (BaseItem.LibraryManager?.GetItemById(id) is { } current && current.Name != name)
            {
                current.Name = name;
                await BaseItem.LibraryManager.UpdateItemAsync(current, current.GetParent(), ItemUpdateType.MetadataImport, CancellationToken.None).ConfigureAwait(false);
            }

            if (id == item.Id)
            {
                item.Name = name;
            }
        }
    }

    private bool NeedsProbe(BaseItem item, IReadOnlyList<MediaSourceInfo> sources)
    {
        if (sources.Count == 0 || !sources.All(s => IsRelay(s)))
        {
            return true;
        }

        var unknown = sources.Where(IsUnknown).Select(s => s.Id).ToList();
        // Always probe for the version that plays. One broken other version must not slow down every start.
        var now = DateTime.UtcNow;
        return unknown.Contains(item.Id.ToString("N"), StringComparer.OrdinalIgnoreCase)
            || unknown.Any(id => !_failed.TryGetValue(id, out var last) || now - last > _probeRetryInterval);
    }

    // A refresh of the item without a probe wipes the length and sets the container back to strm, but keeps the streams.
    private static bool IsUnknown(MediaSourceInfo source)
        => source.MediaStreams?.Any(m => m.Type == MediaStreamType.Video) != true || string.Equals(source.Container, "strm", StringComparison.OrdinalIgnoreCase);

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
