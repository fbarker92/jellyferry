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
using Jellyfin.Plugin.Jellyferry.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>Titles that go to the library of the user who added them.</summary>
public sealed class OwnLibraryTests : IDisposable
{
    private const string River = "Glass River (1988)/Glass River (1988) - 1080p.strm";
    private static readonly LibraryOwner _anna = new(Guid.NewGuid(), "Anna");
    private static readonly LibraryOwner _ben = new(Guid.NewGuid(), "Ben");
    private readonly string _root = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly Dictionary<string, PickedTitle> _picks = [];
    private readonly Dictionary<string, TorrentLibraries> _libraries = [];
    private readonly List<LibraryOwner> _owners = [_anna, _ben];
    private readonly StubAccount _rd = new(DebridService.RealDebrid);
    private readonly StubAccount _tb = new(DebridService.TorBox);
    private readonly TitleSorter _sorter;
    private bool _onlyPicked;

    public OwnLibraryTests()
        => _sorter = new TitleSorter(new CinemetaCatalog(new HttpClient(), new Uri("https://catalog.invalid/")), Path.Combine(_root, "titles.json"), TimeSpan.Zero, TimeProvider.System, NullLogger.Instance);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task WhatAUserAddsGoesOnlyToTheirLibrary()
    {
        _rd.Add("A", "Paper.Moon.1986.1080p");
        Pick("B", false, _anna.UserId);
        Assert.Equal(["Movies (Anna)/" + River, "Movies/Paper Moon (1986)/Paper Moon (1986) - 1080p.strm"], await SyncAsync());
        Assert.True(Directory.Exists(Path.Combine(_root, "lib", "Shows (Ben)")));

        var title = Assert.Single(_sorter.List(), t => t.Title.Name == "Glass River");
        Assert.Equal((true, false), (title.IsShown, title.IsShared));
        Assert.Equal(["Anna"], title.Owners!);
        Assert.Equal(title.Title, _sorter.FindByPath("Movies (Anna)/" + River));
        var before = Directory.GetLastWriteTimeUtc(Path.Combine(_root, "lib", "Movies (Anna)", "Glass River (1988)"));
        await SyncAsync();
        Assert.Equal(before, Directory.GetLastWriteTimeUtc(Path.Combine(_root, "lib", "Movies (Anna)", "Glass River (1988)")));
    }

    [Fact]
    public async Task TwoUsersAndEveryoneCanHaveTheSameTitle()
    {
        Pick("B", false, _anna.UserId, _ben.UserId);
        Assert.Equal(["Movies (Anna)/" + River, "Movies (Ben)/" + River], await SyncAsync());
        Pick("B", false, _anna.UserId, _ben.UserId, Guid.Empty);
        Assert.Equal(["Movies (Anna)/" + River, "Movies (Ben)/" + River, "Movies/" + River], await SyncAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatWasThereBeforeStaysWhereItWas(bool onlyPicked)
    {
        // A user who adds a title that the others can see must not take it from them, nor show them a hidden one.
        _onlyPicked = onlyPicked;
        Pick("B", true, _anna.UserId);
        Assert.Equal(onlyPicked ? ["Movies (Anna)/" + River] : ["Movies (Anna)/" + River, "Movies/" + River], await SyncAsync());
        Assert.Equal(!onlyPicked, Assert.Single(_sorter.List()).IsShared);
        Assert.Equal(onlyPicked ? 1 : 2, (await SyncAsync()).Length);
    }

    [Fact]
    public async Task HidingTakesATitleFromEverybody()
    {
        Pick("B", false, _anna.UserId, Guid.Empty);
        await SyncAsync();
        _sorter.Set(new LibraryTitle(false, "Glass River", 1988), null, isWanted: false);
        Assert.Empty(await SyncAsync());
        Assert.False(Assert.Single(_sorter.List()).IsShown);
    }

    [Fact]
    public async Task WithoutAnOwnLibraryTitlesGoToEveryone()
    {
        _onlyPicked = true;
        Pick("B", false, _anna.UserId);
        await SyncAsync();
        _owners.Remove(_anna);
        Assert.Equal(["Movies/" + River], await SyncAsync());
    }

    [Fact]
    public async Task OnlyTheVersionsOfAUserAreInTheirLibrary()
    {
        _rd.Add("A", "Glass.River.1988.2160p");
        Pick("B", false, _anna.UserId);
        Assert.Equal(["Movies (Anna)/" + River, "Movies/" + River.Replace("1080p", "2160p", StringComparison.Ordinal)], await SyncAsync());
    }

    [Fact]
    public async Task CopyInAnotherAccountServesBoth()
    {
        // Anna's copy is at the second service, but the first one has the same file for everyone.
        _rd.Add("A", "Glass.River.1988.1080p");
        Pick("tb-1", false, _anna.UserId);
        _tb.Add("tb-1", "Glass.River.1988.1080p");
        _rd.Remove("B");
        Assert.Equal(["Movies (Anna)/" + River, "Movies/" + River], await SyncAsync());
        Assert.Contains("/rd-A-1?", File.ReadAllText(Path.Combine(_root, "lib", "Movies (Anna)", River)), StringComparison.Ordinal);

        // Only Anna chose it, so "Only what I pick" still leaves it out for the others.
        _onlyPicked = true;
        _sorter.Set(new LibraryTitle(false, "Glass River", 1988), null);
        Assert.Equal(["Movies (Anna)/" + River], await SyncAsync());
    }

    [Fact]
    public async Task ShowsHaveTheirOwnFolderToo()
    {
        _rd.Add("C", "Star.Rangers.S01E02.720p");
        _libraries["C"] = new TorrentLibraries([_ben.UserId], false);
        Assert.Contains("Shows (Ben)/Star Rangers/Season 01/Star Rangers S01E02 [720p].strm", await SyncAsync());
        Assert.True(_sorter.FindByPath("Shows (Ben)/Star Rangers/Season 01/Star Rangers S01E02 [720p].strm")?.IsShow);
    }

    [Fact]
    public void FolderNamesAreSafeAndDifferent()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var configuration = new PluginConfiguration
        {
            AccessRules =
            [
                new() { UserId = a.ToString("N"), HasLibrary = true, LibraryName = "../Anna" },
                new() { UserId = b.ToString("D"), HasLibrary = true, LibraryName = ".. anna" },
                new() { UserId = a.ToString("D"), HasLibrary = true, LibraryName = "Twice" },
                new() { UserId = Guid.NewGuid().ToString(), LibraryName = "None" },
                new() { UserId = "broken", HasLibrary = true }
            ]
        };
        Assert.Equal([new LibraryOwner(a, "Anna"), new LibraryOwner(b, "anna " + b.ToString("N")[..8])], configuration.ListOwners());
    }

    private void Pick(string id, bool wasThere, params Guid[] users)
    {
        _rd.Remove(id);
        _rd.Add(id, "Glass.River.1988.1080p");
        _picks[id] = new PickedTitle("Glass River", 1988, false, null, null);
        _libraries[id] = new TorrentLibraries(users, wasThere);
    }

    private async Task<string[]> SyncAsync()
    {
        var library = Path.Combine(_root, "lib");
        await new LibrarySync(
            _tb.Torrents.Count > 0 ? [_rd, _tb] : [_rd],
            new LibraryFolder(library),
            Path.Combine(_root, "torrents.json"),
            id => $"http://x/Jellyferry/Stream/{id}?sig=x",
            TimeSpan.Zero,
            NullLogger.Instance,
            _picks,
            _sorter,
            onlyPicked: _onlyPicked,
            libraries: _libraries,
            owners: _owners).RunAsync(new Progress<double>(), default);
        return Directory.GetFiles(library, "*.strm", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(library, f)).Order(StringComparer.Ordinal).ToArray();
    }

    private sealed class StubAccount(DebridService service) : IDebridProvider
    {
        public DebridService Service => service;

        public List<DebridTorrent> Torrents { get; } = [];

        public void Add(string id, string name) => Torrents.Add(new DebridTorrent(id, name, 1, [new DebridFile(FileId.Create(id, 1), "/" + name + ".mkv", 5)]));

        public void Remove(string id) => Torrents.RemoveAll(t => t.Id == id);

        public Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DebridTorrent>>(Torrents.ToList());

        public Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
