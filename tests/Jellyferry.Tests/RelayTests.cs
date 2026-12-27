using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.FakeDebrid;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>Runs the real provider and relay over real sockets against the fake debrid server.</summary>
public sealed class RelayTests : IAsyncLifetime
{
    private const string Key = RelayHarness.Key;
    private const string File = RelayHarness.File;
    private readonly RelayHarness _harness = new();

    private byte[] Content => _harness.Content;

    private HttpClient Client => _harness.Client;

    private FakeDebridServer Fake => _harness.Fake;

    private RealDebridProvider Provider => _harness.Provider;

    public Task InitializeAsync() => _harness.StartAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task WholeFileIsIdentical()
    {
        using var response = await Client.GetAsync(File);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("bytes", response.Headers.AcceptRanges.Single());
        Assert.Equal(Content, await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData(0L, 0L)]
    [InlineData(1_000_000L, 1_999_999L)]
    [InlineData(39_999_000L, null)]
    [InlineData(null, 500L)]
    public async Task RangeIsIdentical(long? from, long? to)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, File);
        request.Headers.Range = new RangeHeaderValue(from, to);
        using var response = await Client.SendAsync(request);

        var start = from ?? Content.Length - to!.Value;
        var end = from is null ? Content.Length - 1 : to ?? Content.Length - 1;
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal($"bytes {start}-{end}/{Content.Length}", response.Content.Headers.ContentRange!.ToString());
        Assert.Equal(Content[(int)start..(int)(end + 1)], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ImpossibleRangeIs416()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, File);
        request.Headers.Range = new RangeHeaderValue(Content.Length + 1, null);
        using var response = await Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, response.StatusCode);
        Assert.Equal($"bytes */{Content.Length}", response.Content.Headers.ContentRange!.ToString());
    }

    [Fact]
    public async Task HeadReportsLengthWithoutBody()
    {
        using var response = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Head, File));
        Assert.Equal(Content.Length, response.Content.Headers.ContentLength);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ClientDisconnectStopsUpstream()
    {
        using (var response = await Client.GetAsync(File, HttpCompletionOption.ResponseHeadersRead))
        {
            var stream = await response.Content.ReadAsStreamAsync();
            await stream.ReadExactlyAsync(new byte[1000]);
            Assert.Equal(1, Fake.ActiveDownloads);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (Fake.ActiveDownloads != 0)
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    [Fact]
    public async Task SeekingReusesTheResolvedLink()
    {
        for (var i = 0; i < 5; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, File);
            request.Headers.Range = new RangeHeaderValue(i * 1000, (i * 1000) + 99);
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        }

        Assert.Single(Fake.Requests, r => r.Path == "/rest/1.0/unrestrict/link");
    }

    [Theory]
    [InlineData("rd-UNKNOWN-2")]
    [InlineData("rd-FAKE0000-1")]
    [InlineData("rd-FAKE0000-99")]
    [InlineData("nonsense")]
    public async Task UnknownFileIsBadGateway(string id)
        => Assert.Equal(HttpStatusCode.BadGateway, (await Client.GetAsync(id)).StatusCode);

    [Fact]
    public async Task RefusedLinkIsBadGatewayWithoutDetails()
    {
        Fake.RefuseLinks = true;
        using var response = await Client.GetAsync(File);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ProviderListsTorrentsAndSelectedFiles()
    {
        var torrent = Assert.Single(await Provider.ListTorrentsAsync(default));
        var file = Assert.Single(await Provider.ListFilesAsync(torrent.Id, default));
        Assert.Equal(new DebridFile(File, "/Movie (2020).mkv", Content.Length), file);
        Assert.True((await Provider.CheckAccountAsync(default)).IsPremium);
    }

    [Fact]
    public async Task ShortenedListIsRefused()
    {
        Fake.MissingTorrents = 1;
        var error = await Assert.ThrowsAsync<DebridException>(() => Provider.ListTorrentsAsync(default));
        Assert.Contains("0 of 1", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("secret-wrong-key")]
    [InlineData("")]
    public async Task BadKeyThrowsWithoutLeakingIt(string key)
    {
        _harness.ApiKey = key;
        var error = await Assert.ThrowsAsync<DebridException>(() => Provider.ListTorrentsAsync(default));
        Assert.DoesNotContain("secret-wrong-key", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlainHttpLinksAreRefusedOutsideTests()
    {
        using var strict = new RealDebridProvider(new HttpClient(), () => new RealDebridOptions(Key, Fake.ApiUrl, false));
        await Assert.ThrowsAsync<DebridException>(() => strict.ResolveAsync(File, default));
    }
}
