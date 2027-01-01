using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Jellyferry;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Jellyferry.Tests;

public class HideRelaySourceFilterTests
{
    private const string Relay = "http://127.0.0.1:8096/Jellyferry/Stream/rd-A-1?sig=abc";

    public static TheoryData<string> Shapes => new("playback", "item", "query", "list");

    [Theory]
    [MemberData(nameof(Shapes))]
    public void RelaySourceLooksLikeAFile(string shape)
    {
        var source = Run(shape, Relay);
        Assert.False(source.IsRemote);
        Assert.Equal(MediaProtocol.File, source.Protocol);
        Assert.DoesNotContain("sig", source.Path);
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void OtherRemoteSourceIsUntouched(string shape)
    {
        var source = Run(shape, "http://example.com/a.mkv");
        Assert.True(source.IsRemote);
        Assert.Equal("http://example.com/a.mkv", source.Path);
    }

    private static MediaSourceInfo Run(string shape, string path)
    {
        var source = new MediaSourceInfo { Id = "1", Path = path, IsRemote = true, Protocol = MediaProtocol.Http };
        var item = new BaseItemDto { MediaSources = [source] };
        object value = shape switch
        {
            "playback" => new PlaybackInfoResponse { MediaSources = [source] },
            "item" => item,
            "query" => new QueryResult<BaseItemDto>([item]),
            _ => new List<BaseItemDto> { item }
        };
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        new HideRelaySourceFilter(new Resolutions(() => new PluginConfiguration()), null!, new StreamLimits(() => new PluginConfiguration(), () => [])).OnResultExecuting(new ResultExecutingContext(action, [], new ObjectResult(value), new object()));
        return source;
    }
}
