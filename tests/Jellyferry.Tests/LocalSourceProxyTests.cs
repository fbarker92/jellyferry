using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellyferry;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyferry.Tests;

public class LocalSourceProxyTests
{
    private const string Relay = "http://127.0.0.1:8096/Jellyferry/Stream/rd-A-1?sig=abc";

    [Theory]
    [InlineData(Relay, false)]
    [InlineData("http://example.com/a.mkv", true)]
    public async Task OnlyRelaySourcesStopBeingRemote(string path, bool remote)
    {
        var manager = LocalSourceProxy.Wrap(StubManager.Create(path));
        MediaSourceInfo[] sources =
        [
            (await manager.GetPlaybackMediaSources(null!, null!, false, false, default))[0],
            manager.GetStaticMediaSources(null!, false)[0],
            await manager.GetMediaSource(null!, "1", null!, false, default)
        ];
        Assert.All(sources, source =>
        {
            Assert.Equal(remote, source.IsRemote);
            Assert.Equal(path, source.Path);
            Assert.Equal(MediaProtocol.Http, source.Protocol);
        });
    }

    [Fact]
    public async Task KnownDetailsAreNotProbedAgain()
    {
        var item = new Movie { Id = Guid.NewGuid(), IsShortcut = true };
        var (manager, stub) = StubManager.CreateFor(item, Guid.NewGuid());

        // The first play probes, because nothing is known. The second does not.
        await PlayAsync(manager, item);
        Assert.Equal(1, stub.Probes);
        stub.Known.UnionWith(stub.Ids);
        await PlayAsync(manager, item);
        Assert.Equal(1, stub.Probes);
    }

    [Fact]
    public async Task BrokenOtherVersionIsNotProbedOnEveryPlay()
    {
        var item = new Movie { Id = Guid.NewGuid(), IsShortcut = true };
        var (manager, stub) = StubManager.CreateFor(item, Guid.NewGuid());
        stub.Known.Add(item.Id.ToString("N"));
        await PlayAsync(manager, item);
        await PlayAsync(manager, item);
        Assert.Equal(1, stub.Probes);

        // The version that plays is always worth another try.
        stub.Known.Clear();
        await PlayAsync(manager, item);
        await PlayAsync(manager, item);
        Assert.Equal(3, stub.Probes);
    }

    [Fact]
    public async Task VersionThatJellyfinForgotIsProbedAgain()
    {
        var item = new Movie { Id = Guid.NewGuid(), IsShortcut = true };
        var (manager, stub) = StubManager.CreateFor(item, Guid.NewGuid());
        stub.Known.Add(stub.Ids[0]);
        stub.OnProbe = () => stub.Known.UnionWith(stub.Ids);
        await PlayAsync(manager, item);
        await PlayAsync(manager, item);
        Assert.Equal(1, stub.Probes);

        // The streams are still there, but the length and format are gone.
        stub.Forgotten.Add(stub.Ids[1]);
        await PlayAsync(manager, item);
        Assert.Equal(2, stub.Probes);
    }

    [Fact]
    public async Task SubtitlesAreFetchedForEveryVersion()
    {
        var item = new Movie { Id = Guid.NewGuid(), IsShortcut = true };
        var other = new Movie { Id = Guid.NewGuid(), IsShortcut = true };
        var asked = new List<Guid>();
        var (_, stub) = StubManager.CreateFor(item, other.Id);
        stub.Known.UnionWith(stub.Ids);
        var manager = LocalSourceProxy.Wrap((IMediaSourceManager)(object)stub, (version, _) =>
        {
            lock (asked)
            {
                asked.Add(version.Id);
            }

            return Task.FromResult(false);
        });
        var before = BaseItem.LibraryManager;
        BaseItem.LibraryManager = StubLibrary.Create(item, other);
        try
        {
            await PlayAsync(manager, item);
            Assert.Equal(new[] { item.Id, other.Id }.Order(), asked.Order());
            Assert.Equal(0, stub.Probes);
        }
        finally
        {
            BaseItem.LibraryManager = before;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TitleInsideTheFileDoesNotReplaceTheName(bool fails)
    {
        var item = new Movie { Id = Guid.NewGuid(), IsShortcut = true, Name = "Glass River" };
        var other = new Movie { Id = Guid.NewGuid(), IsShortcut = true, Name = "Glass River 4K" };
        var (manager, stub) = StubManager.CreateFor(item, other.Id);
        stub.OnProbe = () =>
        {
            item.Name = other.Name = "site_Glass.River.1988.1080p-GRP";
            if (fails)
            {
                throw new OperationCanceledException();
            }
        };

        var before = BaseItem.LibraryManager;
        BaseItem.LibraryManager = StubLibrary.Create(item, other);
        try
        {
            var error = await Record.ExceptionAsync(() => PlayAsync(manager, item));
            Assert.True(fails == error is OperationCanceledException, error?.ToString());
            Assert.Equal(["Glass River", "Glass River 4K"], new[] { item.Name, other.Name });
            Assert.Equal([item.Id, other.Id], ((StubLibrary)(object)BaseItem.LibraryManager).Saved);
        }
        finally
        {
            BaseItem.LibraryManager = before;
        }
    }

    [Fact]
    public async Task ErrorsKeepTheirType()
    {
        var manager = LocalSourceProxy.Wrap(StubManager.Create(Relay));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CloseLiveStream("1"));
    }

    private static Task PlayAsync(IMediaSourceManager manager, Movie item) => manager.GetPlaybackMediaSources(item, null!, true, true, default);

    public class StubLibrary : DispatchProxy
    {
        private BaseItem[] _items = [];

        public List<Guid> Saved { get; } = [];

        public static ILibraryManager Create(params BaseItem[] items)
        {
            var stub = Create<ILibraryManager, StubLibrary>();
            ((StubLibrary)(object)stub)._items = items;
            return stub;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(ILibraryManager.UpdateItemAsync))
            {
                Saved.Add(((BaseItem)args![0]!).Id);
                return Task.CompletedTask;
            }

            return targetMethod.Name == nameof(ILibraryManager.GetItemById) ? Array.Find(_items, i => i.Id.Equals(args![0])) : null;
        }
    }

    public class StubManager : DispatchProxy
    {
        public HashSet<string> Known { get; } = [];

        public HashSet<string> Forgotten { get; } = [];

        public Action? OnProbe { get; set; }

        public string[] Ids { get; private set; } = ["1"];

        public int Probes { get; private set; }

        public static (IMediaSourceManager Manager, StubManager Stub) CreateFor(Movie item, Guid other)
        {
            var stub = (StubManager)(object)Create(Relay);
            stub.Ids = [item.Id.ToString("N"), other.ToString("N")];
            return (LocalSourceProxy.Wrap((IMediaSourceManager)(object)stub), stub);
        }

        private string _path = string.Empty;

        public static IMediaSourceManager Create(string path)
        {
            var stub = Create<IMediaSourceManager, StubManager>();
            ((StubManager)(object)stub)._path = path;
            return stub;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IMediaSourceManager.GetPlaybackMediaSources) && args![2] is true)
            {
                Probes++;
                OnProbe?.Invoke();
            }

            IReadOnlyList<MediaSourceInfo> list = Ids.Select(id => new MediaSourceInfo
            {
                Id = id,
                Path = _path,
                Container = Forgotten.Contains(id) ? "strm" : "mkv",
                IsRemote = true,
                Protocol = MediaProtocol.Http,
                MediaStreams = Known.Contains(id) ? [new MediaStream { Type = MediaStreamType.Video }] : []
            }).ToArray();
            return targetMethod.Name switch
            {
                nameof(IMediaSourceManager.GetPlaybackMediaSources) => Task.FromResult(list),
                nameof(IMediaSourceManager.GetStaticMediaSources) => list,
                nameof(IMediaSourceManager.GetMediaSource) => Task.FromResult(list[0]),
                _ => throw new InvalidOperationException()
            };
        }
    }
}
