using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>Runs the real sync with corrections, hidden titles and both modes.</summary>
public sealed class TitleFixerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly Account _account = new();
    private readonly Dictionary<string, PickedTitle> _picks = [];
    private TitleFixer _fixer = null!;
    private TitleSorter _sorter = null!;
    private readonly ManualTime _time = new();
    private bool _onlyPicked;
    private TimeSpan _removalDelay;

    public TitleFixerTests() => Restart();

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task CorrectedTitleCoversLaterReleasesAndSurvivesARestart()
    {
        _account.Add("A", "Str.Rangers.S01E01.1080p");
        await SyncAsync();
        Assert.Equal((true, true), Fix(Show("Str Rangers", null), Show("Star Rangers", 2005)));
        _account.Add("B", "Str.Rangers.S01E02.1080p");
        Restart();
        await SyncAsync();
        Assert.Equal(["Shows/Star Rangers (2005)/Season 01/Star Rangers (2005) S01E01 [1080p].strm", "Shows/Star Rangers (2005)/Season 01/Star Rangers (2005) S01E02 [1080p].strm"], Files());
        Assert.Equal(Show("Star Rangers", 2005), Assert.Single(_fixer.ListFixed()));
        Assert.Equal(0, (await SyncAsync()).Written);

        Assert.True(_fixer.Undo(Show("Star Rangers", 2005)));
        await SyncAsync();
        Assert.Equal(["Shows/Str Rangers"], Titles());
        Assert.False(_fixer.Undo(Show("Str Rangers", null)));
    }

    [Fact]
    public async Task CorrectionMergesWithTheRightTitleAndUndoSeparatesThemAgain()
    {
        _account.Add("A", "Comit.1990.1080p");
        _account.Add("B", "Comet.1990.720p");
        await SyncAsync();
        Fix(Movie("Comit", 1990), Movie("Comet", 1990));
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1990)/Comet (1990) - 1080p.strm", "Movies/Comet (1990)/Comet (1990) - 720p.strm"], Files());

        // Correcting the result again replaces the first correction instead of building a chain.
        Fix(Movie("Comet", 1990), Movie("Comet", 1991));
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1991)"], Titles());
        Assert.True(_fixer.Undo(Movie("Comet", 1991)));
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1990)", "Movies/Comit (1990)"], Titles());
    }

    [Fact]
    public async Task CorrectionFollowsAYearThatDisappears()
    {
        _account.Add("A", "Comet.1990.1080p");
        _account.Add("B", "Comet.720p");
        await SyncAsync();
        Fix(Movie("Comet", 1990), Movie("Comet Rising", 1992));
        _account.Remove("A");
        await SyncAsync();
        await SyncAsync();
        Assert.Equal(["Movies/Comet Rising (1992)"], Titles());
        Assert.True(_fixer.Undo(Movie("Comet Rising", 1992)));
        await SyncAsync();
        Assert.Equal(["Movies/Comet"], Titles());

        // Another movie of the same name is not the corrected one.
        Fix(Movie("Comet", null), Movie("Comet Rising", 1992));
        _account.Add("C", "Comet.2010.1080p");
        _account.Add("D", "Comet.2020.1080p");
        await SyncAsync();
        Assert.Equal(["Movies/Comet (2010)", "Movies/Comet (2020)", "Movies/Comet Rising (1992)"], Titles());
    }

    [Fact]
    public async Task OneFileCanMoveOnItsOwnAndKeepsItWhenTheTorrentIsAddedAgain()
    {
        _account.Add("A", "Star.Rangers.S01", "Star.Rangers.S01E01.mkv", "Star.Rangers.S01E02.mkv");
        await SyncAsync();
        var second = _fixer.ListFiles(Show("Star Rangers", null))[1];
        Assert.Equal((true, false), _fixer.Fix(Show("Star Rangers", null), Show("Moon Rangers", 1999), [new FileNumber(second.Id, 3, 7)]));
        await SyncAsync();
        string[] expected = ["Shows/Moon Rangers (1999)/Season 03/Moon Rangers (1999) S03E07.strm", "Shows/Star Rangers/Season 01/Star Rangers S01E01.strm"];
        Assert.Equal(expected, Files());

        _account.Remove("A");
        _account.Add("B", "Star.Rangers.S01", "Star.Rangers.S01E01.mkv", "Star.Rangers.S01E02.mkv");
        await SyncAsync();
        await SyncAsync();
        Assert.Equal(expected, Files());
    }

    [Fact]
    public async Task WholeTitleCanMoveWithSomeNewNumbers()
    {
        _account.Add("A", "Str.Rangers.S01", "Str.Rangers.S01E01.mkv", "Str.Rangers.S01E99.mkv");
        await SyncAsync();
        var files = _fixer.ListFiles(Show("Str Rangers", null));
        _fixer.Fix(Show("Str Rangers", null), Show("Star Rangers", null), [new FileNumber(files[0].Id, 1, 1), new FileNumber(files[1].Id, 1, 2)]);
        _account.Add("B", "Str.Rangers.S01E03");
        await SyncAsync();
        Assert.Equal([1, 2, 3], _fixer.ListFiles(Show("Star Rangers", null)).Select(f => f.Episode!.Value));
        Assert.Equal(["Shows/Star Rangers"], Titles());
    }

    [Fact]
    public async Task UnrecognisedFileGetsATitle()
    {
        _account.Add("A", "Star Rangers S01 720p", "Star Rangers S01.mkv");
        Assert.Single((await SyncAsync()).Unmatched);
        var file = Assert.Single(_fixer.ListFiles(null));
        Assert.Equal((true, false), _fixer.Fix(null, Show("Star Rangers", 2005), [new FileNumber(file.Id, 0, 1)]));
        Assert.Empty((await SyncAsync()).Unmatched);
        Assert.Equal(["Shows/Star Rangers (2005)/Season 00/Star Rangers (2005) S00E01 [720p].strm"], Files());
        Assert.Empty(_fixer.ListFiles(null));
        Assert.True(_fixer.Undo(Show("Star Rangers", 2005)));
        Assert.Single((await SyncAsync()).Unmatched);
    }

    [Fact]
    public async Task MovieCanBecomeAnEpisode()
    {
        _account.Add("A", "Star Rangers Pilot 2005 1080p");
        await SyncAsync();
        var title = Assert.Single(_sorter.List()).Title;
        Assert.False(title.IsShow);
        _fixer.Fix(title, Show("Star Rangers", 2005), [new FileNumber(_fixer.ListFiles(title)[0].Id, 1, 1)]);
        await SyncAsync();
        Assert.Equal(["Shows/Star Rangers (2005)/Season 01/Star Rangers (2005) S01E01 [1080p].strm"], Files());
    }

    [Fact]
    public async Task ChosenSpellingWinsOverTheOneInUse()
    {
        _account.Add("A", "star.rangers.S01E01");
        await SyncAsync();
        Fix(Show("star rangers", null), Show("Star Rangers", null));
        await SyncAsync();
        Assert.Equal(["Shows/Star Rangers/Season 01/Star Rangers S01E01.strm"], Files());
    }

    [Fact]
    public async Task PickedTitleIsNotCaughtByACorrection()
    {
        _account.Add("A", "Comet.1080p");
        await SyncAsync();
        Fix(Movie("Comet", null), Movie("Comet Rising", 2010));
        _account.Add("B", "Comet.720p");
        _picks["B"] = new PickedTitle("Comet", 1990, false, null, null);
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1990)", "Movies/Comet Rising (2010)"], Titles());

        // A pick can be corrected too.
        Fix(Movie("Comet", 1990), Movie("Comet", 1991));
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1991)", "Movies/Comet Rising (2010)"], Titles());
    }

    [Fact]
    public async Task UnknownFilesAreRefused()
    {
        _account.Add("A", "Comet.1990.1080p");
        await SyncAsync();
        Assert.Equal((false, false), _fixer.Fix(Movie("Comet", 1990), Movie("X", null), [new FileNumber("rd-Z-1", null, null)]));
        Assert.Equal((false, false), _fixer.Fix(Movie("Other", 1990), Movie("X", null), [new FileNumber("rd-A-1", null, null)]));
        Assert.Equal((false, false), _fixer.Fix(Movie("Comet", 1990), Movie("X", null), []));
    }

    [Fact]
    public async Task HiddenTitleLeavesAndComesBack()
    {
        _account.Add("A", "Comet.1990.1080p");
        _account.Add("B", "Star.Rangers.S01E01");
        await SyncAsync();
        _sorter.Set(Movie("Comet", 1990), null, isWanted: false);
        var result = await SyncAsync();
        Assert.Equal((0, 1, 1, 1), (result.Written, result.Removed, result.Total, result.Hidden));

        // Hidden titles stay listed, and new versions of them are hidden too.
        _account.Add("C", "Comet.1990.2160p");
        Restart();
        Assert.Equal(0, (await SyncAsync()).Written);
        Assert.False(_sorter.List().Single(t => !t.Title.IsShow).IsShown);
        _sorter.Set(Movie("Comet", 1990), null, isWanted: true);
        Assert.Equal(2, (await SyncAsync()).Written);
        Assert.All(_sorter.List(), t => Assert.True(t.IsShown));
    }

    [Fact]
    public async Task OnlyPickedShowsPicksAndChosenTitles()
    {
        _account.Add("A", "Comet.1990.1080p");
        _account.Add("B", "Paper.Moon.1988.1080p");
        _account.Add("C", "Glass.River.1999.1080p");
        _picks["A"] = new PickedTitle("Comet", 1990, false, null, null);
        _onlyPicked = true;
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1990)"], Titles());
        Assert.Equal(3, _sorter.List().Count);
        _sorter.Set(Movie("Paper Moon", 1988), null, isWanted: true);
        await SyncAsync();
        Assert.Equal(["Movies/Comet (1990)", "Movies/Paper Moon (1988)"], Titles());

        // The pick is remembered even if the list of additions is lost.
        _picks.Clear();
        Assert.Equal(0, (await SyncAsync()).Removed);
        _onlyPicked = false;
        await SyncAsync();
        Assert.Equal(3, Titles().Length);
    }

    [Fact]
    public async Task SyncsInQuickSuccessionDoNotRemoveAMissingTorrent()
    {
        _account.Add("A", "Comet.1990.1080p");
        _account.Add("B", "Paper.Moon.1988.1080p");
        await SyncAsync();
        _account.Remove("A");
        _removalDelay = TimeSpan.FromMinutes(15);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(0, (await SyncAsync()).Removed);
        }

        _time.Now += TimeSpan.FromMinutes(16);
        Assert.Equal(1, (await SyncAsync()).Removed);
    }

    [Fact]
    public async Task OutageDoesNotForgetWhatIsHidden()
    {
        _account.Add("A", "Comet.1990.1080p");
        await SyncAsync();
        _sorter.Set(Movie("Comet", 1990), null, isWanted: false);
        await SyncAsync();
        _account.IsDown = true;
        await Assert.ThrowsAsync<DebridException>(SyncAsync);
        _account.IsDown = false;
        Assert.Equal((0, 1), ((await SyncAsync()).Written, _sorter.List().Count));
    }

    private static LibraryTitle Show(string name, int? year) => new(true, name, year);

    private static LibraryTitle Movie(string name, int? year) => new(false, name, year);

    private (bool IsFound, bool IsWhole) Fix(LibraryTitle from, LibraryTitle to)
        => _fixer.Fix(from, to, _fixer.ListFiles(from).Select(f => new FileNumber(f.Id, f.Season, f.Episode)).ToList());

    private void Restart()
    {
        _fixer = new TitleFixer(Path.Combine(_root, "state", "fixes.json"), NullLogger.Instance);
        _sorter = new TitleSorter(new CinemetaCatalog(new HttpClient(), new Uri("https://catalog.test/")), Path.Combine(_root, "state", "titles.json"), TimeSpan.Zero, TimeProvider.System, NullLogger.Instance);
    }

    private Task<SyncResult> SyncAsync() => new LibrarySync(
        [_account],
        new LibraryFolder(Path.Combine(_root, "library")),
        Path.Combine(_root, "state", "torrents.json"),
        id => $"http://x/Jellyferry/Stream/{id}?sig=x",
        TimeSpan.Zero,
        NullLogger.Instance,
        _picks,
        _sorter,
        null,
        _fixer,
        _onlyPicked,
        _removalDelay,
        _time).RunAsync(new Progress<double>(), default);

    private string[] Files() => Directory.GetFiles(Path.Combine(_root, "library"), "*.strm", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Path.Combine(_root, "library"), f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    private string[] Titles() => Files().Select(LibraryPlan.GetTitleFolder).Distinct().ToArray();

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Account : IDebridProvider
    {
        public DebridService Service => DebridService.RealDebrid;

        private readonly Dictionary<string, (string Name, string[] Files)> _torrents = [];

        public bool IsDown { get; set; }

        public void Add(string id, string name, params string[] files) => _torrents[id] = (name, files.Length == 0 ? [name + ".mkv"] : files);

        public void Remove(string id) => _torrents.Remove(id);

        public Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
            => IsDown ? throw new DebridException("down") : Task.FromResult<IReadOnlyList<DebridTorrent>>(_torrents.Select(t => new DebridTorrent(t.Key, t.Value.Name, 1)).ToList());

        public Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<DebridFile>>(_torrents[torrentId].Files.Select((f, i) => new DebridFile(FileId.Create(torrentId, i + 1), "/" + f.TrimStart('/'), 1_000_000_000)).ToList());

        public Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
