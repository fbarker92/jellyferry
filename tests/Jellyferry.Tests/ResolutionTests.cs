using System;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Jellyferry.Core.Browse;
using Jellyfin.Plugin.Jellyferry;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyferry.Tests;

public sealed class ResolutionTests
{
    private const string User = "9b073866ca8a4aed8d63e067b8436590";

    [Fact]
    public void MostSeedersInTheNearestResolutionComeFirst()
    {
        FoundRelease[] found =
        [
            Found("A.2160p", 900), Found("B.1080p", 5), Found("C.1080p", 50), Found("D.720p", 700), Found("E.1080p.HDCAM", 999),
            Found("F.1080p", null), Found("G.480p", 1), Found("H", 5000), Found("I.1080p.3D.HSBS", 800), Found("The.Cam.Story", 1)
        ];
        Assert.Equal(["C.1080p", "B.1080p", "F.1080p", "D.720p", "G.480p", "A.2160p", "H"], ReleasePicker.Rank(found, 1080, false).Select(r => r.Name));
        Assert.Equal(["A.2160p"], ReleasePicker.Rank(found, 2160, true).Select(r => r.Name));
    }

    [Fact]
    public void DeviceWinsOverUserAndUserOverDefault()
    {
        var configuration = new PluginConfiguration
        {
            DefaultResolution = 1080,
            ResolutionRules = [new() { IsDevice = true, Id = "tv", Resolution = 2160 }, new() { Id = Guid.Parse(User).ToString(), Resolution = 720 }, new() { IsDevice = true, Id = "x", Resolution = 2160 }]
        };
        var resolutions = new Resolutions(() => configuration);
        Assert.Equal(2160, resolutions.Get(Request("tv", User)));
        Assert.Equal(720, resolutions.Get(Request("phone", User)));
        Assert.Equal(1080, resolutions.Get(Request("phone", Guid.NewGuid().ToString("N"))));
        Assert.Equal(1080, resolutions.Get(new ClaimsPrincipal()));
        Assert.Equal([1080, 2160, 720], resolutions.GetAll());
    }

    [Fact]
    public void WantedVersionPlaysFirstAndAChangeWinsWithinIt()
    {
        MediaSourceInfo[] sources = [Source("1080p", "A"), Source("2160p WEB", "B"), Source("1080p WEB", "C")];
        DateTimeOffset? Preferred(string id) => id == "C" ? DateTimeOffset.UnixEpoch : null;
        Assert.Equal("BCA", Order(sources, 2160, Preferred));
        Assert.Equal("CAB", Order(sources, 1080, Preferred));
        Assert.Equal("ACB", Order(sources, 720, _ => null));

        // The user's own file stays the default.
        sources[0].Path = "/media/x.mkv";
        Assert.Same(sources, VersionOrder.Sort(sources, 2160, Preferred));
    }

    [Theory]
    [InlineData("/web/", true, true)]
    [InlineData("/jellyfin/web/index.html", true, true)]
    [InlineData("/web/", false, false)]
    [InlineData("/web/main.js", true, false)]
    [InlineData("/Items", true, false)]
    public async Task ScriptIsAddedOnlyToThePage(string path, bool isEnabled, bool isAdded)
    {
        const string Page = "<html><head><script src=main.js></script></head><body>é</body></html>";
        using var services = new ServiceCollection().BuildServiceProvider();
        var app = new ApplicationBuilder(services);
        new WebScriptFilter(() => isEnabled).Configure(next => next.Run(context =>
        {
            context.Response.ContentType = "text/html";
            context.Response.Headers.ETag = "\"1\"";
            return context.Response.WriteAsync(Page);
        }))(app);
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = "GET";
        context.Request.Path = path;
        context.Response.Body = body;
        await app.Build()(context);

        var text = Encoding.UTF8.GetString(body.ToArray());
        Assert.Equal(isAdded ? Page.Replace("<script src", "<script defer src=\"../Jellyferry/Web/menu.js\"></script><script src") : Page, text);
        Assert.Equal(!isAdded, context.Response.Headers.ContainsKey("ETag"));
        Assert.NotNull(typeof(Plugin).Assembly.GetManifestResourceInfo("Jellyfin.Plugin.Jellyferry.Configuration.menu.js"));
    }

    private static FoundRelease Found(string name, int? seeders) => new(name, name, name.Replace('.', ' '), null, seeders, "x");

    private static ClaimsPrincipal Request(string device, string user) => new(new ClaimsIdentity([new("Jellyfin-DeviceId", device), new("Jellyfin-UserId", user)]));

    private static MediaSourceInfo Source(string name, string torrent) => new() { Id = torrent, Name = name, Path = $"http://127.0.0.1:8096/Jellyferry/Stream/rd-{torrent}-1?sig=x" };

    private static string Order(MediaSourceInfo[] sources, int resolution, Func<string, DateTimeOffset?> preferred)
        => string.Concat(VersionOrder.Sort(sources, resolution, preferred).Select(s => s.Id));
}
