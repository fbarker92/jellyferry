using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using Jellyferry.FakeDebrid;
using Jellyfin.Plugin.Jellyferry;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>What the status page shows.</summary>
public sealed class StatusTests
{
    private readonly LogBuffer _log = new(() => ["SECRETKEY123", "tracker.example", "http://tracker.example/api?apikey=abcdef", string.Empty, null!], TimeProvider.System);

    [Theory]
    [InlineData("Key secretkey123 was refused", "Key [removed] was refused")]
    [InlineData("tracker.example could not be reached", "[removed] could not be reached")]
    [InlineData("Got http://tracker.example/api?apikey=abcdef.", "Got [address removed]")]
    [InlineData("Reading https://cdn.invalid/d/ABC/x.mkv failed", "Reading [address removed] failed")]
    [InlineData("Link \"stremio://host/manifest.json\"", "Link \"[address removed]\"")]
    [InlineData("magnet:?xt=urn:btih:aaaa&dn=x is bad", "[address removed] is bad")]
    [InlineData("/Jellyferry/Stream/rd-A-1?sig=abc123 failed", "/Jellyferry/Stream/rd-A-1?sig=[removed] failed")]
    [InlineData("Sync finished: 3 files written", "Sync finished: 3 files written")]
    [InlineData("Could not stream file rd-A-1: HTTP 503", "Could not stream file rd-A-1: HTTP 503")]
    public void MessagesHoldNoSecrets(string message, string shown) => Assert.Equal(shown, _log.Redact(message));

    [Fact]
    public void LoggerKeepsSafeCopiesOfTheLatestMessages()
    {
        var logger = _log.Wrap(NullLogger<StatusTests>.Instance);
        logger.LogDebug("Not shown");
        for (var i = 0; i < 400; i++)
        {
            logger.LogInformation("Number {Number} with {Key}", i, "SECRETKEY123");
        }

        logger.LogError(new IOException("https://secret.invalid/x"), "It broke");
        var lines = _log.List();
        Assert.Equal(300, lines.Count);
        Assert.Equal((LogLevel.Error, "It broke (IOException)"), (lines[0].Level, lines[0].Message));
        Assert.Equal("Number 399 with [removed]", lines[1].Message);
        Assert.DoesNotContain(lines, l => l.Message == "Not shown");
    }

    [Fact]
    public async Task RelayCountsWhatItSendsAndRepairs()
    {
        await using var harness = new RelayHarness();
        await harness.StartAsync(new RelayOptions { RetryDelay = TimeSpan.FromMilliseconds(10), MaxConnections = 3 });
        Assert.Empty(harness.Relay.ListActivity());

        using (var open = await harness.Client.GetAsync(RelayHarness.File, HttpCompletionOption.ResponseHeadersRead))
        {
            await (await open.Content.ReadAsStreamAsync()).ReadExactlyAsync(new byte[1000]);
            Assert.Equal((1, 3), (harness.Relay.OpenConnections, harness.Relay.MaxConnections));
            Assert.Equal(1, Assert.Single(harness.Relay.ListActivity()).Connections);
        }

        for (var i = 0; i < 100 && harness.Relay.OpenConnections > 0; i++)
        {
            await Task.Delay(20);
        }

        var before = Assert.Single(harness.Relay.ListActivity());
        Assert.Equal((0, 0, 0), (before.Connections, before.Interruptions, harness.Relay.OpenConnections));
        harness.Fake.DropEvery = 15_000_000;
        Assert.Equal(harness.Content, await harness.Client.GetByteArrayAsync(RelayHarness.File));
        var after = Assert.Single(harness.Relay.ListActivity());
        Assert.Equal(harness.Content.Length, after.Bytes - before.Bytes);
        Assert.InRange(after.Interruptions, 1, 10);
    }

    [Fact]
    public async Task EverySourceIsTestedByItself()
    {
        var folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "a.mkv"), "a");
        await using (var fake = new FakeDebridServer(folder, "test-key", "http://127.0.0.1:0"))
        {
            await fake.StartAsync();
            var root = fake.ApiUrl.GetLeftPart(UriPartial.Authority);
            var search = new ReleaseSearch(new HttpClient(), () => [root + "/addon/manifest.json", " ", root + "/torznab/api?apikey=secret", "secret"], TimeProvider.System);
            var checks = await search.CheckAsync(default);
            Assert.Equal(["127.0.0.1", "127.0.0.1", "Source 3"], checks.Select(c => c.Name));
            Assert.Equal([4, 0, 0], checks.Select(c => c.Releases));
            Assert.Equal([true, false, false], checks.Select(c => c.Problem is null));
            Assert.DoesNotContain(checks, c => c.Problem?.Contains("secret", StringComparison.Ordinal) == true);
        }

        Directory.Delete(folder, true);
    }

    [Fact]
    public void StreamsAreNamedAfterTheirTitle()
    {
        var fixer = new TitleFixer(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), NullLogger.Instance);
        var files = new[] { "Show.S02E03.1080p.mkv", "Movie.1999.1080p.mkv", "x.mkv" }.Select((n, i) => new DebridFile($"rd-A-{i}", "/" + n, 10 + i)).ToList();
        fixer.Arrange(files.Select(f => new ArrangedFile(f, "Pack", ReleaseMatcher.Match("Pack", [f]).FirstOrDefault().Match, false)), []);
        Assert.Equal("Show S02E03", fixer.Describe("rd-A-0"));
        Assert.Equal("Movie", fixer.Describe("rd-A-1"));
        Assert.Null(fixer.Describe("rd-B-1"));
    }

    [Fact]
    public void StatusIsForAdministrators()
        => Assert.Equal("RequiresElevation", Assert.Single(typeof(StatusController).GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);
}
