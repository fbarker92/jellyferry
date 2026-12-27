using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyferry.FakeDebrid;

public sealed record LoggedRequest(string Method, string Path, string? Range, string? RemoteIp, int Status);

/// <summary>
/// Imitates the documented Real-Debrid endpoints the plugin uses. Each media file is one torrent
/// that also holds an unselected text file, so file numbers and link positions differ.
/// An optional library.txt adds torrents that reuse those files: name|path=file number|path=file number...
/// </summary>
public sealed class FakeDebridServer : IAsyncDisposable
{
    private const string HosterPrefix = "https://hoster.invalid/d/";
    private readonly WebApplication _app;
    private readonly List<FakeTorrent> _torrents;
    private readonly ConcurrentDictionary<string, string> _downloads = new();
    private int _activeDownloads;
    private int _temporaryLinkErrors;

    public FakeDebridServer(string mediaFolder, string apiKey, string listenUrl)
    {
        var files = Directory.GetFiles(mediaFolder).Where(f => !f.EndsWith(".txt")).Order(StringComparer.Ordinal).ToArray();
        _torrents = files.Select((f, i) => new FakeTorrent("FAKE" + i.ToString("D4"), Path.GetFileNameWithoutExtension(f), [("/" + Path.GetFileName(f), f)])).ToList();
        var library = Path.Combine(mediaFolder, "library.txt");
        if (File.Exists(library))
        {
            _torrents.AddRange(File.ReadLines(library).Where(l => l.Length > 0).Select((line, i) => new FakeTorrent(
                "LIB" + i.ToString("D4"),
                line.Split('|')[0],
                line.Split('|')[1..].Select(p => (p.Split('=')[0], files[int.Parse(p.Split('=')[1])])).ToList())));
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

            try
            {
                if (context.Request.Path.StartsWithSegments("/rest") && context.Request.Headers.Authorization != "Bearer " + apiKey)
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

                if (context.Request.Path != "/log" && !context.Request.Path.StartsWithSegments("/control"))
                {
                    Requests.Enqueue(new LoggedRequest(
                        context.Request.Method,
                        context.Request.Path,
                        context.Request.Headers.Range,
                        context.Connection.RemoteIpAddress?.ToString(),
                        context.Response.StatusCode));
                }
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
            return torrent is null ? Results.Json(new { error = "unknown_ressource", error_code = 7 }, statusCode: 404) : Results.Json(Describe(torrent));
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

            var token = Guid.NewGuid().ToString("N");
            _downloads[token] = file;
            var name = Uri.EscapeDataString(Path.GetFileName(file));
            return Results.Json(new { id = token, filename = name, filesize = new FileInfo(file).Length, download = $"{context.Request.Scheme}://{context.Request.Host}/dl/{token}/{name}" });
        });
        _app.MapMethods("/dl/{token}/{name}", ["GET", "HEAD"], Download);

        // For the local test server. Only Jellyfin's container can reach these.
        _app.MapPost("/control/expire", ExpireLinks);
        _app.MapPost("/control/outage", (bool on) => Outage = on);
        _app.MapPost("/control/remove", (string id) => _torrents.RemoveAll(t => t.Id == id));
        _app.MapPost("/control/drop", (long? every) => DropEvery = every);
        _app.MapGet("/log", () => Results.Json(Requests));
    }

    public ConcurrentQueue<LoggedRequest> Requests { get; } = new();

    public int ActiveDownloads => Volatile.Read(ref _activeDownloads);

    public bool RefuseLinks { get; set; }

    /// <summary>Gets or sets how many torrents each list leaves out without reporting an error.</summary>
    public int MissingTorrents { get; set; }

    /// <summary>Gets or sets a value indicating whether every API call fails.</summary>
    public bool Outage { get; set; }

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

    public ValueTask DisposeAsync() => _app.DisposeAsync();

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
        status = "downloaded",
        progress = 100,
        files = torrent.Files
            .Select((f, i) => new { id = i + 2, path = f.Path, bytes = new FileInfo(f.File).Length, selected = 1 })
            .Prepend(new { id = 1, path = "/readme.txt", bytes = 10L, selected = 0 }),
        links = torrent.Files.Select((_, i) => Link(torrent, i))
    };

    private sealed record FakeTorrent(string Id, string Name, List<(string Path, string File)> Files);
}
