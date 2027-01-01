using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// Reads a Premiumize account. Premiumize keeps files in a cloud drive and forgets their torrents,
/// so everything at the top of the drive, a folder or a single file, counts as one torrent.
/// </summary>
/// <param name="httpClient">The HTTP client for API calls.</param>
/// <param name="options">Reads the current settings.</param>
public sealed class PremiumizeProvider(HttpClient httpClient, Func<DebridOptions> options)
    : ApiProvider(DebridService.Premiumize, httpClient, options, 120)
{
    /// <inheritdoc />
    public override async Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken)
    {
        var end = GetTime(await SendAsync(HttpMethod.Get, "account/info", null, cancellationToken).ConfigureAwait(false), "premium_until");
        return new DebridAccount(end > DateTimeOffset.UtcNow, end);
    }

    /// <inheritdoc />
    public override async Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
    {
        var files = await SendAsync(HttpMethod.Get, "item/listall", null, cancellationToken).ConfigureAwait(false);
        if (Get(files, "files") is not { ValueKind: JsonValueKind.Array })
        {
            throw new DebridException("Premiumize sent no list of files.") { IsTransient = true };
        }

        var root = await GetRootAsync(cancellationToken).ConfigureAwait(false);
        var folders = root.Where(i => GetText(i, "type") == "folder").DistinctBy(i => GetText(i, "name")).ToDictionary(i => GetText(i, "name") ?? string.Empty, ReadId, StringComparer.Ordinal);
        return GetList(files, "files")
            .Select(f => (Id: ReadId(f), Path: (GetText(f, "path") ?? GetText(f, "name") ?? string.Empty).Trim('/'), Size: (long)(GetNumber(f, "size") ?? 0)))
            .GroupBy(f => f.Path.Split('/') is [var top, _, ..] && folders.TryGetValue(top, out var id) ? id : f.Id)
            .Select(g =>
            {
                var id = FileId.CreateTorrent(Service, g.Key);
                var path = g.First().Path;
                return new DebridTorrent(
                    id,
                    g.Key == g.First().Id ? path[(path.LastIndexOf('/') + 1)..] : path.Split('/')[0],
                    g.Sum(f => f.Size),
                    g.Select(f => new DebridFile(FileId.Create(id, f.Id), "/" + f.Path, f.Size)).ToList());
            })
            .ToList();
    }

    /// <inheritdoc />
    public override async Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
        => (await ListTorrentsAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(t => t.Id == torrentId)?.Files ?? throw Missing();

    /// <inheritdoc />
    public override async Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken)
        => FileId.TryParse(fileId, out _, out var file)
            ? ReadLink(GetText(await SendAsync(HttpMethod.Get, "item/details?id=" + Uri.EscapeDataString(file), null, cancellationToken).ConfigureAwait(false), "link"))
            : throw new DebridException("The file ID is not valid.");

    /// <inheritdoc />
    /// <remarks>Premiumize does not say which torrent a transfer came from.</remarks>
    public override Task<string?> FindAsync(string infoHash, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    /// <inheritdoc />
    public override async Task<string> AddMagnetAsync(string magnet, CancellationToken cancellationToken)
    {
        using var form = new FormUrlEncodedContent([new("src", magnet)]);
        return await AddAsync(form, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task<string> AddFileAsync(byte[] torrent, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(torrent), "src", "release.torrent" } };
        return await AddAsync(form, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task<TorrentProgress> GetProgressAsync(string torrentId, CancellationToken cancellationToken)
    {
        var id = FileId.GetOwnId(torrentId);
        var transfers = await SendAsync(HttpMethod.Get, "transfer/list", null, cancellationToken).ConfigureAwait(false);
        var transfer = GetList(transfers, "transfers").Cast<JsonElement?>().FirstOrDefault(t => GetText(t, "id") == id) ?? throw Missing();
        switch (GetText(transfer, "status"))
        {
            case "error":
                return new TorrentProgress(TorrentState.Failed, 0, []);
            case "finished" or "seeding":
                // Only what lies at the top of the drive is a torrent of its own. Inside one of the user's folders it is found by its name.
                var place = GetText(transfer, "file_id") ?? GetText(transfer, "folder_id");
                var isTop = place is not null && (await GetRootAsync(cancellationToken).ConfigureAwait(false)).Any(i => ReadId(i) == place);
                var libraryId = isTop ? FileId.CreateTorrent(Service, place!) : null;
                var files = isTop ? await ListFilesAsync(libraryId!, cancellationToken).ConfigureAwait(false) : [];
                return new TorrentProgress(TorrentState.Ready, 100, files, libraryId);
            default:
                return new TorrentProgress(TorrentState.Working, 100 * (GetNumber(transfer, "progress") ?? 0), []);
        }
    }

    /// <inheritdoc />
    /// <remarks>This deletes only the transfer. Files that arrived stay, because they could lie in one of the user's folders.</remarks>
    public override async Task DeleteAsync(string torrentId, CancellationToken cancellationToken)
    {
        using var form = new FormUrlEncodedContent([new("id", FileId.GetOwnId(torrentId))]);
        await SendAsync(HttpMethod.Post, "transfer/delete", form, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override string? FindError(JsonElement reply) => GetText(reply, "status") == "success" ? null : GetText(reply, "code") ?? "none";

    /// <inheritdoc />
    protected override DebridException? Explain(string code) => code switch
    {
        "authentication_failed" => WrongKey(),
        "permission_denied" => new DebridException("The Premiumize account does not allow this. Check that it is confirmed and still premium."),
        "account_limit_reached" or "service_limit_reached" => new DebridException("The Premiumize account has reached a limit, such as its fair use points or active downloads."),
        "rate_limit_reached" => new DebridException("Premiumize has received too many requests. Try again in a while."),
        "not_found" => Missing(),
        "service_unsupported" or "invalid_request" or "permanent_error" => new DebridException("Premiumize refuses this. Choose another release.") { IsRefused = true },
        "link_generation_failed" or "transient_error" or "service_down" or "semi_permanent_error" or "unknown_error" => new DebridException("Premiumize has a problem at the moment.") { IsTransient = true },
        _ => null
    };

    private static string ReadId(JsonElement item) => GetText(item, "id") ?? throw new DebridException("Premiumize sent a file without an ID.") { IsTransient = true };

    private async Task<List<JsonElement>> GetRootAsync(CancellationToken cancellationToken)
        => GetList(await SendAsync(HttpMethod.Get, "folder/list", null, cancellationToken).ConfigureAwait(false), "content").ToList();

    private async Task<string> AddAsync(HttpContent form, CancellationToken cancellationToken)
        => GetText(await SendAsync(HttpMethod.Post, "transfer/create", form, cancellationToken).ConfigureAwait(false), "id") is { } id
            ? FileId.CreateTorrent(Service, id)
            : throw new DebridException("Premiumize did not confirm the torrent.");
}
