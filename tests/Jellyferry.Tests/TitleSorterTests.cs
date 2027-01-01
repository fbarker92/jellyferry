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
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>Runs the real sync with an invented account and catalogue.</summary>
public sealed class TitleSorterTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly Account _account = new();
    private readonly Catalogue _catalogue = new();
    private readonly HashSet<string> _active = ["Movies", "Shows", "Anime", "Anime Movies"];
    private readonly ManualTime _time = new();
    private TitleSorter _sorter;

    public TitleSorterTests()
    {
        _sorter = CreateSorter();
        _catalogue.Add(true, "tt0000001", "Paper Dragons", "1999-", "Animation", "Japan, United States");
        _catalogue.Add(true, "tt0000002", "Paper Dragons", "2023-", "Adventure", "United States, Japan");
        _catalogue.Add(true, "tt0000003", "Robot Cars", "1984-1987", "Animation", "United States, Japan");
        _catalogue.Add(false, "tt0000004", "Cloud Garden", "2001", "Animation", "Japan");
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task SortsAnimeFromTheRest()
    {
        _account.Add("Paper.Dragons.1999.S01E01.1080p", "Paper.Dragons.2023.S01E01.1080p", "Robot.Cars.S01E01.720p", "Cloud.Garden.2001.1080p", "Unknown.Movie.2004.1080p");
        await SyncAsync();
        Assert.Equal(["Anime Movies/Cloud Garden (2001)", "Anime/Paper Dragons (1999)", "Movies/Unknown Movie (2004)", "Shows/Paper Dragons (2023)", "Shows/Robot Cars"], Titles());

        // Known titles are not looked up again, not even after a restart.
        var requests = _catalogue.Requests;
        _sorter = CreateSorter();
        Assert.Equal((0, 0), await SyncAsync());
        Assert.Equal(requests, _catalogue.Requests);
    }

    [Fact]
    public async Task WithoutAYearTheReleaseStyleDecides()
    {
        _account.Add("Paper.Dragons.S01E01.1080p", "[Subs] Missing Show - 07 (1080p) [5DAC9CC1]", "[ www.site.test ] Other.Show.S01E02.720p");
        await SyncAsync();
        Assert.Equal(["Anime/Missing Show", "Shows/Other Show", "Shows/Paper Dragons"], Titles());

        // Guesses are checked again later.
        _catalogue.Add(true, "tt0000009", "Other Show", "2020-", "Animation", "Japan");
        await SyncAsync();
        Assert.Contains("Shows/Other Show", Titles());
        _time.Now += TimeSpan.FromDays(8);
        await SyncAsync();
        Assert.Contains("Anime/Other Show", Titles());
    }

    [Fact]
    public async Task NothingMovesOrIsLookedUpWithoutAnAnimeLibrary()
    {
        _active.Remove("Anime");
        _active.Remove("Anime Movies");
        _account.Add("Paper.Dragons.1999.S01E01.1080p", "Cloud.Garden.2001.1080p");
        await SyncAsync();
        Assert.Equal(["Movies/Cloud Garden (2001)", "Shows/Paper Dragons (1999)"], Titles());
        Assert.Equal(0, _catalogue.Requests);

        _active.Add("Anime");
        Assert.Equal((1, 1), await SyncAsync());
        Assert.Equal(["Anime/Paper Dragons (1999)", "Movies/Cloud Garden (2001)"], Titles());
    }

    [Fact]
    public async Task ChoiceWinsAndMovesTheWholeTitle()
    {
        _account.Add("Paper.Dragons.1999.S01E01.1080p", "Paper.Dragons.1999.S01E01.720p", "Paper.Dragons.1999.S01E02.1080p");
        await SyncAsync();
        var title = Assert.Single(_sorter.List());
        Assert.Equal((LibraryChoice.Automatic, true, "Anime"), (title.Choice, title.IsAnime, title.Folder));

        Assert.True(_sorter.Set(title.Title, LibraryChoice.Standard));
        Assert.False(_sorter.Set(title.Title, LibraryChoice.Standard));
        _sorter = CreateSorter();
        Assert.Equal((3, 3), await SyncAsync());
        Assert.Equal(["Shows/Paper Dragons (1999)"], Titles());
        Assert.True(Directory.Exists(Path.Combine(_root, "library", "Anime")));

        // New episodes follow, and the way back works too.
        _account.Add("Paper.Dragons.1999.S01E03.1080p");
        Assert.Equal((1, 0), await SyncAsync());
        _sorter.Set(title.Title, LibraryChoice.Automatic);
        Assert.Equal((4, 4), await SyncAsync());
        Assert.Equal(["Anime/Paper Dragons (1999)"], Titles());
    }

    [Fact]
    public async Task ChoiceSurvivesAYearThatAppearsLater()
    {
        _account.Add("Robot.Cars.S01E01.720p");
        await SyncAsync();
        _sorter.Set(new LibraryTitle(true, "Robot Cars", null), LibraryChoice.Anime);
        _account.Add("Robot.Cars.1984.S01E02.720p");
        await SyncAsync();
        Assert.Equal(["Anime/Robot Cars (1984)"], Titles());
        Assert.Single(_sorter.List());
    }

    [Fact]
    public async Task CatalogueOutageKeepsEverythingInPlace()
    {
        _account.Add("Paper.Dragons.1999.S01E01.1080p");
        await SyncAsync();
        _catalogue.IsDown = true;
        _account.Add("Cloud.Garden.2001.1080p", "A.Movie.2001.1080p", "B.Movie.2001.1080p", "C.Movie.2001.1080p", "D.Movie.2001.1080p");
        var requests = _catalogue.Requests;
        await SyncAsync();
        Assert.Equal(3, _catalogue.Requests - requests);
        Assert.Contains("Anime/Paper Dragons (1999)", Titles());
        Assert.Contains("Movies/Cloud Garden (2001)", Titles());

        _catalogue.IsDown = false;
        await SyncAsync();
        Assert.Contains("Anime Movies/Cloud Garden (2001)", Titles());
    }

    private TitleSorter CreateSorter() => new(
        new CinemetaCatalog(new HttpClient(_catalogue), new Uri("https://catalog.test/")),
        Path.Combine(_root, "state", "titles.json"),
        TimeSpan.Zero,
        _time,
        NullLogger.Instance);

    private async Task<(int Written, int Removed)> SyncAsync()
    {
        var sync = new LibrarySync([_account], new LibraryFolder(Path.Combine(_root, "library")), Path.Combine(_root, "state", "torrents.json"), id => $"http://x/Jellyferry/Stream/{id}?sig=x", TimeSpan.Zero, NullLogger.Instance, null, _sorter, _active);
        var result = await sync.RunAsync(new Progress<double>(), default);
        return (result.Written, result.Removed);
    }

    private List<string> Titles() => Directory.GetFiles(Path.Combine(_root, "library"), "*.strm", SearchOption.AllDirectories)
        .Select(f => LibraryPlan.GetTitleFolder(Path.GetRelativePath(Path.Combine(_root, "library"), f).Replace('\\', '/')))
        .Distinct()
        .Order(StringComparer.Ordinal)
        .ToList();

    private sealed class Account : IDebridProvider
    {
        public DebridService Service => DebridService.RealDebrid;

        private readonly List<string> _names = [];

        public void Add(params string[] names) => _names.AddRange(names);

        public Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DebridTorrent>>(_names.Select((n, i) => new DebridTorrent("T" + i, n, 1)).ToList());

        public Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DebridFile>>([new DebridFile(FileId.Create(torrentId, 1), "/" + _names[int.Parse(torrentId[1..])] + ".mkv", 1_000_000_000)]);

        public Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Catalogue : HttpMessageHandler
    {
        private readonly List<(bool IsShow, string Id, string Name, string Year, string Genre, string Country)> _titles = [];

        public int Requests { get; private set; }

        public bool IsDown { get; set; }

        public void Add(bool isShow, string id, string name, string year, string genre, string country) => _titles.Add((isShow, id, name, year, genre, country));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            var found = _titles.Where(t => path.Contains(t.IsShow ? "/series/" : "/movie/", StringComparison.Ordinal))
                .Where(t => path.EndsWith(t.Id + ".json", StringComparison.Ordinal) || path.EndsWith("search=" + t.Name + ".json", StringComparison.Ordinal))
                .Select(t => $$"""{"id":"{{t.Id}}","name":"{{t.Name}}","releaseInfo":"{{t.Year}}","genres":["{{t.Genre}}"],"country":"{{t.Country}}"}""")
                .ToList();
            var body = path.StartsWith("/meta", StringComparison.Ordinal) ? "{\"meta\":" + found.Single() + "}" : "{\"metas\":[" + string.Join(',', found) + "]}";
            return Task.FromResult(new HttpResponseMessage(IsDown ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
