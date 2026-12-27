using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.FakeDebrid;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>Breaks the debrid service in different ways while a client is streaming.</summary>
public sealed class RelayFailureTests : IAsyncLifetime
{
    private const string File = RelayHarness.File;
    private const long MB = 1_000_000;
    private readonly RelayHarness _harness = new();

    private FakeDebridServer Fake => _harness.Fake;

    private string?[] DownloadRanges => Fake.Requests.Where(r => r.Path.StartsWith("/dl/", StringComparison.Ordinal)).Select(r => r.Range).ToArray();

    public Task InitializeAsync() => _harness.StartAsync(new RelayOptions
    {
        MaxConnections = 2,
        QueueTimeout = TimeSpan.FromMilliseconds(500),
        StallTimeout = TimeSpan.FromSeconds(1),
        RetryDelay = TimeSpan.FromMilliseconds(10)
    });

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Theory]
    [InlineData(FaultKind.Drop, 1)]
    [InlineData(FaultKind.Expire, 2)]
    [InlineData(FaultKind.Stall, 1)]
    public async Task WholeFileSurvivesABreak(FaultKind kind, int deadLinks)
    {
        Fake.Faults.Enqueue(new DownloadFault(kind, 10 * MB));
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(File));
        Assert.True(DownloadRanges.Length >= 2);
        Assert.Null(DownloadRanges[0]);
        Assert.EndsWith("-39999999", DownloadRanges[^1], StringComparison.Ordinal);
        Assert.InRange(_harness.LinkRequests, deadLinks, 2);
    }

    [Theory]
    [InlineData(FaultKind.Drop)]
    [InlineData(FaultKind.Expire)]
    public async Task RangeSurvivesABreak(FaultKind kind)
    {
        Fake.Faults.Enqueue(new DownloadFault(kind, 5 * MB));
        using var request = new HttpRequestMessage(HttpMethod.Get, File);
        request.Headers.Range = new RangeHeaderValue(7_000_001, 29_999_998);
        using var response = await _harness.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(_harness.Content[7_000_001..29_999_999], await response.Content.ReadAsByteArrayAsync());
        Assert.EndsWith("-29999998", DownloadRanges[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManyBreaksAreFineWhileThereIsProgress()
    {
        Fake.DropEvery = 3 * MB;
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(File));
        Assert.True(DownloadRanges.Length > 10);
    }

    [Fact]
    public async Task ExpiredLinkIsReplacedBetweenRequests()
    {
        await _harness.Client.GetByteArrayAsync(File);
        Fake.ExpireLinks();
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(File));
        Assert.Equal(2, _harness.LinkRequests);
    }

    [Fact]
    public async Task WebPageIsNeverPassedOnAsVideo()
    {
        Fake.Faults.Enqueue(new DownloadFault(FaultKind.WebPage));
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(File));
        Assert.Equal(2, _harness.LinkRequests);
    }

    [Fact]
    public async Task ChangedFileCutsTheStreamInsteadOfSendingWrongBytes()
    {
        Fake.Faults.Enqueue(new DownloadFault(FaultKind.Drop, 10 * MB));
        Fake.Faults.Enqueue(new DownloadFault(FaultKind.IgnoreRange));
        var received = await ReadUntilBrokenAsync();
        Assert.InRange(received.Length, 0, 10 * MB);
        Assert.Equal(_harness.Content[..received.Length], received);
    }

    [Fact]
    public async Task GivesUpWithoutProgress()
    {
        Fake.DropEvery = 1000;

        // The cut can also discard those first bytes. Then nothing was sent yet, and the answer is a clean error.
        using var response = await _harness.Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode != HttpStatusCode.BadGateway)
        {
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync());
        }

        Assert.Equal(4, DownloadRanges.Length);
    }

    [Fact]
    public async Task PausedPlayerIsNotAStall()
    {
        using var response = await _harness.Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        var received = new byte[_harness.Content.Length];
        await stream.ReadExactlyAsync(received.AsMemory(0, 1000));
        await Task.Delay(TimeSpan.FromSeconds(3));
        await stream.ReadExactlyAsync(received.AsMemory(1000));
        Assert.Equal(_harness.Content, received);
        Assert.Single(DownloadRanges);
    }

    [Fact]
    public async Task TemporaryLinkErrorIsRetried()
    {
        Fake.TemporaryLinkErrors = 2;
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(File));
        Assert.Equal(3, _harness.LinkRequests);
    }

    [Fact]
    public async Task ConnectionsAreCapped()
    {
        using var first = await _harness.Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead);
        var second = await _harness.Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead);
        using (var refused = await _harness.Client.GetAsync(File))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            Assert.NotNull(refused.Headers.RetryAfter);
        }

        Assert.Equal(2, Fake.ActiveDownloads);

        // A request that is already waiting gets the place of a viewer who leaves.
        var waiting = _harness.Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        second.Dispose();
        using var third = await waiting;
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
    }

    private async Task<byte[]> ReadUntilBrokenAsync()
    {
        using var response = await _harness.Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead);
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var received = new MemoryStream();
        await Assert.ThrowsAnyAsync<IOException>(() => stream.CopyToAsync(received));
        return received.ToArray();
    }
}
