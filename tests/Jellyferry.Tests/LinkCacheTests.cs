using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Xunit;

namespace Jellyferry.Tests;

public class LinkCacheTests
{
    private readonly StubProvider _provider = new();
    private readonly StubClock _clock = new();
    private readonly LinkCache _cache;

    public LinkCacheTests() => _cache = new LinkCache(_provider, _clock);

    [Fact]
    public async Task SimultaneousCallersShareOneRequest()
    {
        var calls = Enumerable.Range(0, 50).Select(_ => Task.Run(() => _cache.GetAsync("a", default))).ToArray();
        await _provider.Started.WaitAsync();
        _provider.Gate.SetResult();
        Assert.Single((await Task.WhenAll(calls)).Distinct());
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task OneCallerLeavingDoesNotStopTheOthers()
    {
        using var leaving = new CancellationTokenSource();
        var first = _cache.GetAsync("a", leaving.Token);
        var second = _cache.GetAsync("a", default);
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        _provider.Gate.SetResult();
        await second;
        Assert.Equal(1, _provider.Calls);
    }

    [Fact]
    public async Task FailureIsNotRemembered()
    {
        _provider.Gate.SetException(new DebridException("no"));
        await Assert.ThrowsAsync<DebridException>(() => _cache.GetAsync("a", default));
        _provider.Gate = new TaskCompletionSource();
        _provider.Gate.SetResult();
        await _cache.GetAsync("a", default);
        Assert.Equal(2, _provider.Calls);
    }

    [Fact]
    public async Task LinkIsRenewedWhenOldInvalidOrCleared()
    {
        _provider.Gate.SetResult();
        var first = await _cache.GetAsync("a", default);
        _clock.Now += TimeSpan.FromMinutes(29);
        Assert.Equal(first, await _cache.GetAsync("a", default));
        _clock.Now += TimeSpan.FromMinutes(2);
        var second = await _cache.GetAsync("a", default);
        Assert.NotEqual(first, second);

        // A slow stream that reports the first link must not throw away the second.
        _cache.Invalidate("a", first);
        Assert.Equal(second, await _cache.GetAsync("a", default));
        _cache.Invalidate("a", second);
        var third = await _cache.GetAsync("a", default);
        Assert.NotEqual(second, third);
        _cache.Clear();
        Assert.NotEqual(third, await _cache.GetAsync("a", default));
    }

    private sealed class StubClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubProvider : IDebridProvider
    {
        public DebridService Service => DebridService.RealDebrid;

        private int _calls;

        public int Calls => _calls;

        public SemaphoreSlim Started { get; } = new(0);

        public TaskCompletionSource Gate { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref _calls);
            Started.Release();
            await Gate.Task.WaitAsync(cancellationToken);
            return new Uri($"https://example.com/{fileId}/{call}");
        }

        public Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
