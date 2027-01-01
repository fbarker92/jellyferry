using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

public sealed class LibrarySyncTests : IDisposable
{
    private const string Movie = "Movies/Silver Harbor (2016)/Silver Harbor (2016) - 1080p BluRay.strm";
    private readonly string _root = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly StubAccount _account = new();
    private readonly List<StubAccount> _others = [];
    private readonly Dictionary<string, PickedTitle> _picks = [];
    private StubAccount? _removed;
    private string _host = "http://127.0.0.1:8096";

    public LibrarySyncTests()
    {
        _account.Add("A", "Silver.Harbor.2016.1080p.BluRay");
        _account.Add("B", "Star.Rangers.S01", "Star.Rangers.S01E01.720p.mkv", "Star.Rangers.S01E02.720p.mkv");
    }

    private string State => Path.Combine(_root, "state", "torrents.json");

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task FirstSyncWritesAndSecondChangesNothing()
    {
        var first = await SyncAsync();
        Assert.Equal((3, 0, 3), (first.Written, first.Removed, first.Total));
        Assert.Equal(
            [Movie, "Shows/Star Rangers/Season 01/Star Rangers S01E01 [720p].strm", "Shows/Star Rangers/Season 01/Star Rangers S01E02 [720p].strm"],
            Files());
        Assert.Equal("http://127.0.0.1:8096/Jellyferry/Stream/rd-A-1?sig=x", File.ReadAllText(Path.Combine(_root, "lib", Movie)));
        Assert.Equal(2, first.ChangedFolders.Count);

        var before = Times();
        _account.FileRequests = 0;
        var second = await SyncAsync();
        Assert.Equal((0, 0, 3), (second.Written, second.Removed, second.Total));
        Assert.Empty(second.ChangedFolders);
        Assert.Equal(before, Times());
        Assert.Equal(0, _account.FileRequests);
    }

    [Fact]
    public async Task OnlyNewTorrentsAreRead()
    {
        await SyncAsync();
        _account.FileRequests = 0;
        _account.Add("C", "Paper Moon (1988) 1080p");
        Assert.Equal(1, (await SyncAsync()).Written);
        Assert.Equal(1, _account.FileRequests);
    }

    [Fact]
    public async Task OutageRemovesNothing()
    {
        await SyncAsync();
        var before = Files();
        _account.ListFails = true;
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<DebridException>(SyncAsync);
        }

        _account.ListFails = false;
        var torrents = _account.Torrents.ToList();
        _account.Torrents.Clear();
        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<DebridException>(SyncAsync);
        }

        Assert.Equal(before, Files());
        _account.Torrents.AddRange(torrents);
        Assert.Equal(0, (await SyncAsync()).Written);
    }

    [Fact]
    public async Task MissingTorrentIsRemovedAtTheSecondSyncOnly()
    {
        await SyncAsync();
        var torrent = _account.Torrents[0];
        _account.Torrents.RemoveAt(0);
        Assert.Equal(0, (await SyncAsync()).Removed);

        // It came back, so the count starts again.
        _account.Torrents.Add(torrent);
        await SyncAsync();
        _account.Torrents.Remove(torrent);
        Assert.Equal(0, (await SyncAsync()).Removed);
        Assert.Equal(1, (await SyncAsync()).Removed);
        Assert.Equal(2, Files().Length);
        Assert.False(Directory.Exists(Path.Combine(_root, "lib", "Movies", "Silver Harbor (2016)")));
        Assert.True(Directory.Exists(Path.Combine(_root, "lib", "Movies")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostStateDuringAnOutageRemovesNothing(bool damaged)
    {
        await SyncAsync();
        var before = Files();
        if (damaged)
        {
            await File.WriteAllTextAsync(State, "{ nonsense");
        }
        else
        {
            File.Delete(State);
        }

        _account.FilesFail = true;
        for (var i = 0; i < 3; i++)
        {
            var result = await SyncAsync();
            Assert.Equal((0, 0, 3, 2), (result.Written, result.Removed, result.Total, result.UnreadTorrents));
        }

        Assert.Equal(before, Files());
        _account.FilesFail = false;
        Assert.Equal(0, (await SyncAsync()).Written);
    }

    [Fact]
    public async Task NewVersionDoesNotReplaceAnUnreadOne()
    {
        await SyncAsync();
        File.Delete(State);
        _account.Unreadable.Add("A");
        _account.Add("C", "Silver Harbor (2016) 1080p BluRay GRP");
        await SyncAsync();
        Assert.Contains("rd-A-1", File.ReadAllText(Path.Combine(_root, "lib", Movie)), StringComparison.Ordinal);
        Assert.Contains(Movie.Replace("BluRay.", "BluRay 2.", StringComparison.Ordinal), Files());
    }

    [Fact]
    public async Task ReadingStopsWhenEverythingFails()
    {
        for (var i = 0; i < 20; i++)
        {
            _account.Add("X" + i, $"Film {i} (2000)");
        }

        _account.FilesFail = true;
        await SyncAsync();
        Assert.Equal(5, _account.FileRequests);
    }

    [Fact]
    public async Task PackedTorrentIsAskedForOnlyOnce()
    {
        _account.Packed.Add("A");
        Assert.Equal(2, (await SyncAsync()).Written);
        _account.FileRequests = 0;
        await SyncAsync();
        Assert.Equal(0, _account.FileRequests);
    }

    [Fact]
    public async Task ChangedServerAddressRewritesEveryFile()
    {
        await SyncAsync();
        _host = "http://127.0.0.1:9000/base";
        Assert.Equal(3, (await SyncAsync()).Written);
        Assert.All(Files(), f => Assert.StartsWith(_host, File.ReadAllText(Path.Combine(_root, "lib", f)), StringComparison.Ordinal));
    }

    [Fact]
    public async Task OtherFilesAreNeverTouched()
    {
        await SyncAsync();
        var own = Path.Combine(_root, "lib", "Movies", "Silver Harbor (2016)", "own.strm");
        await File.WriteAllTextAsync(own, "http://example.com/a.mkv");
        _account.Torrents.RemoveAt(0);
        await SyncAsync();
        Assert.Equal(1, (await SyncAsync()).Removed);
        Assert.True(File.Exists(own));
    }

    [Fact]
    public async Task VersionsShareAFolderAndDuplicatesAreMerged()
    {
        _account.Add("C", "Silver Harbor (2016) 2160p Remux");
        _account.Add("D", "Silver.Harbor.1080p.BluRay.GRP");
        _account.Add("E", "Silver.Harbor.2016.1080p.BluRay");
        await SyncAsync();
        Assert.Equal(
            [Movie.Replace("BluRay.", "BluRay 2.", StringComparison.Ordinal), Movie, Movie.Replace("1080p BluRay", "2160p Remux", StringComparison.Ordinal)],
            Files().Where(f => f.StartsWith("Movies", StringComparison.Ordinal)));
        Assert.Equal(0, (await SyncAsync()).Written);

        // When a merged duplicate's torrent goes, the other one takes over the same name.
        _account.Torrents.RemoveAll(t => t.Id == "A");
        await SyncAsync();
        await SyncAsync();
        Assert.Contains("rd-E-1", File.ReadAllText(Path.Combine(_root, "lib", Movie)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KnownVersionKeepsItsNameWhenAnotherIsAdded()
    {
        _account.Torrents.Clear();
        _account.Add("M", "Silver.Harbor.2016.1080p.BluRay.one");
        await SyncAsync();
        _account.Add("A0", "Silver.Harbor.2016.1080p.BluRay.two");
        Assert.Equal(1, (await SyncAsync()).Written);
        Assert.Contains("rd-M-1", File.ReadAllText(Path.Combine(_root, "lib", Movie)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShowSpellingsAreMergedButDifferentYearsAreNot()
    {
        _account.Torrents.Clear();
        _account.Add("A", "Star-Rangers.S01E01.1080p");
        _account.Add("B", "Star Rangers (2005) S01E02 1080p");
        _account.Add("C", "STAR.RANGERS.S01E03.1080p");
        _account.Add("D", "Comet (1990) 1080p");
        _account.Add("E", "Comet (2010) 1080p");
        await SyncAsync();
        Assert.Equal(3, Files().Select(LibraryPlan.GetTitleFolder).Distinct().Count());
    }

    [Theory]
    [InlineData("../../../etc/passwd (2016)")]
    [InlineData(".. (2016)")]
    [InlineData("a/../../b: \"c\" (2016)")]
    public async Task NamesCannotLeaveTheFolder(string name)
    {
        _account.Torrents.Clear();
        _account.Add("A", name);
        await SyncAsync();
        Assert.All(Files(), f => Assert.StartsWith("Movies/", f, StringComparison.Ordinal));
        Assert.Equal(["lib", "state"], Directory.GetFileSystemEntries(_root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task SameFileInTwoAccountsIsOneVersion()
    {
        var second = AddSecond();
        second.Add("tb-1", "Silver.Harbor.2016.1080p.BluRay");
        second.Add("tb-2", "Paper Moon (1988) 1080p");
        var result = await SyncAsync();
        Assert.Equal((4, 0), (result.Total, result.Problems.Count));
        Assert.Contains("/rd-A-1?", Read(Movie), StringComparison.Ordinal);
        Assert.Equal(4, Files().Length);

        // The copy takes over as soon as the first one has gone, without a gap.
        _account.Torrents.RemoveAt(0);
        await SyncAsync();
        Assert.Contains("/tb-1-1?", Read(Movie), StringComparison.Ordinal);
        Assert.Equal(4, Files().Length);

        var copies = new FileCopies(State, () => [DebridService.RealDebrid, DebridService.TorBox]);
        Assert.Equal(["tb-1-1"], copies.Find("rd-A-1"));
        Assert.Equal(["rd-A-1"], copies.Find("tb-1-1"));
        Assert.Empty(copies.Find("tb-2-1"));
        Assert.Empty(copies.Find("rd-unknown-1"));
        Assert.Empty(new FileCopies(State, () => [DebridService.RealDebrid]).Find("rd-A-1"));
        Assert.Empty(new FileCopies(State + ".missing", () => DebridService.All).Find("rd-A-1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneAccountThatFailsKeepsItsTitlesAndTheOtherGoesOn(bool isEmpty)
    {
        var second = AddSecond();
        second.Add("tb-2", "Paper Moon (1988) 1080p");
        await SyncAsync();
        second.ListFails = !isEmpty;
        second.Torrents.Clear();
        _account.Add("C", "Green Lantern Lane (1999) 1080p");
        for (var i = 0; i < 4; i++)
        {
            var result = await SyncAsync();
            Assert.Equal((5, 0), (result.Total, result.Removed));
            Assert.Single(result.Problems);
        }

        _account.ListFails = true;
        second.ListFails = true;
        await Assert.ThrowsAsync<DebridException>(SyncAsync);
        Assert.Equal(5, Files().Length);
    }

    [Fact]
    public async Task TitlesOfARemovedAccountLeaveAfterTheUsualWait()
    {
        AddSecond().Add("tb-2", "Paper Moon (1988) 1080p");
        await SyncAsync();
        _removed = _others[0];
        await SyncAsync();
        Assert.Equal(4, Files().Length);
        await SyncAsync();
        Assert.Equal(3, Files().Length);
    }

    [Fact]
    public async Task ChoiceForACopyCountsForTheOneThatIsKept()
    {
        AddSecond().Add("tb-1", "Silver.Harbor.2016.1080p.BluRay");
        await SyncAsync();
        _picks["tb-1"] = new PickedTitle("Another Name", 2001, false, null, null);
        await SyncAsync();
        Assert.Contains("/rd-A-1?", Read(Files().Single(f => f.StartsWith("Movies/Another Name", StringComparison.Ordinal))), StringComparison.Ordinal);
    }

    private StubAccount AddSecond()
    {
        _others.Add(new StubAccount(DebridService.TorBox));
        return _others[0];
    }

    private string Read(string file) => File.ReadAllText(Path.Combine(_root, "lib", file));

    private string[] Files() => Directory.GetFiles(Path.Combine(_root, "lib"), "*.strm", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Path.Combine(_root, "lib"), f)).Order(StringComparer.Ordinal).ToArray();

    private DateTime[] Times() => Files().Select(f => File.GetLastWriteTimeUtc(Path.Combine(_root, "lib", f))).ToArray();

    private Task<SyncResult> SyncAsync() => new LibrarySync(
        _others.Prepend(_account).Where(a => a != _removed).ToList(),
        new LibraryFolder(Path.Combine(_root, "lib")),
        State,
        id => $"{_host}/Jellyferry/Stream/{id}?sig=x",
        TimeSpan.Zero,
        NullLogger.Instance,
        picks: _picks).RunAsync(new Progress<double>(), default);

    private sealed class StubAccount(DebridService? service = null) : IDebridProvider
    {
        private readonly Dictionary<string, DebridFile[]> _files = [];

        public DebridService Service => service ?? DebridService.RealDebrid;

        public List<DebridTorrent> Torrents { get; } = [];

        public HashSet<string> Packed { get; } = [];

        public HashSet<string> Unreadable { get; } = [];

        public bool ListFails { get; set; }

        public bool FilesFail { get; set; }

        public int FileRequests { get; set; }

        public void Add(string id, string name, params string[] files)
        {
            Torrents.Add(new DebridTorrent(id, name, 1));
            _files[id] = (files.Length == 0 ? [name + ".mkv"] : files).Select((f, i) => new DebridFile(FileId.Create(id, i + 1), "/" + f, 5)).ToArray();
        }

        public Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
            => ListFails ? throw new DebridException("down") : Task.FromResult<IReadOnlyList<DebridTorrent>>(Torrents.ToList());

        public Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
        {
            FileRequests++;
            return FilesFail || Unreadable.Contains(torrentId) ? throw new DebridException("down")
                : Packed.Contains(torrentId) ? throw new DebridException("packed") { IsUnplayable = true }
                : Task.FromResult<IReadOnlyList<DebridFile>>(_files[torrentId]);
        }

        public Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
