using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellyferry;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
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
    public async Task ErrorsKeepTheirType()
    {
        var manager = LocalSourceProxy.Wrap(StubManager.Create(Relay));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CloseLiveStream("1"));
    }

    public class StubManager : DispatchProxy
    {
        private string _path = string.Empty;

        public static IMediaSourceManager Create(string path)
        {
            var stub = Create<IMediaSourceManager, StubManager>();
            ((StubManager)(object)stub)._path = path;
            return stub;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var source = new MediaSourceInfo { Id = "1", Path = _path, IsRemote = true, Protocol = MediaProtocol.Http };
            IReadOnlyList<MediaSourceInfo> list = [source];
            return targetMethod!.Name switch
            {
                nameof(IMediaSourceManager.GetPlaybackMediaSources) => Task.FromResult(list),
                nameof(IMediaSourceManager.GetStaticMediaSources) => list,
                nameof(IMediaSourceManager.GetMediaSource) => Task.FromResult(source),
                _ => throw new InvalidOperationException()
            };
        }
    }
}
