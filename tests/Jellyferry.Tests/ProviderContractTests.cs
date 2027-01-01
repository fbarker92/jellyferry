using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Library;
using Jellyferry.FakeDebrid;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>What every provider has to do, whatever its API looks like.</summary>
public sealed class ProviderContractTests : IAsyncLifetime
{
    public const string Key = "contract-key-1";
    private readonly string _folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly HttpClient _client = new();
    private FakeDebridServer _fake = null!;
    private string _key = Key;

    public static TheoryData<string> Services => ["rd", "tb", "ad", "pm"];

    public async Task InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "Movie (2020).mkv"), "movie content");
        await File.WriteAllTextAsync(Path.Combine(_folder, "Other (2021).mkv"), "other");
        await File.WriteAllTextAsync(Path.Combine(_folder, "library.txt"), "Show.S01.1080p|/Season 1/Show.S01E01.mkv=0|/Season 1/Show.S01E02.mkv=1|/Show.S01E03.mkv=1\n");
        _fake = new FakeDebridServer(_folder, Key, "http://127.0.0.1:0");
        await _fake.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _fake.DisposeAsync();
        _client.Dispose();
        Directory.Delete(_folder, true);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task ReadsTheAccount(string service)
        => Assert.Equal(new DebridAccount(true, new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero)), await Create(service).CheckAccountAsync(default));

    [Theory]
    [MemberData(nameof(Services))]
    public async Task ListsTorrentsWithTheirFiles(string service)
    {
        var provider = Create(service);
        var torrents = await provider.ListTorrentsAsync(default);
        Assert.Equal(3, torrents.Count);
        Assert.Equal(3, torrents.Select(t => t.Id).Distinct().Count());
        Assert.All(torrents, t => Assert.Equal(provider.Service, DebridService.Of(t.Id)));

        var show = Assert.Single(torrents, t => t.Name == "Show.S01.1080p");
        var files = await provider.ListFilesAsync(show.Id, default);
        Assert.Equal(["Show.S01E01.mkv", "Show.S01E02.mkv", "Show.S01E03.mkv"], files.Where(f => f.Path.EndsWith(".mkv", StringComparison.Ordinal)).Select(f => f.Path.Split('/')[^1]).Order());
        Assert.EndsWith("/Season 1/Show.S01E01.mkv", files.Single(f => f.Path.Contains("E01", StringComparison.Ordinal)).Path, StringComparison.Ordinal);
        Assert.Equal(13, files.Single(f => f.Path.Contains("E01", StringComparison.Ordinal)).Size);
        Assert.Equal(files.Count, files.Select(f => f.Id).Distinct().Count());
        Assert.All(torrents.Where(t => t.Files is not null), t => Assert.NotEmpty(t.Files!));
        foreach (var file in files)
        {
            // The ID is part of an address and of the .strm files.
            Assert.Matches("^[A-Za-z0-9_-]+$", file.Id);
            Assert.True(FileId.TryParse(file.Id, out var torrentId, out _));
            Assert.Equal((show.Id, provider.Service), (torrentId, DebridService.Of(file.Id)));
        }

        Assert.Equal(files, await provider.ListFilesAsync(show.Id, default));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task CopiesInAllAccountsAreTheSame(string service)
    {
        var copies = (await ListVideosAsync(Create(service))).Select(f => f.GetCopyKey()).Order();
        Assert.Equal((await ListVideosAsync(Create("rd"))).Select(f => f.GetCopyKey()).Order(), copies);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task GivesTheSameLibrary(string service)
    {
        Assert.Equal(await SyncAsync("rd"), await SyncAsync(service));

        async Task<string[]> SyncAsync(string key)
        {
            var root = Path.Combine(_folder, "sync-" + Guid.NewGuid().ToString("N"));
            var sync = new LibrarySync([Create(key)], new LibraryFolder(Path.Combine(root, "lib")), Path.Combine(root, "state.json"), id => $"http://x/Jellyferry/Stream/{id}?sig=x", TimeSpan.Zero, NullLogger.Instance);
            Assert.NotEqual(0, (await sync.RunAsync(new Progress<double>(), default)).Written);

            // The IDs in the files are recognised again.
            Assert.Equal(0, (await sync.RunAsync(new Progress<double>(), default)).Written);
            return Directory.GetFiles(Path.Combine(root, "lib"), "*.strm", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Order(StringComparer.Ordinal).ToArray();
        }
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task ResolvesEachFileToItsOwnContent(string service)
    {
        var provider = Create(service);
        foreach (var file in await ListVideosAsync(provider))
        {
            var content = await _client.GetByteArrayAsync(await provider.ResolveAsync(file.Id, default));
            Assert.Equal(file.Size, content.Length);
        }
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task FilesThatAreGoneAreReportedAsMissing(string service)
    {
        var provider = Create(service);
        var file = (await ListVideosAsync(provider)).First(f => f.Path.Contains("Movie", StringComparison.Ordinal));
        _fake.Remove(service, "Movie (2020)");
        var error = await Assert.ThrowsAsync<DebridException>(() => provider.ResolveAsync(file.Id, default));
        Assert.Equal((true, false), (error.IsMissing, error.IsTransient));
        await Assert.ThrowsAsync<DebridException>(() => provider.ResolveAsync("nonsense", default));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task EmptyAccountIsAnEmptyList(string service)
    {
        _fake.Clear(service);
        Assert.Empty(await Create(service).ListTorrentsAsync(default));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task OutageIsAnErrorThatCanPass(string service)
    {
        var provider = Create(service);
        _fake.Outage = true;
        _fake.Down[service] = true;
        foreach (var call in new Func<Task>[] { () => provider.ListTorrentsAsync(default), () => provider.CheckAccountAsync(default) })
        {
            var error = await Assert.ThrowsAsync<DebridException>(call);
            Assert.True(error.IsTransient);
            Assert.Contains(provider.Service.Name, error.Message, StringComparison.Ordinal);
        }

        await _fake.DisposeAsync();
        Assert.True((await Assert.ThrowsAsync<DebridException>(() => provider.ListTorrentsAsync(default))).IsTransient);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task ServiceThatHangsIsAnErrorThatCanPass(string service)
    {
        var url = _fake.GetApiUrl(service);
        using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(200) };
        var provider = Create(service, client, () => new DebridOptions(Key, url, true));
        _fake.ReplyDelay = TimeSpan.FromSeconds(1);
        Assert.True((await Assert.ThrowsAsync<DebridException>(() => provider.ListTorrentsAsync(default))).IsTransient);
        using var stopped = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.ListTorrentsAsync(stopped.Token));
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task WrongKeyIsExplainedAndNotShown(string service)
    {
        var provider = Create(service);
        _key = "wrong-key";
        var error = await Assert.ThrowsAsync<DebridException>(() => provider.CheckAccountAsync(default));
        Assert.Equal($"{provider.Service.Name} does not accept the API key. Check it on Jellyferry's status page.", error.Message);
        Assert.False(error.IsTransient);
        _key = " ";
        Assert.Equal($"No {provider.Service.Name} API key is set.", (await Assert.ThrowsAsync<DebridException>(() => provider.ListTorrentsAsync(default))).Message);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task AddsMagnetsAndFollowsThem(string service)
    {
        const string Name = "Fake.Show.S01.1080p.WEB";
        var provider = Create(service);
        var id = await provider.AddMagnetAsync(Magnet(Name), default);
        Assert.DoesNotContain(await provider.ListTorrentsAsync(default), t => t.Name == Name);

        var (_, libraryId) = await FinishAsync(provider, id);
        var torrent = Assert.Single(await provider.ListTorrentsAsync(default), t => t.Name == Name);
        Assert.Equal(torrent.Id, libraryId);
        Assert.Equal(3, (await provider.ListFilesAsync(torrent.Id, default)).Count(f => f.Path.EndsWith(".mkv", StringComparison.Ordinal)));
        if (service != "pm")
        {
            Assert.Equal(torrent.Id, await provider.FindAsync(HashOf(Name).ToUpperInvariant(), default));
        }

        Assert.Null(await provider.FindAsync(HashOf("unknown"), default));
        await provider.DeleteAsync(id, default);
        Assert.True((await Assert.ThrowsAsync<DebridException>(() => provider.GetProgressAsync(id, default))).IsMissing);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task AddsTorrentFiles(string service)
    {
        const string Name = "Fake.Movie.1999.2160p.WEB.x265";
        var provider = Create(service);
        var (_, libraryId) = await FinishAsync(provider, await provider.AddFileAsync(Encoding.UTF8.GetBytes($"d4:name{Name.Length}:{Name}e"), default));
        Assert.Contains(await provider.ListTorrentsAsync(default), t => t.Id == libraryId);
    }

    [Theory]
    [MemberData(nameof(Services))]
    public async Task RefusedAndFailedTorrentsAreToldApart(string service)
    {
        var provider = Create(service);
        var error = await Assert.ThrowsAsync<DebridException>(() => provider.AddMagnetAsync(Magnet("Fake.Movie.1999.720p.REFUSED"), default));
        Assert.True(error.IsRefused);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);

        _fake.BreakMagnets = true;
        var (state, _) = await FinishAsync(provider, await provider.AddMagnetAsync(Magnet("Fake.Show.S01E01.720p.WEB"), default));
        Assert.Equal(TorrentState.Failed, state);
        Assert.Null(await provider.FindAsync(HashOf("Fake.Show.S01E01.720p.WEB"), default));
    }

    [Theory]
    [InlineData("tb")]
    [InlineData("ad")]
    [InlineData("pm")]
    public async Task FullAccountIsNotARefusedRelease(string service)
    {
        _fake.Full[service] = true;
        Assert.False((await Assert.ThrowsAsync<DebridException>(() => Create(service).AddMagnetAsync(Magnet("Fake.Show.S01E01.720p.WEB"), default))).IsRefused);
    }

    [Fact]
    public async Task TorBoxQueueIsFollowedUntilTheTorrentHasItsId()
    {
        const string Name = "Fake.Show.S01E01.720p.WEB";
        _fake.QueueNew = true;
        var provider = Create("tb");
        var id = await provider.AddMagnetAsync(Magnet(Name), default);
        Assert.Equal(id, await provider.FindAsync(HashOf(Name), default));
        var (state, libraryId) = await FinishAsync(provider, id);
        Assert.Equal(TorrentState.Ready, state);
        Assert.NotEqual(id, libraryId);
        Assert.Contains(await provider.ListTorrentsAsync(default), t => t.Id == libraryId);
    }

    [Fact]
    public async Task AllDebridLinksThatNeedTimeAreWaitedFor()
    {
        _fake.DelayLinks = true;
        var provider = Create("ad");
        var file = (await ListVideosAsync(provider)).First(f => f.Path.Contains("Movie", StringComparison.Ordinal));
        Assert.Equal("movie content", await _client.GetStringAsync(await provider.ResolveAsync(file.Id, default)));
    }

    [Theory]
    [InlineData("tb-12-3", "tb-12", "3")]
    [InlineData("rd-ABC12-3", "ABC12", "3")]
    [InlineData("pm-a_002db-c_005f", "pm-a_002db", "c_")]
    [InlineData("rd-ABC-x", null, null)]
    [InlineData("xx-1-2", null, null)]
    [InlineData("tb-1", null, null)]
    [InlineData("tb--2", null, null)]
    [InlineData("tb-1/..-2", null, null)]
    public void FileIdsAreSplit(string id, string? torrentId, string? file)
    {
        Assert.Equal(torrentId is not null, FileId.TryParse(id, out var foundTorrent, out var foundFile));
        Assert.Equal((torrentId ?? string.Empty, file ?? string.Empty), (foundTorrent, foundFile));
        if (torrentId is not null)
        {
            Assert.Equal(id, FileId.Create(torrentId, file!));
        }
    }

    [Theory]
    [InlineData("a-b_c+d/é")]
    [InlineData("_")]
    [InlineData("plain123")]
    public void OddIdsSurvive(string own) => Assert.Equal(own, FileId.GetOwnId(FileId.CreateTorrent(DebridService.Premiumize, own)));

    internal static string HashOf(string name) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(name)));

    internal static string Magnet(string name) => "magnet:?xt=urn:btih:" + HashOf(name);

    internal static IDebridAccount Create(string service, HttpClient client, Func<DebridOptions> options) => service switch
    {
        "rd" => new RealDebridProvider(client, options),
        "tb" => new TorBoxProvider(client, options),
        "ad" => new AllDebridProvider(client, options),
        _ => new PremiumizeProvider(client, options)
    };

    private static async Task<(TorrentState State, string LibraryId)> FinishAsync(IDebridAccount provider, string id)
    {
        for (var i = 0; i < 10; i++)
        {
            var progress = await provider.GetProgressAsync(id, default);
            switch (progress.State)
            {
                case TorrentState.WaitingForSelection:
                    await provider.SelectFilesAsync(id, progress.Files.Where(f => f.Path.EndsWith(".mkv", StringComparison.Ordinal)).Select(f => f.Id), default);
                    break;
                case TorrentState.Ready or TorrentState.Failed:
                    return (progress.State, progress.LibraryId ?? id);
            }
        }

        throw new InvalidOperationException("It never finished.");
    }

    private static async Task<List<DebridFile>> ListVideosAsync(IDebridAccount provider)
    {
        var files = new List<DebridFile>();
        foreach (var torrent in await provider.ListTorrentsAsync(default))
        {
            files.AddRange((await provider.ListFilesAsync(torrent.Id, default)).Where(f => f.Path.EndsWith(".mkv", StringComparison.Ordinal)));
        }

        return files;
    }

    private IDebridAccount Create(string service)
    {
        var url = _fake.GetApiUrl(service);
        return Create(service, _client, () => new DebridOptions(_key, url, true));
    }
}
