using System;
using System.Collections.Generic;
using System.Security.Claims;
using Jellyfin.Plugin.Jellyferry;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace Jellyferry.Tests;

public class StreamLimitTests
{
    private const string Relay = "http://127.0.0.1:8096/Jellyferry/Stream/rd-A-1?sig=abc";
    private static readonly Guid _anna = Guid.NewGuid();
    private readonly List<(Guid UserId, string DeviceId)> _playing = [];
    private readonly PluginConfiguration _configuration = new() { StreamRules = [new() { UserId = _anna.ToString("D"), MaxStreams = 2 }] };

    [Fact]
    public void OnlyOtherDevicesOfTheUserCount()
    {
        _playing.AddRange([(_anna, "phone"), (_anna, "phone"), (_anna, "tv"), (Guid.NewGuid(), "a"), (Guid.NewGuid(), "b")]);
        Assert.Null(Play(_anna, "tv"));
        Assert.Equal(PlaybackErrorCode.RateLimitExceeded, Play(_anna, "laptop"));
        Assert.Null(Play(Guid.NewGuid(), "laptop"));
        Assert.Null(Play(null, "laptop"));

        // The user's own files are not limited.
        Assert.Null(Play(_anna, "laptop", "/media/a.mkv"));
        _configuration.StreamRules[0].MaxStreams = 0;
        Assert.Null(Play(_anna, "laptop"));
    }

    private PlaybackErrorCode? Play(Guid? user, string device, string path = Relay)
    {
        var info = new PlaybackInfoResponse { MediaSources = [new MediaSourceInfo { Id = "1", Path = path }] };
        var identity = new ClaimsIdentity([new("Jellyfin-UserId", (user ?? Guid.Empty).ToString("N")), new("Jellyfin-DeviceId", device)], "test");
        var action = new ActionContext(new DefaultHttpContext { User = new ClaimsPrincipal(identity) }, new RouteData(), new ActionDescriptor());
        new HideRelaySourceFilter(new Resolutions(() => _configuration), null!, new StreamLimits(() => _configuration, () => _playing))
            .OnResultExecuting(new ResultExecutingContext(action, [], new ObjectResult(info), new object()));
        Assert.Equal(info.ErrorCode is null ? 1 : 0, info.MediaSources.Count);
        return info.ErrorCode;
    }
}
