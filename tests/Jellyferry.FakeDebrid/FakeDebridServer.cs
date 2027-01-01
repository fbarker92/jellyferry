using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyferry.FakeDebrid;

public sealed record LoggedRequest(string Method, string Path, string? Range, string? RemoteIp)
{
    /// <summary>Gets or sets the answer, or 0 while the request is running.</summary>
    public int Status { get; set; }
}

/// <summary>
/// Imitates the documented Real-Debrid endpoints the plugin uses. Each media file is one torrent
/// that also holds an unselected text file, so file numbers and link positions differ.
/// An optional library.txt adds torrents that reuse those files: name|path=file number|path=file number... The number can also be "srt" for a made-up subtitle file.
/// </summary>
public sealed partial class FakeDebridServer : IAsyncDisposable
{
    private const string HosterPrefix = "https://hoster.invalid/d/";
    private readonly WebApplication _app;
    private readonly List<FakeTorrent> _torrents;
    private readonly ConcurrentDictionary<string, string> _downloads = new();
    private readonly ConcurrentDictionary<string, List<(string Path, string File)>> _offers = new();
    private readonly string _subtitle = Path.Combine(Path.GetTempPath(), $"fake-{Guid.NewGuid():N}.srt");
    private int _lastAdded;
    private int _activeDownloads;
    private int _temporaryLinkErrors;

    public FakeDebridServer(string mediaFolder, string apiKey, string listenUrl)
    {
        File.WriteAllLines(_subtitle, Enumerable.Range(0, 60).SelectMany(i => new[] { $"{i + 1}", $"{TimeSpan.FromSeconds(i * 5):hh\\:mm\\:ss},000 --> {TimeSpan.FromSeconds((i * 5) + 4):hh\\:mm\\:ss},000", $"Fake subtitle {i + 1}", string.Empty }));
        var files = Directory.GetFiles(mediaFolder).Where(f => !f.EndsWith(".txt")).Order(StringComparer.Ordinal).ToArray();
        _torrents = files.Select((f, i) => new FakeTorrent("FAKE" + i.ToString("D4"), Path.GetFileNameWithoutExtension(f), [("/" + Path.GetFileName(f), f)])).ToList();
        var library = Path.Combine(mediaFolder, "library.txt");
        if (File.Exists(library))
        {
            _torrents.AddRange(File.ReadLines(library).Where(l => l.Length > 0).Select((line, i) => new FakeTorrent(
                "LIB" + i.ToString("D4"),
                line.Split('|')[0],
                line.Split('|')[1..].Select(p => (p.Split('=')[0], p.EndsWith("=srt") ? _subtitle : files[int.Parse(p.Split('=')[1])])).ToList())));
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(listenUrl);
        _app = builder.Build();

        _app.Use(async (context, next) =>
        {
            var download = context.Request.Path.StartsWithSegments("/dl");
            if (download)
            {
                Interlocked.Increment(ref _activeDownloads);
            }

            // Logged on arrival: a client can see its connection break before this request ends here.
            var entry = new LoggedRequest(context.Request.Method, context.Request.Path, context.Request.Headers.Range, context.Connection.RemoteIpAddress?.ToString());
            if (context.Request.Path != "/log" && !context.Request.Path.StartsWithSegments("/control"))
            {
                Requests.Enqueue(entry);
            }

            try
            {
                await Task.Delay(ReplyDelay);
                if (RefuseOther(context, apiKey) is { } refusal)
                {
                    await refusal.ExecuteAsync(context);
                }
                else if (context.Request.Path.StartsWithSegments("/rest") && context.Request.Headers.Authorization != "Bearer " + apiKey)
                {
                    context.Response.StatusCode = 401;
                    await context.Response.WriteAsJsonAsync(new { error = "bad_token", error_code = 8 });
                }
                else if (Outage && context.Request.Path.StartsWithSegments("/rest"))
                {
                    context.Response.StatusCode = 503;
                }
                else
                {
                    await next(context);
                }
            }
            finally
            {
                if (download)
                {
                    Interlocked.Decrement(ref _activeDownloads);
                }

                entry.Status = context.Response.StatusCode;
            }
        });

        var api = _app.MapGroup("/rest/1.0");
        api.MapGet("/user", () => Results.Json(new { id = 1, username = "fake", type = "premium", expiration = "2099-01-01T00:00:00.000Z" }));
        api.MapGet("/torrents", (HttpContext context, int page = 1, int limit = 100) =>
        {
            context.Response.Headers["X-Total-Count"] = _torrents.Count.ToString();
            var items = _torrents.Skip((page - 1) * limit).Take(limit).SkipLast(MissingTorrents).Select(Describe).ToArray();
            return items.Length == 0 ? Results.NoContent() : Results.Json(items);
        });
        api.MapGet("/torrents/info/{id}", (string id) =>
        {
            var torrent = _torrents.Find(t => t.Id == id);
            if (torrent is null)
            {
                return Results.Json(new { error = "unknown_ressource", error_code = 7 }, statusCode: 404);
            }

            // New torrents move one step on at each look.
            var reply = Results.Json(Describe(torrent));
            torrent.Status = torrent.Status switch
            {
                "magnet_conversion" => BreakMagnets ? "magnet_error" : "waiting_files_selection",
                "downloading" => "downloaded",
                var same => same
            };
            return reply;
        });
        api.MapPost("/unrestrict/link", async (HttpContext context) =>
        {
            var link = (await context.Request.ReadFormAsync())["link"].ToString();
            await Task.Delay(LinkDelay);
            if (Interlocked.Decrement(ref _temporaryLinkErrors) >= 0)
            {
                return Results.Json(new { error = "service_unavailable", error_code = 25 }, statusCode: 503);
            }

            var file = _torrents.SelectMany(t => t.Files.Select((f, i) => (Link: Link(t, i), f.File))).FirstOrDefault(f => f.Link == link).File;
            if (file is null || RefuseLinks)
            {
                return Results.Json(new { error = "unavailable_file", error_code = 24 }, statusCode: 503);
            }

            return Results.Json(new { id = "x", filename = Path.GetFileName(file), filesize = new FileInfo(file).Length, download = CreateDownload(context, file) });
        });
        api.MapPost("/torrents/addMagnet", async (HttpContext context) =>
        {
            var magnet = (await context.Request.ReadFormAsync())["magnet"].ToString();
            var name = _offers.Keys.FirstOrDefault(n => magnet.Contains("btih:" + HashOf(n), StringComparison.Ordinal));
            return AddOffer(name);
        });
        api.MapPut("/torrents/addTorrent", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var name = (await reader.ReadToEndAsync()).Split(':', 3)[^1].TrimEnd('e');
            return AddOffer(name);
        });
        api.MapPost("/torrents/selectFiles/{id}", async (string id, HttpContext context) =>
        {
            Selections[id] = (await context.Request.ReadFormAsync())["files"].ToString();
            _torrents.Single(t => t.Id == id).Status = "downloading";
            return Results.NoContent();
        });
        api.MapDelete("/torrents/delete/{id}", (string id) =>
        {
            _torrents.RemoveAll(t => t.Id == id);
            return Results.NoContent();
        });
        MapOthers();
        MapSources(files);
        _app.MapMethods("/dl/{token}/{name}", ["GET", "HEAD"], Download);

        // For the local test server. Only Jellyfin's container can reach these.
        _app.MapPost("/control/expire", ExpireLinks);
        _app.MapPost("/control/outage", (bool on, string? service) =>
        {
            if (service is null or "rd")
            {
                Outage = on;
            }
            else
            {
                Down[service] = on;
            }
        });
        _app.MapPost("/control/remove", (string id) => _torrents.RemoveAll(t => t.Id == id));
        _app.MapPost("/control/drop", (long? every) => DropEvery = every);
        _app.MapGet("/log", () => Results.Json(Requests));
    }

    public ConcurrentQueue<LoggedRequest> Requests { get; } = new();

    public int ActiveDownloads => Volatile.Read(ref _activeDownloads);

    public bool RefuseLinks { get; set; }

    /// <summary>
    /// Offers the made-up movie in German too, with the most seeders.
    /// </summary>
    public void OfferGerman() => _offers[GermanRelease] = [("/" + GermanRelease + ".mkv", _offers.Values.First()[0].File)];

    /// <summary>Gets or sets a value indicating whether new torrents fail.</summary>
    public bool BreakMagnets { get; set; }

    /// <summary>Gets the files chosen for each added torrent.</summary>
    public ConcurrentDictionary<string, string> Selections { get; } = new();

    /// <summary>Gets the searches sent to the Torznab source.</summary>
    public ConcurrentQueue<string> Searches { get; } = new();

    /// <summary>Gets or sets how many torrents each list leaves out without reporting an error.</summary>
    public int MissingTorrents { get; set; }

    /// <summary>Gets or sets a value indicating whether every API call fails.</summary>
    public bool Outage { get; set; }

    /// <summary>Gets or sets how long every reply takes.</summary>
    public TimeSpan ReplyDelay { get; set; }

    /// <summary>Gets or sets how long it takes to create a link.</summary>
    public TimeSpan LinkDelay { get; set; }

    /// <summary>Gets or sets how many of the next link requests fail with a temporary error.</summary>
    public int TemporaryLinkErrors { get => _temporaryLinkErrors; set => _temporaryLinkErrors = value; }

    /// <summary>Gets the faults for the next downloads, one each.</summary>
    public ConcurrentQueue<DownloadFault> Faults { get; } = new();

    /// <summary>Gets or sets a size after which every download without its own fault is cut.</summary>
    public long? DropEvery { get; set; }

    public Uri ApiUrl => new(_app.Urls.First() + "/rest/1.0/");

    public void ExpireLinks() => _downloads.Clear();

    public Task StartAsync() => _app.StartAsync();

    public Task WaitAsync() => ((IHost)_app).WaitForShutdownAsync();

    public ValueTask DisposeAsync()
    {
        File.Delete(_subtitle);
        return _app.DisposeAsync();
    }

    private IResult Download(string token, HttpContext context)
    {
        if (!_downloads.TryGetValue(token, out var file))
        {
            return Results.NotFound();
        }

        if (HttpMethods.IsGet(context.Request.Method))
        {
            if (!Faults.TryDequeue(out var fault) && DropEvery is { } every)
            {
                fault = new DownloadFault(FaultKind.Drop, every);
            }

            switch (fault?.Kind)
            {
                case null:
                    break;
                case FaultKind.WebPage:
                    return Results.Content("<html>This link has expired</html>", "text/html");
                case FaultKind.IgnoreRange:
                    return Results.File(file, "application/octet-stream");
                default:
                    context.Response.Body = new FaultyStream(context.Response.Body, fault.AfterBytes, () => BreakAsync(fault.Kind, context));
                    break;
            }
        }

        return Results.File(file, "application/octet-stream", enableRangeProcessing: true);
    }

    private async Task BreakAsync(FaultKind kind, HttpContext context)
    {
        if (kind == FaultKind.Expire)
        {
            ExpireLinks();
        }

        if (kind != FaultKind.Stall)
        {
            context.Abort();
        }

        await Task.Delay(Timeout.Infinite, context.RequestAborted);
    }

    private static string Link(FakeTorrent torrent, int index) => HosterPrefix + torrent.Id + "/" + index;

    private static object Describe(FakeTorrent torrent) => new
    {
        id = torrent.Id,
        filename = torrent.Name,
        bytes = torrent.Files.Sum(f => new FileInfo(f.File).Length),
        hash = HashOf(torrent.Name),
        status = torrent.Status,
        progress = torrent.Status == "downloaded" ? 100 : torrent.Status == "downloading" ? 40 : 0,
        files = torrent.Files
            .Select((f, i) => new { id = i + 2, path = f.Path, bytes = new FileInfo(f.File).Length, selected = 1 })
            .Prepend(new { id = 1, path = "/readme.txt", bytes = 10L, selected = 0 }),
        links = torrent.Files.Select((_, i) => Link(torrent, i))
    };

    private const string GermanRelease = "Fake.Movie.1999.GERMAN.1080p.WEB.x264";

    private static string HashOf(string name) => Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(name)));

    // Release sources that offer made-up releases of whatever is asked for. Their names do not hold the title.
    private void MapSources(string[] files)
    {
        void Offer(string name, params string[] paths) => _offers[name] = paths.Select((p, i) => (p, p.EndsWith(".srt") ? _subtitle : files[i % files.Length])).ToList();

        Offer("Fake.Movie.1999.1080p.BluRay.x264", "/Fake.Movie.1999.1080p.BluRay.x264.mkv", "/Sample/sample.mkv", "/Subs/2_English.srt");
        Offer("Fake.Movie.1999.2160p.WEB.x265", "/Fake.Movie.1999.2160p.WEB.x265.mkv");
        Offer("Fake.Movie.1999.720p.REFUSED", "/a.mkv");
        Offer("Fake.Movie.1999.480p.ARCHIVE", "/movie.rar");
        Offer("Fake.Show.S01.1080p.WEB", "/Fake.Show.S01E01.1080p.WEB.mkv", "/Fake.Show.S01E02.1080p.WEB.mkv", "/Fake.Show.S01E03.1080p.WEB.mkv");
        Offer("Fake.Show.S01E01.720p.WEB", "/Fake.Show.S01E01.720p.WEB.mkv");
        Offer("Fake.Show.S01E02.720p.WEB", "/Fake.Show.S01E02.720p.WEB.mkv");

        object Stream(string name) => new { name = "Fake", title = $"{name}\n👤 {(name == GermanRelease ? 90 : 12)} 💾 1.5 GB ⚙️ Fake", infoHash = HashOf(name), sources = new[] { "tracker:udp://tracker.invalid:1/announce", "dht:x" } };
        _app.MapGet("/addon/manifest.json", () => Results.Json(new { id = "fake", resources = new[] { "stream" } }));
        _app.MapGet("/addon/stream/{type}/{id}", (string type) => Results.Json(new { streams = _offers.Keys.Where(n => n.StartsWith(type == "movie" ? "Fake.Movie" : "Fake.Show")).Select(Stream) }));
        _app.MapGet("/links/stream/{type}/{id}", () => Results.Json(new { streams = new[] { new { name = "Fake", url = "https://example.invalid/secret" } } }));

        _app.MapGet("/torznab/api", (HttpContext context, string t, string? apikey, string? q) =>
        {
            Searches.Enqueue(context.Request.QueryString.Value!);
            if (apikey != "source-key")
            {
                return Results.Content("<error code=\"100\" description=\"Incorrect key source-key\"/>", "application/xml");
            }

            if (t == "caps")
            {
                return Results.Content("<caps><searching><search available=\"yes\" supportedParams=\"q\"/><tv-search available=\"yes\" supportedParams=\"q,season,ep\"/><movie-search available=\"yes\" supportedParams=\"q\"/></searching></caps>", "application/xml");
            }

            var root = $"{context.Request.Scheme}://{context.Request.Host}/torznab/";
            string Item(string name, string link) => $"<item><title>{name}</title><size>1610612736</size><link>{link}</link><torznab:attr name=\"seeders\" value=\"7\"/></item>";
            return Results.Content(
                "<rss xmlns:torznab=\"http://torznab.com/schemas/2015/feed\"><channel>"
                + Item("Fake.Movie.1999.1080p.BluRay.x264", root + "magnet/Fake.Movie.1999.1080p.BluRay.x264")
                + Item("Fake.Movie.1999.2160p.WEB.x265", root + "file/Fake.Movie.1999.2160p.WEB.x265")
                + Item("Fake.Movie.1999.576p", root + "elsewhere")
                + Item("Fake.Movie.1999.360p", "http://169.254.169.254/latest")
                + Item("Another.Movie.1999.1080p", root + "file/x")
                + "</channel></rss>",
                "application/xml");
        });
        _app.MapGet("/torznab/magnet/{name}", (string name) => Results.Redirect("magnet:?xt=urn:btih:" + HashOf(name)));
        _app.MapGet("/torznab/file/{name}", (string name) => Results.Bytes(Encoding.UTF8.GetBytes($"d4:name{name.Length}:{name}e")));
        _app.MapGet("/torznab/elsewhere", () => Results.Redirect("http://169.254.169.254/latest"));
    }

    private IResult AddOffer(string? name)
    {
        if (name is null || !_offers.TryGetValue(name, out var files))
        {
            return Results.Json(new { error = "parameter_error", error_code = 2 }, statusCode: 400);
        }

        if (name.EndsWith("REFUSED", StringComparison.Ordinal))
        {
            return Results.Json(new { error = "infringing_file", error_code = 35 }, statusCode: 403);
        }

        var id = "NEW" + Interlocked.Increment(ref _lastAdded).ToString("D4");
        _torrents.Add(new FakeTorrent(id, name, files) { Status = "magnet_conversion" });
        return Results.Json(new { id, uri = "x" }, statusCode: 201);
    }

    private sealed record FakeTorrent(string Id, string Name, List<(string Path, string File)> Files)
    {
        public string Status { get; set; } = "downloaded";
    }
}
