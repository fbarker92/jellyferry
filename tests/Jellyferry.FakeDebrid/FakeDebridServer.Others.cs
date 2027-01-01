using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Jellyferry.FakeDebrid;

/// <summary>
/// The other services, after their documentation of January 2027. They start with the same files as Real-Debrid, each in its own account.
/// </summary>
public sealed partial class FakeDebridServer
{
    private readonly Dictionary<string, List<FakeTorrent>> _others = [];
    private readonly ConcurrentDictionary<string, bool> _delayed = new();

    /// <summary>Gets the services that fail every call, by their short name.</summary>
    public ConcurrentDictionary<string, bool> Down { get; } = new();

    /// <summary>Gets the services that answer every new torrent with an account limit.</summary>
    public ConcurrentDictionary<string, bool> Full { get; } = new();

    /// <summary>Gets or sets a value indicating whether TorBox puts new torrents in its queue first.</summary>
    public bool QueueNew { get; set; }

    /// <summary>Gets or sets a value indicating whether AllDebrid needs time to create a link.</summary>
    public bool DelayLinks { get; set; }

    public Uri GetApiUrl(string service) => service == "rd" ? ApiUrl : new(_app.Urls.First() + "/" + service + "/");

    /// <summary>Removes a torrent from one account.</summary>
    public void Remove(string service, string name) => (service == "rd" ? _torrents : _others[service]).RemoveAll(t => t.Name == name);

    /// <summary>Empties one account.</summary>
    public void Clear(string service) => (service == "rd" ? _torrents : _others[service]).Clear();

    private static IResult TorBox(object? data, string? error = null, int status = 200)
        => Results.Json(new { success = error is null, error, detail = "secret detail", data }, statusCode: status);

    private static IResult AllDebrid(object data) => Results.Json(new { status = "success", data });

    private static IResult AllDebridError(string code) => Results.Json(new { status = "error", error = new { code, message = "secret message" } });

    private static IResult PremiumizeError(string code) => Results.Json(new { status = "error", message = "secret message", code });

    private static async Task<string> ReadNameAsync(IFormFile file)
    {
        using var reader = new StreamReader(file.OpenReadStream());
        return (await reader.ReadToEndAsync()).Split(':', 3)[^1].TrimEnd('e');
    }

    private static bool IsFolder(FakeTorrent torrent) => torrent.Files.Count > 1 || torrent.Files[0].Path.LastIndexOf('/') > 0;

    private static string GetDriveFileId(FakeTorrent torrent, int index) => $"f_{torrent.Id}-{index}";

    private static string GetDriveId(FakeTorrent torrent) => IsFolder(torrent) ? "d-" + torrent.Id : GetDriveFileId(torrent, 0);

    private IResult? RefuseOther(HttpContext context, string apiKey)
    {
        var service = context.Request.Path.Value!.Split('/')[1];
        if (!_others.ContainsKey(service))
        {
            return null;
        }

        if (Down.GetValueOrDefault(service))
        {
            return Results.Content("<html>Bad gateway</html>", "text/html", statusCode: 502);
        }

        return context.Request.Headers.Authorization == "Bearer " + apiKey ? null : service switch
        {
            "tb" => TorBox(null, "BAD_TOKEN", 401),
            "ad" => AllDebridError("AUTH_BAD_APIKEY"),
            _ => PremiumizeError("authentication_failed")
        };
    }

    private string CreateDownload(HttpContext context, string file)
    {
        var token = Guid.NewGuid().ToString("N");
        _downloads[token] = file;
        return $"{context.Request.Scheme}://{context.Request.Host}/dl/{token}/{Uri.EscapeDataString(Path.GetFileName(file))}";
    }

    private FakeTorrent? AddTo(string service, string? name)
    {
        if (name is null || !_offers.TryGetValue(name, out var files) || name.EndsWith("REFUSED", StringComparison.Ordinal))
        {
            return null;
        }

        var torrent = new FakeTorrent((9000 + System.Threading.Interlocked.Increment(ref _lastAdded)).ToString(), name, files) { Status = service == "tb" && QueueNew ? "queued" : "downloading" };
        _others[service].Add(torrent);
        return torrent;
    }

    // New torrents are done at the second look.
    private void Advance(FakeTorrent torrent)
        => torrent.Status = torrent.Status == "queued" ? "downloading" : torrent.Status == "downloading" ? BreakMagnets ? "error" : "downloaded" : torrent.Status;

    private string? FindOffer(string? magnet) => _offers.Keys.FirstOrDefault(n => magnet?.Contains("btih:" + HashOf(n), StringComparison.Ordinal) == true);

    private void MapOthers()
    {
        foreach (var (service, start) in new[] { ("tb", 100), ("ad", 200), ("pm", 300) })
        {
            _others[service] = _torrents.Select((t, i) => t with { Id = (start + i).ToString() }).ToList();
        }

        MapTorBox();
        MapAllDebrid();
        MapPremiumize();
    }

    private void MapTorBox()
    {
        var all = _others["tb"];
        object DescribeTorBox(FakeTorrent t) => new
        {
            id = int.Parse(t.Id),
            hash = HashOf(t.Name),
            name = t.Name,
            size = t.Files.Sum(f => new FileInfo(f.File).Length),
            download_state = t.Status switch { "downloaded" => "cached", "error" => "failed (downloading)", _ => "downloading" },
            progress = t.Status == "downloaded" ? 1 : 0.5,
            download_present = t.Status == "downloaded",
            download_finished = t.Status == "downloaded",
            files = t.Status != "downloaded" ? null : t.Files.Select((f, i) => new { id = i, name = t.Name + f.Path, short_name = Path.GetFileName(f.Path), size = new FileInfo(f.File).Length, zipped = false }).ToArray()
        };

        var api = _app.MapGroup("/tb");
        api.MapGet("/user/me", () => TorBox(new { id = 1, plan = 2, email = "user@example.com", premium_expires_at = "2099-01-01T00:00:00Z" }));
        api.MapGet("/torrents/mylist", (int offset, int limit) =>
        {
            var page = all.Where(t => t.Status != "queued").Skip(offset).Take(limit).Select(DescribeTorBox).ToArray();
            if (QueueNew)
            {
                all.Where(t => t.Status == "downloading").ToList().ForEach(Advance);
            }

            return page.Length == 0 && offset == 0
                ? Results.Json(new { success = true, error = "ITEM_NOT_FOUND", detail = "No torrents found for this user.", data = (object?)null }, statusCode: 404)
                : TorBox(page);
        });
        api.MapGet("/queued/getqueued", (string type) =>
        {
            var queued = all.Where(t => t.Status == "queued").ToList();
            var reply = TorBox(queued.Select(t => new { id = int.Parse(t.Id) + 50000, hash = HashOf(t.Name), name = t.Name, type }).ToArray());
            queued.ForEach(Advance);
            return reply;
        });
        api.MapGet("/torrents/myitem", (string id) =>
        {
            if (all.Find(t => t.Id == id && t.Status != "queued") is not { } torrent)
            {
                return Results.Json(new { success = true, error = "ITEM_NOT_FOUND", detail = "x", data = (object?)null }, statusCode: 404);
            }

            var reply = TorBox(DescribeTorBox(torrent));
            Advance(torrent);
            return reply;
        });
        api.MapGet("/torrents/requestdl", (HttpContext context, string token, string torrent_id, int file_id) =>
            all.Find(t => t.Id == torrent_id)?.Files.ElementAtOrDefault(file_id).File is { } file
                ? TorBox(CreateDownload(context, file))
                : TorBox(null, "ITEM_NOT_FOUND", 404));
        api.MapPost("/torrents/createtorrent", async (HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            if (Full.GetValueOrDefault("tb"))
            {
                return TorBox(null, "ACTIVE_LIMIT", 429);
            }

            var name = form.Files.Count > 0 ? await ReadNameAsync(form.Files["file"]!) : FindOffer(form["magnet"]);
            return form["allow_zip"] != "false" ? TorBox(null, "INVALID_OPTION", 400)
                : AddTo("tb", name) is not { } torrent ? TorBox(null, "ITEM_NOT_ALLOWED", 403)
                : torrent.Status == "queued" ? TorBox(new { hash = HashOf(torrent.Name), name = torrent.Name, queued_id = int.Parse(torrent.Id) + 50000 })
                : TorBox(new { hash = HashOf(torrent.Name), torrent_id = int.Parse(torrent.Id), auth_id = "x" });
        });
        api.MapPost("/torrents/controltorrent", async (HttpContext context) =>
        {
            var body = await context.Request.ReadFromJsonAsync<JsonElement>();
            return body.GetProperty("operation").GetString() == "delete" && all.RemoveAll(t => t.Id == body.GetProperty("torrent_id").GetInt64().ToString()) > 0
                ? TorBox(null)
                : TorBox(null, "ITEM_NOT_FOUND", 404);
        });
    }

    private void MapAllDebrid()
    {
        var all = _others["ad"];

        // Files as a tree: folders hold e, files s and l.
        object[] Tree(FakeTorrent torrent, string folder) => torrent.Files.Select((f, i) => (Tail: f.Path[1..], f.File, Link: $"https://alldebrid.com/f/{torrent.Id}x{i}"))
            .Where(f => f.Tail.StartsWith(folder, StringComparison.Ordinal)).Select(f => f with { Tail = f.Tail[folder.Length..] })
            .GroupBy(f => f.Tail.Split('/')[0])
            .SelectMany(g => g.First().Tail.Contains('/') ? [new { n = g.Key, e = Tree(torrent, folder + g.Key + "/") }] : g.Select(f => (object)new { n = f.Tail, s = new FileInfo(f.File).Length, l = f.Link }))
            .ToArray();

        object DescribeAllDebrid(FakeTorrent t, bool isSingle) => new
        {
            id = int.Parse(t.Id),
            filename = t.Name,
            hash = HashOf(t.Name),
            size = t.Files.Sum(f => new FileInfo(f.File).Length),
            status = t.Status,
            statusCode = t.Status switch { "downloaded" => 4, "error" => 7, _ => 1 },
            downloaded = 1000,
            files = isSingle && t.Status == "downloaded" ? Tree(t, string.Empty) : null
        };

        var api = _app.MapGroup("/ad");
        api.MapGet("/v4/user", () => AllDebrid(new { user = new { username = "fake", isPremium = true, premiumUntil = 4070908800 } }));
        api.MapPost("/v4.1/magnet/status", async (HttpContext context) =>
        {
            var id = (await context.Request.ReadFormAsync())["id"].ToString();
            if (id.Length == 0)
            {
                return AllDebrid(new { magnets = all.Select(t => DescribeAllDebrid(t, false)).ToArray() });
            }

            if (all.Find(t => t.Id == id) is not { } torrent)
            {
                return AllDebridError("MAGNET_INVALID_ID");
            }

            var reply = AllDebrid(new { magnets = new[] { DescribeAllDebrid(torrent, true) } });
            Advance(torrent);
            return reply;
        });
        api.MapPost("/v4/magnet/files", async (HttpContext context) =>
        {
            var id = (await context.Request.ReadFormAsync())["id[]"].ToString();
            return AllDebrid(new
            {
                magnets = new[]
                {
                    all.Find(t => t.Id == id && t.Status == "downloaded") is { } torrent ? new { id, files = Tree(torrent, string.Empty) } : (object)new { id, error = new { code = "MAGNET_INVALID_ID", message = "x" } }
                }
            });
        });
        api.MapPost("/v4/link/unlock", async (HttpContext context) =>
        {
            var link = (await context.Request.ReadFormAsync())["link"].ToString();
            var file = all.SelectMany(t => t.Files.Select((f, i) => (Link: $"https://alldebrid.com/f/{t.Id}x{i}", f.File))).FirstOrDefault(f => f.Link == link).File;
            if (file is not null && DelayLinks)
            {
                _delayed[file] = true;
                return AllDebrid(new { link = "", filename = "x", delayed = 77 });
            }

            return file is null ? AllDebridError("LINK_DOWN") : AllDebrid(new { link = CreateDownload(context, file), filename = "x", id = "x" });
        });
        api.MapPost("/v4/link/delayed", (HttpContext context) => AllDebrid(new { status = 2, time_left = 0, link = CreateDownload(context, _delayed.Keys.First()) }));
        api.MapPost("/v4/magnet/upload", async (HttpContext context) =>
        {
            var magnet = (await context.Request.ReadFormAsync())["magnets[]"].ToString();
            return Full.GetValueOrDefault("ad") ? AllDebridError("MAGNET_TOO_MANY_ACTIVE") : AllDebrid(new { magnets = new[] { Added(AddTo("ad", FindOffer(magnet))) } });
        });
        api.MapPost("/v4/magnet/upload/file", async (HttpContext context) =>
        {
            return AllDebrid(new { files = new[] { Added(AddTo("ad", await ReadNameAsync((await context.Request.ReadFormAsync()).Files["files[]"]!))) } });
        });
        api.MapPost("/v4/magnet/delete", async (HttpContext context) =>
        {
            var id = (await context.Request.ReadFormAsync())["id"].ToString();
            return all.RemoveAll(t => t.Id == id) > 0 ? AllDebrid(new { message = "Magnet was successfully deleted" }) : AllDebridError("MAGNET_INVALID_ID");
        });

        static object Added(FakeTorrent? torrent) => torrent is null
            ? new { magnet = "x", error = new { code = "MAGNET_INVALID_URI", message = "secret message" } }
            : new { magnet = "x", id = int.Parse(torrent.Id), name = torrent.Name, ready = false };
    }

    // A cloud drive: torrents with one file lie at the top, others in a folder. Only new ones have a transfer.
    private void MapPremiumize()
    {
        var all = _others["pm"];
        var transfers = new ConcurrentDictionary<string, FakeTorrent>();
        IEnumerable<FakeTorrent> Finished() => all.Where(t => t.Status == "downloaded");

        var api = _app.MapGroup("/pm");
        api.MapGet("/account/info", () => Results.Json(new { status = "success", customer_id = "1", premium_until = 4070908800, limit_used = 0.1 }));
        api.MapGet("/item/listall", () => Results.Json(new
        {
            status = "success",
            files = Finished().SelectMany(t => t.Files.Select((f, i) => new
            {
                id = GetDriveFileId(t, i),
                name = Path.GetFileName(f.Path),
                path = IsFolder(t) ? t.Name + f.Path : f.Path[1..],
                size = new FileInfo(f.File).Length
            })).ToArray()
        }));
        api.MapGet("/folder/list", () => Results.Json(new
        {
            status = "success",
            name = "My Files",
            folder_id = "root",
            content = Finished().Select(t => new { id = GetDriveId(t), name = IsFolder(t) ? t.Name : t.Files[0].Path[1..], type = IsFolder(t) ? "folder" : "file" }).ToArray()
        }));
        api.MapGet("/item/details", (HttpContext context, string id) =>
            Finished().SelectMany(t => t.Files.Select((f, i) => (Id: GetDriveFileId(t, i), f.File))).FirstOrDefault(f => f.Id == id).File is { } file
                ? Results.Json(new { status = "success", id, link = CreateDownload(context, file) })
                : PremiumizeError("not_found"));
        api.MapPost("/transfer/create", async (HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            if (Full.GetValueOrDefault("pm"))
            {
                return PremiumizeError("account_limit_reached");
            }

            if (AddTo("pm", form.Files.Count > 0 ? await ReadNameAsync(form.Files["src"]!) : FindOffer(form["src"])) is not { } torrent)
            {
                return PremiumizeError("permanent_error");
            }

            transfers["t_" + torrent.Id] = torrent;
            return Results.Json(new { status = "success", id = "t_" + torrent.Id, name = torrent.Name });
        });
        api.MapGet("/transfer/list", () =>
        {
            var reply = Results.Json(new
            {
                status = "success",
                transfers = transfers.Select(t => new
                {
                    id = t.Key,
                    name = t.Value.Name,
                    status = t.Value.Status switch { "downloaded" => "finished", "error" => "error", _ => "running" },
                    progress = 0.4,
                    folder_id = t.Value.Status != "downloaded" ? null : IsFolder(t.Value) ? GetDriveId(t.Value) : "root",
                    file_id = t.Value.Status != "downloaded" || IsFolder(t.Value) ? null : GetDriveId(t.Value)
                }).ToArray()
            });
            transfers.Values.ToList().ForEach(Advance);
            return reply;
        });
        api.MapPost("/transfer/delete", async (HttpContext context) =>
        {
            return transfers.TryRemove((await context.Request.ReadFormAsync())["id"].ToString(), out _) ? Results.Json(new { status = "success" }) : PremiumizeError("not_found");
        });
    }
}
