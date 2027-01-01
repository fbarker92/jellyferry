using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using Jellyferry.FakeDebrid;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>The real search, adder and provider on real sockets, with fake sources and a fake debrid server.</summary>
public sealed class BrowseTests : IAsyncLifetime
{
    private static readonly CatalogTitle _movie = new("tt0000001", false, "Fake Movie", 1999, null, null, []);
    private static readonly CatalogTitle _show = new("tt0000002", true, "The Real Name", 2001, null, null, []);
    private readonly string _folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly List<string> _sources = [];
    private readonly ManualTime _time = new();
    private FakeDebridServer _fake = null!;
    private RealDebridProvider _provider = null!;
    private ReleaseSearch _search = null!;
    private ReleaseAdder _adder = null!;
    private TitleSorter _sorter = null!;
    private int _readyCalls;
    private string? _language;

    private string StatePath => Path.Combine(_folder, "state", "added.json");

    private string Root => _fake.ApiUrl.GetLeftPart(UriPartial.Authority);

    public async Task InitializeAsync()
    {
        var media = Directory.CreateDirectory(Path.Combine(_folder, "media")).FullName;
        await File.WriteAllTextAsync(Path.Combine(media, "a.mkv"), "a");
        await File.WriteAllTextAsync(Path.Combine(media, "b.mkv"), "b");
        _fake = new FakeDebridServer(media, "test-key", "http://127.0.0.1:0");
        await _fake.StartAsync();
        _sources.Add(Root + "/addon/manifest.json");
        _provider = new RealDebridProvider(new HttpClient(), () => new DebridOptions("test-key", _fake.ApiUrl, true));
        _search = new ReleaseSearch(new HttpClient(), () => _sources, _time);
        using var client = new HttpClient(new StubHandler(_ => "{}"));
        _sorter = new TitleSorter(new CinemetaCatalog(client, new Uri("https://catalog.test/")), Path.Combine(_folder, "titles.json"), TimeSpan.Zero, _time, NullLogger.Instance);
        _adder = CreateAdder();
    }

    public async Task DisposeAsync()
    {
        _adder.Dispose();
        _provider.Dispose();
        await _fake.DisposeAsync();
        Directory.Delete(_folder, true);
    }

    [Fact]
    public async Task AddsAMovieAndSelectsOnlyTheMainVideo()
    {
        var result = await FindAsync(_movie);
        Assert.Empty(result.Problems);
        Assert.Equal(["2160p WEB x265", "1080p BluRay x264", "720p", "480p"], result.Releases.Select(r => r.Quality));
        Assert.Equal((12, 1610612736), (result.Releases[1].Seeders, result.Releases[1].Size));

        var added = await AddAsync(result, "1080p");
        var ready = await WaitAsync(added.TorrentId, TorrentState.Ready);
        Assert.Equal(new PickedTitle("Fake Movie", 1999, false, null, null), ready.Pick);
        Assert.Equal("2", _fake.Selections[added.TorrentId]);
        Assert.Equal(1, _readyCalls);
        Assert.Contains(await _provider.ListTorrentsAsync(default), t => t.Id == added.TorrentId);
    }

    [Fact]
    public async Task SubtitleFilesAreChosenTooIfWanted()
    {
        _adder.Dispose();
        _adder = CreateAdder(selectSubtitles: () => true);
        var added = await AddAsync(await FindAsync(_movie), "1080p");
        await WaitAsync(added.TorrentId, TorrentState.Ready);
        Assert.Equal("2,4", _fake.Selections[added.TorrentId]);
    }

    [Fact]
    public async Task ShowSearchKeepsOnlyFittingReleases()
    {
        Assert.Equal(["Fake.Show.S01.1080p.WEB", "Fake.Show.S01E02.720p.WEB"], (await FindAsync(_show, 1, 2)).Releases.Select(r => r.Name));
        Assert.Equal(["Fake.Show.S01.1080p.WEB"], (await FindAsync(_show, 1)).Releases.Select(r => r.Name));
        Assert.Empty((await FindAsync(_show, 3, 1)).Releases);
    }

    [Fact]
    public async Task ChosenTitleNamesTheLibraryFiles()
    {
        var pack = await AddAsync(await FindAsync(_show, 1), "S01");
        await WaitAsync(pack.TorrentId, TorrentState.Ready);
        Assert.Equal("2,3,4", _fake.Selections[pack.TorrentId]);

        var library = Path.Combine(_folder, "library");
        var sync = new LibrarySync([_provider], new LibraryFolder(library), Path.Combine(_folder, "torrents.json"), id => $"http://x/Jellyferry/Stream/{id}?sig=x", TimeSpan.Zero, NullLogger.Instance, _adder.GetPicks());
        await sync.RunAsync(new Progress<double>(), default);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(library, "Shows", "The Real Name (2001)", "Season 01")).Length);
    }

    [Fact]
    public async Task AddingTwiceAddsOnce()
    {
        var result = await FindAsync(_movie);
        var both = await Task.WhenAll(AddAsync(result, "1080p"), AddAsync(result, "1080p"));
        Assert.Equal(both[0].TorrentId, both[1].TorrentId);
        await WaitAsync(both[0].TorrentId, TorrentState.Ready);
        Assert.Equal(both[0].TorrentId, (await AddAsync(await FindAsync(_movie), "1080p")).TorrentId);
        Assert.Equal(1, _fake.Requests.Count(r => r.Path.EndsWith("/addMagnet")));
    }

    [Theory]
    [InlineData("tb")]
    [InlineData("ad")]
    [InlineData("pm")]
    public async Task OtherServicesAddTheSameWay(string service)
    {
        var url = _fake.GetApiUrl(service);
        var provider = ProviderContractTests.Create(service, new HttpClient(), () => new DebridOptions("test-key", url, true));
        _adder.Dispose();
        _adder = CreateAdder(provider);
        var added = await AddAsync(await FindAsync(_movie), "1080p");
        Assert.Equal(added.TorrentId, (await AddAsync(await FindAsync(_movie), "1080p")).TorrentId);
        var ready = await WaitAsync(added.TorrentId, TorrentState.Ready);
        Assert.Equal(added.TorrentId, (await AddAsync(await FindAsync(_movie), "1080p")).TorrentId);

        // The pick and the choice belong to the torrent as the library knows it.
        var libraryId = ready.LibraryId ?? ready.TorrentId;
        Assert.Contains(await provider.ListTorrentsAsync(default), t => t.Id == libraryId && t.Name.Contains("1080p", StringComparison.Ordinal));
        Assert.Equal("Fake Movie", Assert.Single(_adder.GetPicks(), p => p.Key == libraryId).Value.Title);
        Assert.Equal(added.TorrentId, _adder.Find(libraryId)!.TorrentId);

        // Without a video, the release fails as it does on Real-Debrid.
        var empty = await AddAsync(await FindAsync(_movie), "480p");
        await WaitAsync(empty.TorrentId, TorrentState.Failed);
    }

    [Fact]
    public async Task LibraryIsRememberedWhenAdding()
    {
        var title = new LibraryTitle(false, "Fake Movie", 1999);
        var result = await FindAsync(_movie with { IsAnime = true });
        await Assert.ThrowsAsync<DebridException>(() => AddAsync(result, "720p", LibraryChoice.Anime));
        Assert.Null(_sorter.Find(title));

        var added = await AddAsync(result, "1080p", LibraryChoice.Standard);
        await WaitAsync(added.TorrentId, TorrentState.Ready);
        Assert.Equal((LibraryChoice.Standard, true), (_sorter.Find(title)!.Choice, _sorter.Find(title)!.IsAnime));

        // Adding it again without a choice changes nothing. Another choice moves it at once.
        await AddAsync(result, "1080p");
        Assert.Equal(1, _readyCalls);
        _sorter.Set(title, null, isWanted: false);
        await AddAsync(result, "1080p", LibraryChoice.Anime);
        Assert.True(_sorter.Find(title)!.IsWanted);
        Assert.Equal(2, _readyCalls);
        Assert.Equal(LibraryChoice.Anime, _sorter.Find(title)!.Choice);
    }

    [Fact]
    public async Task RefusedReleaseIsExplained()
    {
        var result = await FindAsync(_movie);
        var error = await Assert.ThrowsAsync<DebridException>(() => AddAsync(result, "720p"));
        Assert.Equal("Real-Debrid refuses this release. Choose another one.", error.Message);
        Assert.Empty(_adder.List());
    }

    [Fact]
    public async Task BestReleaseIsReplacedUntilOneWorks()
    {
        // 720p is refused at once, 480p turns out to be an archive, and 1080p is the next nearest.
        var first = Assert.Single(await _adder.AddBestAsync(new ReleaseQuery(_movie, null, null), [720], null, [], false, null, default));
        Assert.Contains("480p", first.Name);
        var second = await WaitForNameAsync("1080p");
        Assert.Contains("another one was added", (await WaitAsync(first.TorrentId, TorrentState.Failed)).Problem);
        Assert.Equal(1, _readyCalls);
        Assert.Null(second.Preferred);

        // Only 2160p was never tried.
        var another = await _adder.AddAnotherAsync(second.TorrentId, null, default);
        Assert.Contains("2160p", another.Name);
        Assert.NotNull(_adder.GetPreferred(another.TorrentId));
        await WaitAsync(another.TorrentId, TorrentState.Ready);
        Assert.Equal("There is no other release.", (await Assert.ThrowsAsync<BrowseException>(() => _adder.AddAnotherAsync(another.TorrentId, null, default))).Message);
    }

    [Theory]
    [InlineData(null, "GERMAN")]
    [InlineData("de", "GERMAN")]
    [InlineData("en", "BluRay")]
    public async Task PreferredLanguageComesBeforeSeeders(string? language, string expected)
    {
        _fake.OfferGerman();
        _language = language;
        var added = Assert.Single(await _adder.AddBestAsync(new ReleaseQuery(_movie, null, null), [1080], null, [], false, null, default));
        Assert.Contains(expected, added.Name, StringComparison.Ordinal);
        await WaitAsync(added.TorrentId, TorrentState.Ready);
    }

    [Fact]
    public async Task EveryUsedResolutionIsAddedIfItExists()
    {
        var added = await _adder.AddBestAsync(new ReleaseQuery(_movie, null, null), [1080, 2160, 576], null, [], false, null, default);
        Assert.Equal([1080, 2160], added.Select(a => a.Request!.Resolution));
        await WaitAsync(added[0].TorrentId, TorrentState.Ready);
        await WaitAsync(added[1].TorrentId, TorrentState.Ready);
    }

    [Fact]
    public async Task AccountProblemStopsTheSearchForAnotherRelease()
    {
        _fake.Outage = true;
        await Assert.ThrowsAsync<DebridException>(() => _adder.AddBestAsync(new ReleaseQuery(_movie, null, null), [1080], null, [], false, null, default));
        Assert.Empty(_adder.List());
    }

    [Fact]
    public async Task AdditionsFromOlderVersionsAreRead()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        await File.WriteAllTextAsync(StatePath, """{"A":{"TorrentId":"A","Name":"X.1080p","Pick":{"Title":"X","Year":1999,"IsShow":false,"Season":null,"Episode":null},"Added":"2026-01-01T00:00:00+00:00","State":2,"Percent":100,"Problem":null,"IsOurs":true}}""");
        var old = Assert.Single(_adder.List());
        Assert.Equal((TorrentState.Ready, null, null), (old.State, old.Request, old.Preferred));
        await Assert.ThrowsAsync<BrowseException>(() => _adder.AddAnotherAsync("A", null, default));
    }

    [Fact]
    public async Task UselessReleaseIsDeletedAgain()
    {
        var archive = await AddAsync(await FindAsync(_movie), "480p");
        Assert.Contains("no video", (await WaitAsync(archive.TorrentId, TorrentState.Failed)).Problem);
        _fake.BreakMagnets = true;
        var broken = await AddAsync(await FindAsync(_movie), "1080p");
        await WaitAsync(broken.TorrentId, TorrentState.Failed);
        Assert.Equal(2, _fake.Requests.Count(r => r.Method == "DELETE"));
        Assert.Empty(_adder.GetPicks());
        Assert.Equal(0, _readyCalls);
    }

    [Fact]
    public async Task UnfinishedAdditionContinuesAfterARestart()
    {
        _fake.Outage = false;
        var result = await FindAsync(_movie);
        var added = await AddAsync(result, "1080p");
        _adder.Dispose();
        await Task.Delay(50);
        var saved = await File.ReadAllTextAsync(StatePath);
        Assert.DoesNotContain("magnet:", saved, StringComparison.Ordinal);

        _adder = CreateAdder();
        _adder.Resume();
        await WaitAsync(added.TorrentId, TorrentState.Ready);
    }

    [Fact]
    public async Task OutageWhileFollowingIsSurvived()
    {
        var added = await AddAsync(await FindAsync(_movie), "1080p");
        _fake.Outage = true;
        await Task.Delay(100);
        _fake.Outage = false;
        await WaitAsync(added.TorrentId, TorrentState.Ready);
    }

    [Theory]
    [InlineData("1080p", "magnet")]
    [InlineData("2160p", "file")]
    public async Task TorznabLinksAreFetchedByTheServer(string quality, string kind)
    {
        _sources[0] = Root + "/torznab/api?apikey=source-key";
        var result = await FindAsync(_movie);

        // The other title and the link to another server are gone.
        Assert.Equal(["2160p", "1080p", "576p"], result.Releases.Select(r => r.Quality.Split(' ')[0]));
        Assert.Contains(_fake.Searches, s => s.Contains("t=search&q=Fake%20Movie%201999&cat=2000", StringComparison.Ordinal));
        var added = await AddAsync(result, quality);
        await WaitAsync(added.TorrentId, TorrentState.Ready);
        Assert.Contains(_fake.Requests, r => r.Path.Contains("/torznab/" + kind, StringComparison.Ordinal));
    }

    [Fact]
    public async Task SourceCannotSendTheServerElsewhere()
    {
        _sources[0] = Root + "/torznab/api?apikey=source-key";
        var error = await Assert.ThrowsAsync<BrowseException>(async () => await AddAsync(await FindAsync(_movie), "576p"));
        Assert.Contains("another server", error.Message);
    }

    [Fact]
    public async Task ProblemsNeverHoldKeysOrAddresses()
    {
        _sources.Clear();
        Assert.Contains("No release source", Assert.Single((await FindAsync(_movie)).Problems));
        _sources.AddRange([Root + "/torznab/api?apikey=secret-key", Root + "/links/manifest.json", Root + "/secret-path/manifest.json", "secret", "http://127.0.0.1:1/api?apikey=secret", Root + "/addon/manifest.json"]);
        var result = await FindAsync(_movie);
        Assert.Equal(5, result.Problems.Count);
        Assert.Equal(4, result.Releases.Count);
        Assert.DoesNotContain("secret", string.Join(' ', result.Problems), StringComparison.Ordinal);
        Assert.DoesNotContain("source-key", string.Join(' ', result.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyRecentSearchResultsCanBeAdded()
    {
        await Assert.ThrowsAsync<BrowseException>(() => _adder.AddAsync("magnet:?xt=urn:btih:" + new string('a', 40), null, false, null, default));
        var result = await FindAsync(_movie);
        _time.Now += TimeSpan.FromHours(2);
        await Assert.ThrowsAsync<BrowseException>(() => AddAsync(result, "1080p"));
    }

    [Fact]
    public async Task CatalogueReadsListsAndTitles()
    {
        var requests = new List<string>();
        using var client = new HttpClient(new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri);
            return request.RequestUri.AbsolutePath.StartsWith("/meta", StringComparison.Ordinal)
                ? """{"meta":{"id":"tt0000002","name":"Show","releaseInfo":"1959–1964","poster":"http://plain/x","videos":[{"season":1,"episode":2,"name":"B"},{"season":1,"episode":1,"name":"A"},{"season":0,"episode":0}]}}"""
                : """{"metas":[{"id":"tt0000001","name":"Movie","releaseInfo":"1999","poster":"https://p/x"},{"id":"../x","name":"Bad"},{"id":"tt0000003"}]}""";
        }));
        var catalog = new CinemetaCatalog(client, new Uri("https://catalog.test/"));
        Assert.Equal(new CatalogItem("tt0000001", "Movie", "1999", "https://p/x"), Assert.Single(await catalog.ListAsync(false, "a/b?c", 0, default)));
        await catalog.ListAsync(true, null, 50, default);
        var title = await catalog.GetTitleAsync(true, "tt0000002", default);
        Assert.Equal((1959, null), (title.Year, title.Poster));
        Assert.Equal([new CatalogEpisode(1, 1, "A"), new CatalogEpisode(1, 2, "B")], title.Episodes);
        await Assert.ThrowsAsync<BrowseException>(() => catalog.GetTitleAsync(true, "tt1/../../x", default));
        Assert.Equal(["https://catalog.test/catalog/movie/top/search=a%2Fb%3Fc.json", "https://catalog.test/catalog/series/top/skip=50.json", "https://catalog.test/meta/series/tt0000002.json"], requests);
    }

    [Theory]
    [InlineData("Star.Rangers.S02.1080p.WEB", "Star Rangers", 2, null)]
    [InlineData("Star Rangers (2005) Season 3 Complete 1080p", "Star Rangers", 3, null)]
    [InlineData("Star.Rangers.S01-S06.COMPLETE.1080p", "Star Rangers", -1, null)]
    [InlineData("Star Rangers Season 1-4 2160p", "Star Rangers", -1, null)]
    [InlineData("Star.Rangers.S02E05.1080p", "Star Rangers", 2, 5)]
    [InlineData("Silver.Harbor.2016.1080p", "Silver Harbor", null, null)]
    public void ReadsReleaseNamesWithoutFiles(string name, string title, int? season, int? episode)
    {
        var match = ReleaseMatcher.MatchName(name)!;
        Assert.Equal((title, season, episode), (match.Title, match.Season, match.Episode));
    }

    [Fact]
    public void PickCorrectsASingleUnreadableFileButNotACollection()
    {
        var file = new DebridFile("rd-A-1", "/x.mkv", 1);
        var episode = PickedTitle.Apply(new("Show", 2001, true, 2, 3), "Odd name 1080p", [(file, null)]).Single().Match;
        Assert.Equal(new MediaMatch("Show", 2001, 2, 3, null, "1080p"), episode);
        var parsed = new MediaMatch("One", 1990, null, null, null, string.Empty);
        Assert.All(PickedTitle.Apply(new("Two", 1991, false, null, null), "Pack", [(file, parsed), (file, parsed)]), f => Assert.Equal(parsed, f.Match));
    }

    private ReleaseAdder CreateAdder(IDebridAdder? debrid = null, Func<bool>? selectSubtitles = null) => new(
        debrid ?? _provider,
        _search,
        new TorrentFetcher(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })),
        _sorter,
        StatePath,
        () => Interlocked.Increment(ref _readyCalls),
        TimeSpan.FromMilliseconds(20),
        NullLogger.Instance,
        () => _language,
        selectSubtitles);

    private Task<SearchResult> FindAsync(CatalogTitle title, int? season = null, int? episode = null) => _search.FindAsync(new ReleaseQuery(title, season, episode), default);

    private Task<AddedRelease> AddAsync(SearchResult result, string name, LibraryChoice? library = null) => _adder.AddAsync(result.Releases.First(r => r.Name.Contains(name, StringComparison.Ordinal)).Id, library, false, null, default);

    private async Task<AddedRelease> WaitAsync(string torrentId, TorrentState state)
    {
        for (var i = 0; i < 250; i++)
        {
            if (_adder.List().FirstOrDefault(a => a.TorrentId == torrentId) is { } added && added.State == state)
            {
                await Task.Delay(20);
                return added;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"Not {state}: {_adder.List().FirstOrDefault(a => a.TorrentId == torrentId)}");
    }

    private async Task<AddedRelease> WaitForNameAsync(string name)
    {
        for (var i = 0; i < 250; i++)
        {
            if (_adder.List().FirstOrDefault(a => a.Name.Contains(name, StringComparison.Ordinal)) is { } added)
            {
                return await WaitAsync(added.TorrentId, TorrentState.Ready);
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("Not added: " + name);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply(request)) });
    }
}
