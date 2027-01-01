using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// Reads an AllDebrid account.
/// </summary>
/// <param name="httpClient">The HTTP client for API calls.</param>
/// <param name="options">Reads the current settings.</param>
public sealed class AllDebridProvider(HttpClient httpClient, Func<DebridOptions> options)
    : ApiProvider(DebridService.AllDebrid, httpClient, options, 300)
{
    private const int Ready = 4;

    // AllDebrid asks for at least this much.
    private static readonly TimeSpan _delayedInterval = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public override async Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken)
    {
        var user = Get(Get(await SendAsync(HttpMethod.Get, "v4/user", null, cancellationToken).ConfigureAwait(false), "data"), "user");
        return new DebridAccount(IsTrue(user, "isPremium"), GetTime(user, "premiumUntil"));
    }

    /// <inheritdoc />
    public override async Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
        => (await ListAllAsync(null, cancellationToken).ConfigureAwait(false)).Where(t => GetNumber(t, "statusCode") == Ready)
            .Select(t => new DebridTorrent(ReadId(t), GetText(t, "filename") ?? string.Empty, (long)(GetNumber(t, "size") ?? 0)))
            .ToList();

    /// <inheritdoc />
    public override async Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
        => (await GetFilesAsync(torrentId, cancellationToken).ConfigureAwait(false)).Select(f => f.File).ToList();

    /// <inheritdoc />
    public override async Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken)
    {
        if (!FileId.TryParse(fileId, out var torrentId, out _))
        {
            throw new DebridException("The file ID is not valid.");
        }

        var files = await GetFilesAsync(torrentId, cancellationToken).ConfigureAwait(false);
        var link = files.FirstOrDefault(f => f.File.Id == fileId).Link ?? throw Missing();
        var answer = await PostAsync("v4/link/unlock", [new("link", link)], cancellationToken).ConfigureAwait(false);
        while (GetNumber(answer, "delayed") > 0 && GetText(answer, "delayed") is { } delayed)
        {
            // The caller gives up when it takes too long.
            await Task.Delay(_delayedInterval, cancellationToken).ConfigureAwait(false);
            var state = await PostAsync("v4/link/delayed", [new("id", delayed)], cancellationToken).ConfigureAwait(false);
            if (GetNumber(state, "status") == 1)
            {
                continue;
            }

            answer = GetText(state, "link") is null ? throw new DebridException("AllDebrid could not create a link.") { IsTransient = true } : state;
        }

        // The documentation still shows plain HTTP links. The same servers speak HTTPS.
        var direct = GetText(answer, "link");
        return Uri.TryCreate(direct, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttp && url.IsDefaultPort
            ? new UriBuilder(url) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri
            : ReadLink(direct);
    }

    /// <inheritdoc />
    public override async Task<string?> FindAsync(string infoHash, CancellationToken cancellationToken)
        => (await ListAllAsync(null, cancellationToken).ConfigureAwait(false))
            .Where(t => string.Equals(GetText(t, "hash"), infoHash, StringComparison.OrdinalIgnoreCase) && GetNumber(t, "statusCode") <= Ready)
            .Select(ReadId)
            .FirstOrDefault();

    /// <inheritdoc />
    public override async Task<string> AddMagnetAsync(string magnet, CancellationToken cancellationToken)
        => ReadAdded(GetList(await PostAsync("v4/magnet/upload", [new("magnets[]", magnet)], cancellationToken).ConfigureAwait(false), "magnets"));

    /// <inheritdoc />
    public override async Task<string> AddFileAsync(byte[] torrent, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(torrent), "files[]", "release.torrent" } };
        return ReadAdded(GetList(Get(await SendAsync(HttpMethod.Post, "v4/magnet/upload/file", form, cancellationToken).ConfigureAwait(false), "data"), "files"));
    }

    /// <inheritdoc />
    public override async Task<TorrentProgress> GetProgressAsync(string torrentId, CancellationToken cancellationToken)
    {
        var torrent = (await ListAllAsync(FileId.GetOwnId(torrentId), cancellationToken).ConfigureAwait(false)).Cast<JsonElement?>().FirstOrDefault(t => ReadId(t!.Value) == torrentId) ?? throw Missing();
        var state = GetNumber(torrent, "statusCode") switch
        {
            Ready => TorrentState.Ready,
            < Ready => TorrentState.Working,
            _ => TorrentState.Failed
        };
        var size = GetNumber(torrent, "size") ?? 0;
        return new TorrentProgress(state, state == TorrentState.Ready ? 100 : size > 0 ? 100 * (GetNumber(torrent, "downloaded") ?? 0) / size : 0, ReadFiles(torrentId, GetList(torrent, "files"), "/").Select(f => f.File).ToList());
    }

    /// <inheritdoc />
    public override Task DeleteAsync(string torrentId, CancellationToken cancellationToken)
        => PostAsync("v4/magnet/delete", [new("id", FileId.GetOwnId(torrentId))], cancellationToken);

    /// <inheritdoc />
    protected override string? FindError(JsonElement reply)
        => GetText(reply, "status") == "success" ? null : GetText(Get(reply, "error"), "code") ?? "none";

    /// <inheritdoc />
    protected override DebridException? Explain(string code) => code switch
    {
        "AUTH_MISSING_APIKEY" or "AUTH_BAD_APIKEY" => WrongKey(),
        "AUTH_BLOCKED" => new DebridException("AllDebrid blocks this API key at the server's address. Check your e-mail or your AllDebrid account."),
        "AUTH_USER_BANNED" => new DebridException("The AllDebrid account is banned."),
        "NO_SERVER" or "MAGNET_NO_SERVER" => new DebridException("AllDebrid does not allow this from the address of a data centre or VPN."),
        "MUST_BE_PREMIUM" or "MAGNET_MUST_BE_PREMIUM" or "FREE_TRIAL_LIMIT_REACHED" => new DebridException("The AllDebrid account does not allow this. Check that it is still premium."),
        "MAGNET_TOO_MANY_ACTIVE" or "MAGNET_TOO_MANY" => new DebridException("AllDebrid has too many torrents in the account. Try again when some have finished, or delete some."),
        "LINK_HOST_LIMIT_REACHED" or "LINK_TOO_MANY_DOWNLOADS" => new DebridException("The AllDebrid account has reached a limit."),
        "MAGNET_INVALID_URI" or "MAGNET_INVALID_FILE" or "MAGNET_TOO_LARGE" => new DebridException("AllDebrid refuses this release. Choose another one.") { IsRefused = true },
        "MAGNET_INVALID_ID" or "LINK_DOWN" => Missing(),
        "LINK_HOST_UNAVAILABLE" or "LINK_HOST_FULL" or "LINK_TEMPORARY_UNAVAILABLE" or "LINK_ERROR" => new DebridException("AllDebrid cannot create a link at the moment.") { IsTransient = true },
        _ => null
    };

    private static string ReadId(JsonElement torrent)
        => FileId.CreateTorrent(DebridService.AllDebrid, GetText(torrent, "id") ?? throw new DebridException("AllDebrid sent a torrent without an ID.") { IsTransient = true });

    // Folders hold their contents in e, files their size in s and their link in l.
    private static IEnumerable<(DebridFile File, string? Link)> ReadFiles(string torrentId, IEnumerable<JsonElement> nodes, string folder)
        => nodes.SelectMany(n => Get(n, "e") is not null
            ? ReadFiles(torrentId, GetList(n, "e"), folder + GetText(n, "n") + "/")
            : [(new DebridFile(FileId.Create(torrentId, CreateNumber(folder + GetText(n, "n"))), folder + GetText(n, "n"), (long)(GetNumber(n, "s") ?? 0)), GetText(n, "l"))]);

    // Files have no ID of their own, and nothing promises that their order stays the same.
    private static string CreateNumber(string path) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];

    private string ReadAdded(IEnumerable<JsonElement> added)
    {
        var first = added.Cast<JsonElement?>().FirstOrDefault();
        if (GetText(Get(first, "error"), "code") is { } code)
        {
            throw Explain(code) ?? new DebridException("AllDebrid refuses this release. Choose another one.") { IsRefused = true };
        }

        return GetText(first, "id") is { } id ? FileId.CreateTorrent(Service, id) : throw new DebridException("AllDebrid did not confirm the torrent.");
    }

    private async Task<List<(DebridFile File, string? Link)>> GetFilesAsync(string torrentId, CancellationToken cancellationToken)
    {
        var torrent = GetList(await PostAsync("v4/magnet/files", [new("id[]", FileId.GetOwnId(torrentId))], cancellationToken).ConfigureAwait(false), "magnets").Cast<JsonElement?>().FirstOrDefault();
        if (GetText(Get(torrent, "error"), "code") is { } code)
        {
            throw Explain(code) ?? NotReady();
        }

        return torrent is null ? throw Missing() : ReadFiles(torrentId, GetList(torrent, "files"), "/").ToList();
    }

    private async Task<JsonElement?> PostAsync(string path, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(form);
        return Get(await SendAsync(HttpMethod.Post, path, content, cancellationToken).ConfigureAwait(false), "data");
    }

    private async Task<List<JsonElement>> ListAllAsync(string? id, CancellationToken cancellationToken)
    {
        var data = await PostAsync("v4.1/magnet/status", id is null ? [] : [new("id", id)], cancellationToken).ConfigureAwait(false);
        return Get(data, "magnets") switch
        {
            { ValueKind: JsonValueKind.Array } list => list.EnumerateArray().ToList(),

            // The older version of this endpoint sent a single torrent without a list around it.
            { ValueKind: JsonValueKind.Object } single => [single],
            _ => throw new DebridException("AllDebrid sent no list of torrents.") { IsTransient = true }
        };
    }
}
