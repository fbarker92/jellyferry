using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Jellyferry.Core;
using Jellyferry.FakeDebrid;
using Jellyfin.Plugin.Jellyferry.Configuration;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>Several accounts together: which one is used, and what happens when it fails.</summary>
public sealed class AccountsTests : IAsyncLifetime
{
    private const string Offer = "Fake.Show.S01E01.720p.WEB";
    private const string Copy = "tb-100-0";
    private readonly RelayHarness _harness = new();

    public async Task InitializeAsync()
    {
        await _harness.StartAsync(new RelayOptions { RetryDelay = TimeSpan.FromMilliseconds(10), DetourTime = TimeSpan.FromSeconds(3) });
        _harness.Copies = id => id == RelayHarness.File ? [Copy] : [];
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task OutageBeforePlaybackUsesTheCopyAndRemembersIt()
    {
        _harness.Fake.Outage = true;
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(RelayHarness.File));
        Assert.Equal("TorBox", Assert.Single(_harness.Relay.ListActivity()).Service.Name);

        // The next connection does not wait for the broken account again.
        var requests = CountRealDebrid();
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(RelayHarness.File));
        Assert.Equal(requests, CountRealDebrid());

        _harness.Fake.Outage = false;
        await Task.Delay(3500);
        await _harness.Client.GetByteArrayAsync(RelayHarness.File);
        Assert.True(CountRealDebrid() > requests);
        Assert.Equal("Real-Debrid", Assert.Single(_harness.Relay.ListActivity()).Service.Name);
    }

    [Fact]
    public async Task OutageDuringPlaybackGoesOnFromTheCopy()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, RelayHarness.File);
        request.Headers.Range = new RangeHeaderValue(1000, null);
        _harness.Fake.Faults.Enqueue(new DownloadFault(FaultKind.Drop, 30_000_000));
        using var response = await _harness.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        _harness.Fake.Outage = true;
        _harness.Fake.ExpireLinks();
        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        var content = await response.Content.ReadAsByteArrayAsync();
        Assert.True(_harness.Content.AsSpan(1000).SequenceEqual(content));
        Assert.Contains(_harness.Fake.Requests, r => r.Path == "/tb/torrents/requestdl");
    }

    [Fact]
    public async Task NoWorkingAccountIsBadGateway()
    {
        _harness.Fake.Outage = true;
        _harness.Fake.Down["tb"] = true;
        using var response = await _harness.Client.GetAsync(RelayHarness.File);
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [Fact]
    public async Task ABrokenCopyGoesBackToTheFirstAccount()
    {
        _harness.Fake.Outage = true;
        await _harness.Client.GetByteArrayAsync(RelayHarness.File);
        _harness.Fake.Outage = false;
        _harness.Fake.Down["tb"] = true;
        _harness.Links.Clear();
        Assert.Equal(_harness.Content, await _harness.Client.GetByteArrayAsync(RelayHarness.File));
    }

    [Fact]
    public async Task NewReleasesGoToTheFirstAccountThatWorks()
    {
        Assert.Equal("rd", ServiceOf(await AddAsync(Offer)));
        _harness.Fake.Outage = true;
        Assert.Equal("tb", ServiceOf(await AddAsync(Offer)));
        Assert.NotNull(await _harness.Accounts.FindAsync(ProviderContractTests.HashOf(Offer), default));
        _harness.Fake.Full["tb"] = true;

        // The first account's problem is the one to solve.
        Assert.Contains("Real-Debrid", (await Assert.ThrowsAsync<DebridException>(() => AddAsync(Offer))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedReleaseIsNotTakenToAnotherService()
    {
        Assert.True((await Assert.ThrowsAsync<DebridException>(() => AddAsync("Fake.Movie.1999.720p.REFUSED"))).IsRefused);
        Assert.DoesNotContain(_harness.Fake.Requests, r => r.Path.StartsWith("/tb", StringComparison.Ordinal));
    }

    [Fact]
    public void OldKeyBecomesTheFirstAccount()
    {
        var serializer = new XmlSerializer(typeof(PluginConfiguration));
        using var old = new StringReader("<PluginConfiguration><RealDebridApiKey> old </RealDebridApiKey></PluginConfiguration>");
        var configuration = (PluginConfiguration)serializer.Deserialize(old)!;
        Assert.Empty(configuration.ListAccounts());
        Assert.True(configuration.MoveOldKey());
        Assert.False(configuration.MoveOldKey());
        Assert.Equal([(DebridService.RealDebrid, "old")], configuration.ListAccounts());

        configuration.Accounts = [new() { Service = "tb", ApiKey = "t" }, new() { Service = "xx", ApiKey = "x" }, new() { Service = "ad" }, .. configuration.Accounts, new() { Service = "tb", ApiKey = "2" }];
        using var saved = new StringWriter();
        serializer.Serialize(saved, configuration);
        using var again = new StringReader(saved.ToString());
        Assert.Equal([(DebridService.TorBox, "t"), (DebridService.RealDebrid, "old")], ((PluginConfiguration)serializer.Deserialize(again)!).ListAccounts());
    }

    private static string ServiceOf(string id) => DebridService.Of(id).Key;

    private int CountRealDebrid() => _harness.Fake.Requests.Count(r => r.Path.StartsWith("/rest", StringComparison.Ordinal));

    private Task<string> AddAsync(string name) => _harness.Accounts.AddMagnetAsync(ProviderContractTests.Magnet(name), default);
}
