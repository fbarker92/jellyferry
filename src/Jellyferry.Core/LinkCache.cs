using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// Keeps resolved links for a while, and shares one provider request between simultaneous callers.
/// </summary>
public sealed class LinkCache
{
    // Real-Debrid documents no link lifetime, so a cached link can be dead at any time. Callers report that with Invalidate.
    private static readonly TimeSpan _lifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan _resolveTimeout = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly IDebridProvider _provider;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkCache"/> class.
    /// </summary>
    /// <param name="provider">The provider that resolves links.</param>
    /// <param name="timeProvider">The clock.</param>
    public LinkCache(IDebridProvider provider, TimeProvider timeProvider)
    {
        _provider = provider;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Gets a direct link, from the cache if possible.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <param name="cancellationToken">Stops waiting. Other callers waiting for the same link are not affected.</param>
    /// <returns>The direct link.</returns>
    public Task<Uri> GetAsync(string fileId, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var entry = _entries.AddOrUpdate(
            fileId,
            id => CreateEntry(id, now),
            (id, existing) => existing.Expires > now ? existing : CreateEntry(id, now));
        return entry.Link.Value.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Drops a link that no longer works. Does nothing if it was already replaced.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <param name="link">The dead link.</param>
    public void Invalidate(string fileId, Uri link)
    {
        if (_entries.TryGetValue(fileId, out var entry)
            && entry.Link.IsValueCreated
            && entry.Link.Value.IsCompletedSuccessfully
            && entry.Link.Value.Result == link)
        {
            _entries.TryRemove(KeyValuePair.Create(fileId, entry));
        }
    }

    /// <summary>
    /// Drops every link, for example after the account changed.
    /// </summary>
    public void Clear() => _entries.Clear();

    private Entry CreateEntry(string fileId, DateTimeOffset now)
    {
        Entry? entry = null;
        entry = new Entry(new Lazy<Task<Uri>>(() => ResolveAsync(fileId, entry!)), now + _lifetime);
        return entry;
    }

    private async Task<Uri> ResolveAsync(string fileId, Entry entry)
    {
        // Leave the caller's thread, so the lock inside Lazy is released before the request starts.
        await Task.Yield();
        RemoveExpired();
        try
        {
            using var timeout = new CancellationTokenSource(_resolveTimeout, _timeProvider);
            return await _provider.ResolveAsync(fileId, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Never cache a failure. Remove it here, because every caller may have left already.
            _entries.TryRemove(KeyValuePair.Create(fileId, entry));
            if (ex is OperationCanceledException)
            {
                throw new DebridException("The debrid service took too long to resolve a link.", ex) { IsTransient = true };
            }

            throw;
        }
    }

    private void RemoveExpired()
    {
        var now = _timeProvider.GetUtcNow();
        foreach (var pair in _entries)
        {
            if (pair.Value.Expires <= now)
            {
                _entries.TryRemove(pair);
            }
        }
    }

    private sealed class Entry(Lazy<Task<Uri>> link, DateTimeOffset expires)
    {
        public Lazy<Task<Uri>> Link { get; } = link;

        public DateTimeOffset Expires { get; } = expires;
    }
}
